using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/repositories")]
[Produces("application/json")]
public sealed class RepositoriesController(RepositoryService repositories) : ControllerBase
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
    public async Task<ActionResult<RepoResponse>> Add(AddRepoRequest request) => Created(await repositories.AddAsync(request.RepoUrl));

    [HttpPost("by-name")]
    public async Task<ActionResult<RepoResponse>> AddByName(AddRepoByNameRequest request) =>
        Created(await repositories.AddAsync(request.PublisherName, request.RepoName));

    private CreatedAtActionResult Created(RepoResponse repo) =>
        CreatedAtAction(nameof(Get), new { repoUrl = Uri.EscapeDataString(repo.Url) }, repo);

    /// <summary>Changes only the given values, so two clients can edit different settings at the same time.</summary>
    [HttpPatch("{repoUrl}")]
    [HttpPut("{repoUrl}")]
    public async Task<ActionResult<RepoResponse>> Update(string repoUrl, UpdateRepoRequest request) =>
        await repositories.UpdateAsync(Uri.UnescapeDataString(repoUrl), request) is RepoResponse repo ? repo : NotFound(NotTracked);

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
        Repo preview = new() { Name = repo.Name, Url = repo.Url, AssetName = repo.AssetName, AssetRule = request.AssetRule };
        preview.ReplaceAssets(repo.AssetNames, []);
        return new AssetRulePreviewResponse(preview.AssetRuleMatches, preview.AssetSelectionStatus);
    }

    [HttpDelete("{repoUrl}")]
    public IActionResult Delete(string repoUrl) =>
        repositories.Remove(Uri.UnescapeDataString(repoUrl)) ? NoContent() : NotFound(NotTracked);
}
