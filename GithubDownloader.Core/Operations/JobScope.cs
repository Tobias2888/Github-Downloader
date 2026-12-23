namespace GithubDownloader.Core.Operations;

/// <summary>The job the current code runs for. It follows asynchronous calls, so log lines and history entries can name it.</summary>
public static class JobScope
{
    private sealed record Job(string Id, string Origin);

    private static readonly AsyncLocal<Job?> Current = new();

    public static string? Id => Current.Value?.Id;

    /// <summary>For <see cref="LoggerLib.Logger.LinePrefix"/>, such as "[job 3f2a9c01 web]"; null outside a job.</summary>
    public static string? LogPrefix => Current.Value is Job job ? $"[job {job.Id} {job.Origin}]" : null;

    /// <summary>Applies to the calling method and everything it calls, until that method returns.</summary>
    public static void Enter(string id, string origin) => Current.Value = new Job(id, origin);
}
