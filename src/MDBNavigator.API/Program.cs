using MDBNavigator.API;
using MDBNavigator.API.Auth;
using MDBNavigator.API.Captcha;
using MDBNavigator.API.Demo;
using MDBNavigator.API.Filters;
using MDBNavigator.API.Middleware;
using MDBNavigator.API.RateLimiting;
using MDBNavigator.API.ReverseProxy;
using MDBNavigator.Connections.Application;
using MDBNavigator.Connections.Application.SavedConnections;
using MDBNavigator.Connections.Infrastructure;
using MDBNavigator.Connections.Infrastructure.Persistence;
using MDBNavigator.Accounts;
using MDBNavigator.Accounts.Demo;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.MongoDb;
using MDBNavigator.Providers.MySql;
using MDBNavigator.Providers.PostgreSQL;
using MDBNavigator.Providers.Sqlite;
using MDBNavigator.Providers.SqlServer;
using MDBNavigator.SharedKernel;
using MDBNavigator.Workbench.Application.Assistant;
using MDBNavigator.Workbench.Infrastructure;
using MDBNavigator.Workbench.Infrastructure.Persistence;
using MDBNavigator.Workbench.Infrastructure.SignalR;

var builder = WebApplication.CreateBuilder(args);

// The Server header only tells an attacker which web server to look up exploits for.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

var authOptions = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
var demoOptions = builder.Configuration.GetSection(DemoOptions.SectionName).Get<DemoOptions>() ?? new DemoOptions();
var appDbConnectionString = AppDb.ResolveConnectionString(builder.Configuration, builder.Environment);

var rateLimitingOptions = builder.Configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>()
    ?? new RateLimitingOptions();
var captchaOptions = builder.Configuration.GetSection(CaptchaOptions.SectionName).Get<CaptchaOptions>() ?? new CaptchaOptions();
var reverseProxyOptions = builder.Configuration.GetSection(ReverseProxyOptions.SectionName).Get<ReverseProxyOptions>()
    ?? new ReverseProxyOptions();
var sqliteOptions = builder.Configuration.GetSection(SqliteOptions.SectionName).Get<SqliteOptions>() ?? new SqliteOptions();

// Unless set, the connection guard follows who can get in: only with open sign-up can strangers use the server,
// and then the server's own network (localhost, private ranges) is not theirs to reach. Otherwise the users are the
// machine's owner (Auth:Mode None serves only local requests) or people an admin let in, and they reach everything.
var connectionGuardOptions = builder.Configuration.GetSection(ConnectionGuardOptions.SectionName).Get<ConnectionGuardOptions>()
    ?? new ConnectionGuardOptions();
connectionGuardOptions.Mode ??= authOptions.Mode == AuthMode.Accounts && authOptions.SignUp == SignUpMode.Open
    ? ConnectionGuardMode.Public
    : ConnectionGuardMode.Off;
builder.Services.AddConnectionsModule(builder.Configuration, appDbConnectionString, connectionGuardOptions);
// Whether the user may only read with the connections they open: it needs the signed-in user.
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IConnectionAccess, ConnectionAccess>();
builder.Services.AddWorkbenchModule(builder.Configuration, appDbConnectionString);
builder.Services.AddPostgreSQLProvider();
builder.Services.AddSqlServerProvider();
builder.Services.AddMySqlProvider();
builder.Services.AddMongoProvider();
// Nothing in a build without Oracle's driver.
builder.Services.AddOracleSupport();
// Only with Sqlite:Folder set.
builder.Services.AddSqliteProvider(sqliteOptions, builder.Environment.ContentRootPath, AppDb.TellingTables);
// The one describer the app uses: it asks each provider's own (each AddXProvider registers one) by the exception's type.
builder.Services.AddSingleton<IDatabaseErrorDescriber, DatabaseErrorDescribers>();
// Once, after every project has registered its handlers: logging and validation around each of them.
builder.Services.AddHandlerDecorators();
builder.Services.AddAuth(authOptions, demoOptions, builder.Configuration, builder.Environment, appDbConnectionString);
builder.Services.AddRateLimits(rateLimitingOptions, demoOptions);
builder.Services.AddCaptcha(captchaOptions);

// A year of HTTPS-only. No includeSubDomains or preload: other services on sibling subdomains may still use HTTP,
// and a preload entry is hard to take back.
builder.Services.AddHsts(hsts => hsts.MaxAge = TimeSpan.FromDays(365));

// No CORS: the UI always comes from the API's own origin (production: wwwroot; development: the Vite dev server
// proxies /api and /batchCommandResult), which the SameSite sign-in cookie needs anyway.
builder.Services.AddControllers();
// For [RunOnce]: one instance, because it remembers the answers.
builder.Services.AddSingleton<RunOnceFilter>();
builder.Services.AddEndpointsApiExplorer();

var app = builder.Build();

// Created now rather than on the first connection, so a bad ConnectionGuard:Allow entry stops startup
// and the mode in effect is logged.
app.Services.GetRequiredService<IConnectionGuard>();

// Created now, so the log says whether remembered passwords are on.
app.Services.GetRequiredService<ISavedPasswordProtector>();

// Created now, so the log says whether the AI assistant is on and which providers it tries.
app.Services.GetRequiredService<IAssistantClient>();

// Created now, so a wrong Sqlite:Folder stops startup; before the app's own database is made below, so it never gets into a
// folder that the users may read.
if (app.Services.GetService<SqliteFolder>() is { } sqliteFolder && AppDb.FileOf(appDbConnectionString) is { } appDbFile)
{
    sqliteFolder.RefuseAppDatabase(appDbFile);
}

// Both auth modes use the app database: the accounts' tables first (it creates the file and seeds the admin), then the
// connections module's and the workbench module's.
await app.Services.InitializeAppDatabaseAsync();
await app.Services.InitializeConnectionsDatabaseAsync();
await app.Services.InitializeWorkbenchDatabaseAsync();

app.UseTrustedForwardedHeaders(reverseProxyOptions);

// First, so error responses carry the headers too.
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<ExceptionMiddleware>();
if (authOptions.Mode == AuthMode.None)
{
    app.UseMiddleware<LocalRequestsOnlyMiddleware>();
}

// Separate from the redirect below: behind a TLS-terminating proxy ASPNETCORE_HTTPS_PORT is unset, and HSTS still applies.
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

// Not in Development: the Vite dev server proxies to the HTTP port (same origin as the page, http://localhost:3000),
// and a redirect to https://localhost:3001 would make every call cross-origin.
if (!app.Environment.IsDevelopment() && builder.Configuration.GetValue<string>("ASPNETCORE_HTTPS_PORT") != null)
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

var hub = app.MapHub<BatchCommandResultHub>("/batchCommandResult");

// The built UI is in wwwroot only when it was built into it (the Dockerfile does that). In development the UI
// runs on the Vite dev server, so there is nothing to serve; skipping this avoids the "WebRootPath was not found" warnings.
var serveUi = Directory.Exists(app.Environment.WebRootPath)
    && File.Exists(Path.Combine(app.Environment.WebRootPath, "index.html"));
// no-cache: the browser may keep index.html but asks for a newer one every time (a 304 when there is none). Without it
// browsers decide for themselves how long to keep the page, and after a deploy returning users still got the old UI.
// The scripts and styles it names need nothing: their names change with their content.
var uiFiles = new StaticFileOptions
{
    OnPrepareResponse = file =>
    {
        if (file.File.Name == "index.html")
        {
            file.Context.Response.Headers.CacheControl = "no-cache";
        }
    }
};
if (serveUi)
{
    app.UseDefaultFiles();
    app.UseStaticFiles(uiFiles);
}

var controllers = app.MapControllers();
app.MapAuthEndpoints(authOptions, captchaOptions, demoOptions, sqliteOptions.Enabled, OracleSupport.IsIncluded);
app.MapCaptchaEndpoints(captchaOptions);
// Only with Demo:Enabled.
app.MapDemoEndpoints(demoOptions);

// For the proxy in front and for an uptime monitor: 200 "Healthy" when the app database answers, 503 otherwise.
// Anonymous, and it says nothing about users' database servers.
app.MapHealthChecks("/health").AllowAnonymous();

// With accounts, everything except the auth endpoints and the UI's files needs sign-in.
if (authOptions.Mode == AuthMode.Accounts)
{
    hub.RequireAuthorization();
    controllers.RequireAuthorization();
}

if (serveUi)
{
    // Client-side routes (anything that is not an API/hub endpoint or a file) get the SPA.
    app.MapFallbackToFile("index.html", uiFiles);
}

app.Run();
