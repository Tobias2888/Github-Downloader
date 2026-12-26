using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Providers;
using LoggerLib;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GithubDownloader.Daemon.Services;

/// <summary>The request is valid, but does not fit the current state.</summary>
public class ConflictException(string message) : InvalidOperationException(message);

/// <summary>The request cannot be done while a job runs.</summary>
public sealed class BusyException() : ConflictException("Wait for the current operation to finish.");

/// <summary>Turns expected errors into an answer with their message; anything else stays an error 500.</summary>
public sealed class ExpectedErrorsFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        int? status = context.Exception switch
        {
            ConflictException => StatusCodes.Status409Conflict,
            KeyNotFoundException => StatusCodes.Status404NotFound,
            ArgumentException or InvalidDataException or InvalidOperationException => StatusCodes.Status400BadRequest,
            ProviderException => StatusCodes.Status502BadGateway,
            IOException or UnauthorizedAccessException => StatusCodes.Status500InternalServerError,
            _ => null
        };
        if (status is null) return;
        _ = Logger.LogW($"{context.ActionDescriptor.DisplayName} refused ({context.Exception.GetType().Name}): {context.Exception.Message}");
        context.Result = new ObjectResult(new ErrorResponse(context.Exception.Message)) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}
