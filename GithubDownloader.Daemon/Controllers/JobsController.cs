using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/jobs")]
[Produces("application/json")]
public sealed class JobsController(JobService jobs, JobQueue queue) : ControllerBase
{
    /// <summary>All unfinished jobs and the last finished ones, oldest first.</summary>
    [HttpGet]
    public JobListResponse GetAll()
    {
        string? clientId = HttpContext.ClientId();
        return new JobListResponse(queue.Jobs.Select(job => queue.ToResponse(job, clientId)).ToList());
    }

    [HttpGet("{id}")]
    public ActionResult<JobResponse> Get(string id) =>
        queue.Find(id) is Job job ? queue.ToResponse(job, HttpContext.ClientId()) : NotFound(new ErrorResponse("This job no longer exists."));

    /// <summary>Starts a job, or returns the unfinished one that already does the same.</summary>
    [HttpPost]
    public ActionResult<JobResponse> Start(StartJobRequest request)
    {
        // Installing a file by its path would let the web UI run any file of the server.
        if (!HttpContext.IsLocal() && (request.Kind is JobKinds.InstallLocal or JobKinds.AddLocalVersion || request.ExtractionDirectory is not null))
            return StatusCode(StatusCodes.Status403Forbidden, new ErrorResponse("Local files can only be installed from an app on this computer."));
        string? clientId = HttpContext.ClientId();
        Job job = jobs.Start(request, HttpContext.Origin(), clientId);
        return StatusCode(StatusCodes.Status202Accepted, queue.ToResponse(job, clientId));
    }

    /// <summary>Works for the jobs of every client. A package that is being installed is still finished.</summary>
    [HttpPost("{id}/cancel")]
    public IActionResult Cancel(string id) =>
        queue.Cancel(id, HttpContext.Origin()) ? NoContent() : NotFound(new ErrorResponse("This job is already finished."));

    [HttpPost("{id}/answer")]
    public IActionResult Answer(string id, AnswerJobRequest request) =>
        queue.Answer(id, request.PromptId, HttpContext.ClientId(), request.Answer)
            ? NoContent() : Conflict(new ErrorResponse("This question is no longer open or was asked to another client."));
}
