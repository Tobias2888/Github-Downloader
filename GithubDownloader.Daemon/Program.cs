using System.Runtime.InteropServices;
using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Operations;
using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using LoggerLib;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using SecretsLib;

namespace GithubDownloader.Daemon;

public static class Program
{
    private const int UsageError = 2;
    private const int AlreadyRunning = 3;
    private const long MaxLogBytes = 10 * 1024 * 1024;

    [DllImport("libc")]
    private static extern uint geteuid();

    [DllImport("libc")]
    private static extern int setsid();

    public static async Task<int> Main(string[] args)
    {
        try
        {
            return await RunAsync(DaemonOptions.Parse(args));
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return UsageError;
        }
        catch (Exception exception)
        {
            // Also reaches the journal when the log file could not be created.
            Console.Error.WriteLine($"GitHub Downloader could not start: {exception}");
            if (Logger.HasFileBeenCreated) await Logger.LogE($"The daemon failed: {exception}");
            CrashReporting.Capture(exception);
            return 1;
        }
    }

    private static async Task<int> RunAsync(DaemonOptions options)
    {
        if (options.ServerMode && (OperatingSystem.IsWindows() || geteuid() != 0))
            throw new ArgumentException("Server mode only runs as root on Linux. Use: sudo ghd daemon mode server");

        // Started by a client: Ctrl+C in its terminal, or closing it, must not end the daemon.
        if (options.ExitWhenIdleAfter is not null && !OperatingSystem.IsWindows()) _ = setsid();

        // Before anything else, so that a second daemon neither starts a log file nor clears the cache.
        using SingleInstanceLock? instance = SingleInstanceLock.TryAcquire(FileManager.AppdataPath);
        if (instance is null)
        {
            Console.Error.WriteLine($"Another GitHub Downloader daemon already uses {FileManager.AppdataPath}.");
            return AlreadyRunning;
        }

        SharedSettings settings = await StartLoggingAsync();
        CrashReporting.Initialize("daemon");
        if (options.ServerMode)
        {
            // A system service has no unlocked keyring: keep the token in a file only root can read.
            AccessToken.Store = new FileAccessTokenStore(Path.Join(FileManager.AppdataPath, "github-token"));
        }
        else
        {
            SecretsManager.Initialize("hofinga.gh-downloader.secret");
            AccessToken.Store = new BackgroundKeyringAccessTokenStore();
        }
        SystemUnits.Enabled = SystemUnits.Supported;
        // A package manager that is still running reads its package from the cache.
        bool installing = PendingInstallation.Exists;
        await FileManager.LoadRepos(clearCache: !installing);
        WindowsSelfUpdate.Initialize(UpdateManager.Repos);

        string? socketPath = DaemonListeners.SocketPath(options);
        DaemonListeners.Prepare(socketPath);
        await using WebApplication app = Build(options, settings, socketPath);
        await app.StartAsync();
        DaemonListeners.Protect(socketPath);
        JobQueue queue = app.Services.GetRequiredService<JobQueue>();
        UpdateManager.RepositoryStarted += queue.SetCurrentItem;
        if (installing) app.Services.GetRequiredService<JobService>().RecoverInstallation();
        _ = Logger.LogI($"Daemon {AppInfo.Version} started ({options.ModeName} mode, {socketPath ?? "pipe"})");

        await app.WaitForShutdownAsync();
        _ = Logger.LogI("Daemon stopped");
        return app.Services.GetRequiredService<DaemonLifetime>().ExitCode;
    }

    private static async Task<SharedSettings> StartLoggingAsync()
    {
        Logger.LogDir = Path.Join(FileManager.AppdataPath, "logs", "daemon");
        // systemd keeps the terminal output in its journal.
        Logger.LogToTerminal = Environment.GetEnvironmentVariable("INVOCATION_ID") is not null;
        Logger.LogFirstChance = true;
        Logger.LogDebug = false;
        Logger.LogLevel = LoggerLib.LogLevel.Info;
        Logger.OwnerOnly = true;
        Logger.RotateDaily = true;
        Logger.MaxFileBytes = MaxLogBytes;
        Logger.LinePrefix = () => JobScope.LogPrefix;
        AppInfo.ConfigureLogHeader("daemon");

        SharedSettings settings;
        try
        {
            settings = SharedSettings.Load();
        }
        catch
        {
            // Without a log file the reason would only be in the journal.
            await Logger.CreateFileAsync();
            throw;
        }
        Logger.KeepLogs = settings.LogsToKeep;
        await Logger.CreateFileAsync();
        if (!Logger.HasFileBeenCreated) throw new IOException($"The log file could not be created in {Logger.LogDir}.");
        return settings;
    }

    private static WebApplication Build(DaemonOptions options, SharedSettings settings, string? socketPath)
    {
        // The service may be started from any folder, so the web UI's files are found by the program's own.
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, ApplicationName = typeof(Program).Assembly.GetName().Name
        });
        if (!Directory.Exists(Path.Join(AppContext.BaseDirectory, "wwwroot"))) builder.WebHost.UseStaticWebAssets();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LoggerForwardingProvider());

        string pamService = builder.Configuration["Authentication:PamService"] ?? "github-downloader";
        WebAccess web = new(Path.Join(FileManager.AppdataPath, "daemon.json"), WebAccess.ReasonUnavailable(pamService));
        builder.WebHost.ConfigureKestrel(server =>
        {
            DaemonListeners.Listen(server, socketPath);
            // The network port is opened and closed while the daemon runs.
            server.Configure(web.Configuration, reloadOnChange: true);
        });
        // A package installation must be able to finish.
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromMinutes(30));

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(web);
        builder.Services.AddSingleton<JobQueue>();
        builder.Services.AddSingleton<DaemonState>();
        builder.Services.AddSingleton<SharedSettingsService>();
        builder.Services.AddSingleton<RepositoryService>();
        builder.Services.AddSingleton<JobService>();
        builder.Services.AddSingleton<EventHub>();
        builder.Services.AddSingleton<DaemonLifetime>();
        builder.Services.AddHostedService<EventHub>(services => services.GetRequiredService<EventHub>());
        builder.Services.AddHostedService<UpdateCheckTimer>();
        builder.Services.AddHostedService<DaemonLifetime>(services => services.GetRequiredService<DaemonLifetime>());
        builder.Services.AddHostedService<JobQueueStopper>();

        AddLogin(builder, options, pamService);
        builder.Services.AddControllers(controllers => controllers.Filters.Add<ExpectedErrorsFilter>());
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(swagger => swagger.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
        {
            Title = "GitHub Downloader API", Version = "v1"
        }));

        WebApplication app = builder.Build();
        Configure(app);
        return app;
    }

    private static void AddLogin(WebApplicationBuilder builder, DaemonOptions options, string pamService)
    {
        // Comma-separated, so one setting (such as Authentication__AllowedGroups in the service) replaces the whole list.
        string[] allowedGroups = (builder.Configuration["Authentication:AllowedGroups"] ?? "sudo,wheel,admin")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        builder.Services.AddSingleton<IPasswordAuthenticator>(new PamAuthenticator(pamService));
        builder.Services.AddSingleton<LoginService>(services => new LoginService(services.GetRequiredService<IPasswordAuthenticator>(),
            allowedGroups, onlyUser: options.ServerMode ? null : Environment.UserName));
        // The keys that sign the login cookies; by default they would be in a folder of their own in the user's home.
        string keys = Path.Join(FileManager.AppdataPath, "web-keys");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(keys);
        else Directory.CreateDirectory(keys, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        builder.Services.AddDataProtection().SetApplicationName("github-downloader").PersistKeysToFileSystem(new DirectoryInfo(keys));
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(cookie =>
            {
                // Browsers share cookies between the ports of a computer, so daemons of several users need their own.
                cookie.Cookie.Name = options.ServerMode ? "ghd-web-auth" : $"ghd-web-auth-{Uri.EscapeDataString(Environment.UserName)}";
                cookie.Cookie.HttpOnly = true;
                // Strict keeps other sites from sending requests with the login cookie.
                cookie.Cookie.SameSite = SameSiteMode.Strict;
                cookie.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                cookie.ExpireTimeSpan = TimeSpan.FromHours(12);
                cookie.SlidingExpiration = true;
                cookie.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                cookie.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });
        builder.Services.AddAuthorization(authorization =>
        {
            authorization.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        });
    }

    private static void Configure(WebApplication app)
    {
        app.Use(app.Services.GetRequiredService<DaemonLifetime>().CountRequest);
        // Request failures are caught by ASP.NET Core and never reach the unhandled exception handler; report them here.
        app.Use(async (HttpContext context, RequestDelegate next) =>
        {
            try
            {
                await next(context);
            }
            catch (Exception exception) when (!context.RequestAborted.IsCancellationRequested)
            {
                CrashReporting.Capture(exception);
                throw;
            }
        });

        app.UseAuthentication();
        app.Use(ConnectionTrust.SignInLocalRequests);
        // Static files and Swagger are not endpoints, so the authorization fallback policy does not cover them; the gate does.
        app.Use(LoginGate.InvokeAsync);
        app.UseSwagger();
        app.UseSwaggerUI(swagger =>
        {
            swagger.SwaggerEndpoint("/swagger/v1/swagger.json", "GitHub Downloader API v1");
            swagger.RoutePrefix = "swagger";
        });

        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            // Always revalidate, so the browser never serves an old UI after an update. ETag/304 keeps it cheap.
            OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache, must-revalidate"
        });
        app.UseAuthorization();
        app.MapControllers();
        app.MapGet("/health", () => "Healthy").AllowAnonymous();
    }
}
