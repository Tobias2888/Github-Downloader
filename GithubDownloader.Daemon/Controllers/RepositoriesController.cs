using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/repositories")]
[Produces("application/json")]
public sealed class RepositoriesController(RepositoryService repositories, JobService jobs) : ControllerBase
{
    private static readonly ErrorResponse NotTracked = new("This repository is not tracked.");

    [HttpGet]
    public ReposListResponse GetAll()
    {
        List<RepoResponse> repos = EventHub.ReadRepositories();
        return new ReposListResponse(repos, repos.Count);
    }

    [HttpGet("{repoUrl}")]
    public ActionResult<RepoResponse> Get(string repoUrl) =>
        repositories.Get(Uri.UnescapeDataString(repoUrl)) is RepoResponse repo ? repo : NotFound(NotTracked);

    [HttpPost]
    public async Task<ActionResult<RepoResponse>> Add(AddRepoRequest request) => Created(await repositories.AddAsync(request.RepoUrl, request.Provider));

    [HttpPost("by-name")]
    public async Task<ActionResult<RepoResponse>> AddByName(AddRepoByNameRequest request) =>
        Created(await repositories.AddAsync(request));

    private CreatedAtActionResult Created(RepoResponse repo) =>
        CreatedAtAction(nameof(Get), new { repoUrl = repo.Id }, repo);

    /// <summary>Changes only the given values, so two clients can edit different settings at the same time.</summary>
    [HttpPatch("{repoUrl}")]
    public async Task<ActionResult<RepoResponse>> Update(string repoUrl, UpdateRepoRequest request)
    {
        if (await repositories.UpdateAsync(Uri.UnescapeDataString(repoUrl), request) is not RepoResponse repo) return NotFound(NotTracked);
        // Another release may have to be offered now. Until then, a skipped one is not treated as an update.
        if (request.SkipTag is not null || request.UnskipTag is not null)
            jobs.Start(new StartJobRequest(JobKinds.Search, [repo.Id]), JobService.AutomaticOrigin, clientId: null);
        return repo;
    }

    [HttpPost("order")]
    public IActionResult Reorder(ReorderReposRequest request)
    {
        repositories.Reorder(request.RepoUrls);
        return NoContent();
    }

    [HttpPost("{repoUrl}/asset-rule-preview")]
    public ActionResult<AssetRulePreviewResponse> PreviewAssetRule(string repoUrl, AssetRulePreviewRequest request)
    {
        if (repositories.Get(Uri.UnescapeDataString(repoUrl)) is not RepoResponse repo) return NotFound(NotTracked);
        Repo preview = new() { Name = repo.Name, Url = repo.Url, AssetName = repo.AssetName, AssetRule = request.AssetRule, AssetNote = repo.AssetNote };
        preview.ReplaceAssets(repo.AssetNames, []);
        return new AssetRulePreviewResponse(preview.AssetRuleMatches, preview.AssetSelectionStatus);
    }

    [HttpDelete("{repoUrl}")]
    public IActionResult Delete(string repoUrl) =>
        repositories.Remove(Uri.UnescapeDataString(repoUrl)) ? NoContent() : NotFound(NotTracked);
}
