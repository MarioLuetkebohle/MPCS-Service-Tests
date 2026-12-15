using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using MpcsTestService.Services.BusinessServices;

namespace MpcsTestService.Middleware;

public sealed class TestExceptionHandler(ILogger<TestExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token)
    {
        var (status, detail) = exception switch
        {
            ArgumentException => (400, exception.Message),
            KeyNotFoundException => (404, exception.Message),
            RunnerBusyException => (409, exception.Message),
            BadHttpRequestException badRequest => (badRequest.StatusCode, "Invalid or oversized HTTP request."),
            _ => (500, "Unexpected service or database error. See service logs.")
        };
        logger.LogError(exception, "Test service request failed with HTTP {Status}.", status);
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = status, Title = "Test service request failed.", Detail = detail
        }, token);
        return true;
    }
}
