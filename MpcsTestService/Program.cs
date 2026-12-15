using Microsoft.Extensions.Options;
using MongoDB.Driver;
using MpcsTestService.Infrastructure;
using MpcsTestService.Middleware;
using MpcsTestService.Services.BusinessServices;
using MpcsTestService.Services.DatabaseFunctions;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4_194_304);
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<TestExceptionHandler>();
builder.Services.AddOptions<MongoOptions>().BindConfiguration("MongoDb")
    .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString), "MongoDb:ConnectionString is required.")
    .ValidateOnStart();
builder.Services.AddOptions<TargetOptions>().BindConfiguration("Targets")
    .Validate(options => options.AllowedOrigins is { Length: > 0 } && options.AllowedOrigins.All(origin =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        string.IsNullOrEmpty(uri.UserInfo) && origin.Equals(uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)),
        "Targets:AllowedOrigins must contain HTTP(S) origins without path, credentials or trailing slash.")
    .ValidateOnStart();
builder.Services.AddOptions<KeycloakOptions>().BindConfiguration("Keycloak")
    .Validate(options => options.IsValid,
        "Keycloak: set Url (HTTP(S) realm URL), ClientId, Username and Password together, or none of them.")
    .ValidateOnStart();
builder.Services.AddSingleton<IMongoClient>(services =>
{
    var settings = MongoClientSettings.FromConnectionString(
        services.GetRequiredService<IOptions<MongoOptions>>().Value.ConnectionString);
    settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
    settings.ConnectTimeout = TimeSpan.FromSeconds(10);
    return new MongoClient(settings);
});
builder.Services.AddSingleton<IDatabaseTests, DatabaseTests>();
builder.Services.AddSingleton<ScenarioValidation>();
builder.Services.AddSingleton<ITestServices, TestServices>();
builder.Services.AddSingleton<TestRunner>();
builder.Services.AddHostedService(services => services.GetRequiredService<TestRunner>());
builder.Services.AddHttpClient("targets", client => client.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false
    });

var app = builder.Build();
app.Logger.LogWarning("MPCS test service has NO authentication. Use only in an isolated test network, with one service replica.");
app.UseExceptionHandler();
app.UseStatusCodePages();
app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'";
    if (context.Request.Method is not ("GET" or "HEAD" or "OPTIONS") &&
        context.Request.Headers.TryGetValue("Origin", out var origin) &&
        origin != $"{context.Request.Scheme}://{context.Request.Host}")
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new { detail = "Cross-origin writes are not allowed." });
        return;
    }
    await next(context);
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();
app.MapGet("/healthz", () => Results.Ok(new { status = "alive" })).ExcludeFromDescription();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();
app.Run();

public partial class Program;
