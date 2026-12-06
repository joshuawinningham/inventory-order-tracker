using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using InventoryOrderTracker.Api.Auth;
using InventoryOrderTracker.Api.Configuration;
using InventoryOrderTracker.Api.Data;
using InventoryOrderTracker.Api.Imports;
using InventoryOrderTracker.Api.Middleware;
using InventoryOrderTracker.Api.Storage;

var builder = WebApplication.CreateBuilder(args);

// Settings kept in Azure Key Vault (tenant, app registration, database, storage) are loaded
// here, before anything reads configuration. Skipped when KeyVault:Uri is not set.
builder.AddOrderTrackerKeyVault();

// "--migrate" applies the schema and demo data, then exits. See DatabaseSetup.
if (args.Contains(DatabaseSetup.MigrateCommand))
    return DatabaseSetup.RunCommand(args, builder.Configuration);

// Add services to the container.
builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.ReferenceHandler =
            System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
        o.JsonSerializerOptions.Converters.Add(
            new System.Text.Json.Serialization.JsonStringEnumConverter());
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // Lets Swagger UI send a token: paste one into "Authorize" to try the protected endpoints.
    var bearer = new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Microsoft Entra ID access token. Reading products and orders needs none.",
        Reference = new Microsoft.OpenApi.Models.OpenApiReference
        {
            Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
            Id = "Bearer",
        },
    };
    options.AddSecurityDefinition("Bearer", bearer);
    options.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement { [bearer] = Array.Empty<string>() });
});

builder.AddOrderTrackerAuth();
builder.AddOrderTrackerStorage();
builder.Services.AddScoped<ProductImportService>();

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("DefaultConnection"),
        // A paused serverless database rejects the first connection while it resumes
        // (error 40613), which usually takes under a minute. Retry instead of failing.
        sql => sql.EnableRetryOnFailure(
            maxRetryCount: builder.Configuration.GetValue("Database:MaxRetryCount", 8),
            maxRetryDelay: TimeSpan.FromSeconds(15),
            errorNumbersToAdd: null)));

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? Array.Empty<string>();

var corsEnvOverride = Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS");
if (!string.IsNullOrEmpty(corsEnvOverride))
{
    allowedOrigins = corsEnvOverride.Split(',', StringSplitOptions.RemoveEmptyEntries);
}

if (allowedOrigins.Length == 0)
{
    allowedOrigins = new[] { "http://localhost:5173" };
}

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              // Lets the browser read the file name of a downloaded export or attachment.
              .WithExposedHeaders("Content-Disposition");
    });
});

// A per-address request limit, so one client cannot keep the scale-to-zero app and the
// serverless database busy (and their free allowances draining) by hammering the API.
var permitLimit = builder.Configuration.GetValue("RateLimiting:PermitLimit", 120);
var windowSeconds = builder.Configuration.GetValue("RateLimiting:WindowSeconds", 60);
builder.Services.AddRateLimiter(options =>
{
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromSeconds(windowSeconds),
                QueueLimit = 0,
            }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.Headers.RetryAfter = windowSeconds.ToString();
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { message = "Too many requests. Wait a minute and try again.", code = "RATE_LIMITED" },
            cancellationToken);
    };
});

if (builder.Environment.IsProduction())
{
    // Container Apps terminates TLS and forwards the request, appending the caller's
    // address to X-Forwarded-For. Only that last entry is trusted (ForwardLimit = 1), so a
    // caller cannot pick their own address. The proxy's own address is not known ahead of
    // time, and the container is reachable only through it.
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

var app = builder.Build();

if (app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    using var scope = app.Services.CreateScope();
    DatabaseSetup.MigrateAndSeed(scope.ServiceProvider.GetRequiredService<AppDbContext>());
}

if (app.Environment.IsProduction())
{
    app.UseForwardedHeaders();
}

// Swagger is enabled in every environment so the live demo API is browsable.
app.UseSwagger();
app.UseSwaggerUI();

app.UseMiddleware<ExceptionMiddleware>();

if (!app.Environment.IsProduction())
{
    app.UseHttpsRedirection();
}

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.MapGet("/", () => Results.Redirect("/swagger")).AllowAnonymous();
// Deliberately does not touch the database, so health probes never wake a paused one.
app.MapGet("/health", () => Results.Ok(new { status = "healthy" })).AllowAnonymous().DisableRateLimiting();

app.Run();
return 0;

// Exposes the entry point to WebApplicationFactory in the test project.
public partial class Program { }
