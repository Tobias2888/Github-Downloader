using GithubDownloader.Web.Services;
using GithubDownloader.Core;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Enums;
using LoggerLib;
using SecretsLib;
using FileLib;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

if (!SecretsManager.Initialized)
{
    SecretsManager.Initialize("hofinga.gh-downloader.secret");
}

UpdateManager.CurPlatform = Platform.Terminal;
Logger.LogDir = Path.Join(DirectoryHelper.GetAppDataDirPath(), "github-downloader", "logs");
Logger.LogToTerminal = false;
Logger.LogFirstChance = true;
Logger.LogDebug = false;
Logger.LogLevel = LoggerLib.LogLevel.Info;
AppInfo.ConfigureLogHeader("web");
await Logger.CreateFileAsync();
CrashReporting.Initialize("web");

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "GitHub Downloader API",
        Version = "v1",
        Description = "REST API for managing GitHub repository downloads and updates",
        Contact = new Microsoft.OpenApi.Models.OpenApiContact
        {
            Name = "GitHub Downloader",
            Url = new Uri("https://github.com")
        }
    });
    
    string xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    string xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        c.IncludeXmlComments(xmlPath);
    }
});

builder.Services.AddSingleton<IGithubDownloaderService, GithubDownloaderService>();
builder.Services.AddSingleton<OperationTracker>();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.WriteIndented = true;
    });

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

builder.Services.AddHealthChecks();

WebApplication app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "GitHub Downloader API v1");
    c.RoutePrefix = "swagger";
});

// Request failures are caught by ASP.NET Core and never reach the unhandled exception handler; report them here.
app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (Exception exception)
    {
        CrashReporting.Capture(exception);
        throw;
    }
});

app.UseHttpsRedirection();
app.UseCors();
app.UseAuthorization();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        // Always revalidate static assets (app.js, styles.css, index.html) so the
        // browser never serves a stale UI after an update. ETag/304 keeps it cheap.
        ctx.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        ctx.Context.Response.Headers.Pragma = "no-cache";
        ctx.Context.Response.Headers.Expires = "0";
        // Report (without blocking) content security policy violations of the web UI, only with crash reporting consent.
        if (CrashReporting.IsEnabled && ctx.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers["Content-Security-Policy-Report-Only"] =
                "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
                "font-src 'self' https://fonts.gstatic.com; img-src 'self' data: https:; connect-src 'self'; " +
                "frame-ancestors 'none'; base-uri 'self'; form-action 'self'; " +
                $"report-uri {CrashReporting.SecurityReportUri}";
        }
    }
});
app.MapControllers();
app.MapHealthChecks("/health");

using (IServiceScope scope = app.Services.CreateScope())
{
    IGithubDownloaderService service = scope.ServiceProvider.GetRequiredService<IGithubDownloaderService>();
    await service.InitializeAsync();
}

app.Run();