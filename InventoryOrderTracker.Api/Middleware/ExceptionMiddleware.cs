using System.Net;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InventoryOrderTracker.Api.Middleware;

public class ExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The caller went away; there is nobody to answer.
        }
        catch (Exception ex) when (!context.Response.HasStarted && IsDatabaseUnavailable(ex))
        {
            // The serverless database pauses when idle and the retries in Program.cs normally
            // ride out the resume. This is what callers see if it still is not reachable.
            _logger.LogWarning(ex, "Database unavailable");

            context.Response.Headers.RetryAfter = "20";
            await WriteError(context, HttpStatusCode.ServiceUnavailable,
                "The demo database is waking up or temporarily unavailable. Try again in a moment.",
                "DATABASE_UNAVAILABLE");
        }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            _logger.LogError(ex, "Unhandled exception");

            await WriteError(context, HttpStatusCode.InternalServerError,
                "An unexpected error occurred.", "INTERNAL_ERROR");
        }
    }

    /// <summary>
    /// True when the failure is "could not reach or open the database" rather than a bug or
    /// a rejected write: retries ran out, the connection could not be made, or SQL Server
    /// reported a severity that means the session or server is not usable.
    /// </summary>
    public static bool IsDatabaseUnavailable(Exception exception)
    {
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (ex is DbUpdateException)
                return false;
            if (ex is RetryLimitExceededException)
                return true;
            if (ex is SqlException sql)
                return sql.Class >= 17 || UnavailableErrorNumbers.Contains(sql.Number);
        }

        return false;
    }

    // Azure SQL: database unavailable/resuming, service busy, cannot open database,
    // connection timeouts and network-level failures.
    private static readonly HashSet<int> UnavailableErrorNumbers = new()
    {
        40613, 40197, 40501, 40540, 49918, 49919, 49920, 4060, 10928, 10929, -2, 53, 64, 233, 10053, 10054, 10060,
    };

    private static async Task WriteError(HttpContext context, HttpStatusCode status, string message, string code)
    {
        context.Response.StatusCode = (int)status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(new { message, code }));
    }
}
