using GithubDownloader.Web.Services;
using GithubDownloader.Core;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Enums;
using LoggerLib;
using FileLib;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// The service runs without a desktop session, so no keyring is unlocked (or even installed): keep the
// GitHub token in a file only the service's account can read.
AccessToken.Store = new FileAccessTokenStore(Path.Join(FileManager.AppdataPath, "github-token"));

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

// The web UI runs as root on a server, so every page and API call needs a login with a Linux account.
string pamService = builder.Configuration["Authentication:PamService"] ?? "github-downloader-web";
// Comma-separated, so one setting (such as Authentication__AllowedGroups in the service) replaces the whole list.
string[] allowedGroups = (builder.Configuration["Authentication:AllowedGroups"] ?? "sudo,wheel,admin")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
builder.Services.AddSingleton<IPasswordAuthenticator>(new PamAuthenticator(pamService));
builder.Services.AddSingleton<LoginService>(services => new LoginService(services.GetRequiredService<IPasswordAuthenticator>(), allowedGroups));
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "ghd-web-auth";
        options.Cookie.HttpOnly = true;
        // Strict keeps other sites from sending requests with the login cookie.
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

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
app.UseAuthentication();
// Static files and Swagger are not endpoints, so the authorization fallback policy does not cover them; the gate does.
app.Use(LoginGate.InvokeAsync);
app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "GitHub Downloader API v1");
    c.RoutePrefix = "swagger";
});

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
    }
});
app.UseAuthorization();
app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();

using (IServiceScope scope = app.Services.CreateScope())
{
    IGithubDownloaderService service = scope.ServiceProvider.GetRequiredService<IGithubDownloaderService>();
    await service.InitializeAsync();
}

app.Run();