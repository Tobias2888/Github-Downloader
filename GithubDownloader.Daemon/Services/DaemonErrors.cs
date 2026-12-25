using GithubDownloader.Core.Contracts;
using LoggerLib;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace GithubDownloader.Daemon.Services;

/// <summary>The request cannot be done while a job runs.</summary>
public sealed class BusyException() : InvalidOperationException("Wait for the current operation to finish.");

/// <summary>Turns expected errors into an answer with their message; anything else stays an error 500.</summary>
public sealed class ExpectedErrorsFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        int? status = context.Exception switch
        {
            BusyException => StatusCodes.Status409Conflict,
            KeyNotFoundException => StatusCodes.Status404NotFound,
            ArgumentException or InvalidDataException or InvalidOperationException => StatusCodes.Status400BadRequest,
            IOException or UnauthorizedAccessException => StatusCodes.Status500InternalServerError,
            _ => null
        };
        if (status is null) return;
        _ = Logger.LogW($"{context.ActionDescriptor.DisplayName} refused ({context.Exception.GetType().Name}): {context.Exception.Message}");
        context.Result = new ObjectResult(new ErrorResponse(context.Exception.Message)) { StatusCode = status };
        context.ExceptionHandled = true;
    }
}
