using System.Net;
using System.Text;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using MpcsTestService.Infrastructure;
using MpcsTestService.Services.DatabaseFunctions;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Services.BusinessServices;

public sealed class RunnerBusyException() : Exception("Another test is running. Wait for it to finish.");

public sealed class TokenRequestException(string message) : Exception(message);

public sealed class TestRunner(IDatabaseTests database, IHttpClientFactory clients,
    IOptions<KeycloakOptions> keycloak, IHostApplicationLifetime lifetime, ILogger<TestRunner> logger) : BackgroundService
{
    private readonly Channel<TestRun> queue = Channel.CreateUnbounded<TestRun>(
        new UnboundedChannelOptions { SingleReader = true });
    private int busy;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await database.InitializeAsync(cancellationToken);
        await database.InterruptRunsAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    public async Task<TestRun> StartRunAsync(TestScenario scenario, CancellationToken token)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            throw new RunnerBusyException();
        try
        {
            var run = new TestRun
            {
                Id = Guid.NewGuid().ToString("N"), ScenarioId = scenario.Id, ScenarioName = scenario.Name,
                ScenarioSnapshot = scenario, StartedAt = DateTimeOffset.UtcNow
            };
            await database.SaveRunAsync(run, true, token);
            if (!queue.Writer.TryWrite(run))
                throw new InvalidOperationException("Run queue is closed.");
            return run;
        }
        catch
        {
            Interlocked.Exchange(ref busy, 0);
            throw;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var queued in queue.Reader.ReadAllAsync(stoppingToken))
        {
            var run = queued;
            try
            {
                var scenario = run.ScenarioSnapshot!;
                using var client = clients.CreateClient("targets");
                foreach (var step in scenario.Steps)
                {
                    var result = await SendStepAsync(client, scenario.GatewayUrl, step, stoppingToken);
                    run = run with { Steps = [.. run.Steps, result] };
                    await database.SaveRunAsync(run, false, stoppingToken);
                    if (result.Error is not null)
                    {
                        run = run with { Status = "Error", Error = result.Error };
                        break;
                    }
                    await Task.Delay(step.PauseAfterMs, stoppingToken);
                }
                if (run.Status == "Running")
                {
                    await Task.Delay(scenario.WaitBeforeCheckMs, stoppingToken);
                    using var check = new HttpRequestMessage(HttpMethod.Get, scenario.CheckUrl);
                    if (keycloak.Value.Enabled)
                        check.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                            await RequestTokenAsync(client, stoppingToken));
                    using var response = await client.SendAsync(check, HttpCompletionOption.ResponseHeadersRead, stoppingToken);
                    var actual = await ReadLimitedAsync(response, 1_048_576, stoppingToken);
                    run = run with { ActualResponse = actual, CheckStatusCode = (int)response.StatusCode };
                    JsonComparison.ValidateJson(actual);
                    var differences = JsonComparison.Compare(scenario.Reference, actual, scenario.IgnoredPaths);
                    run = run with
                    {
                        Differences = differences,
                        Status = differences.Length == 0 && (int)response.StatusCode == scenario.ExpectedStatusCode ? "Passed" : "Failed",
                        Error = (int)response.StatusCode == scenario.ExpectedStatusCode ? null : "Verification HTTP status differs from the reference status."
                    };
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                run = run with { Status = "Interrupted", Error = "Service stopped; delivery may have occurred. No automatic resend." };
            }
            catch (TokenRequestException exception)
            {
                logger.LogWarning("Run {RunId}: {Error}", run.Id, exception.Message);
                run = run with { Status = "Error", Error = $"Verification not sent: {exception.Message}" };
            }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
            {
                logger.LogWarning(exception, "Run {RunId} failed during verification.", run.Id);
                run = run with { Status = "Error", Error = "Verification failed: HTTP timeout, network error, oversized response or invalid JSON. See service logs." };
            }
            catch (Exception exception)
            {
                logger.LogCritical(exception, "Run {RunId} cannot continue. Stopping service to prevent unrecorded sends.", run.Id);
                lifetime.StopApplication();
                throw;
            }
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await database.SaveRunAsync(run with { FinishedAt = DateTimeOffset.UtcNow }, false, timeout.Token);
            }
            catch (Exception exception)
            {
                logger.LogCritical(exception, "Cannot persist final result for run {RunId}. Stopping service.", run.Id);
                lifetime.StopApplication();
                throw;
            }
            finally
            {
                Interlocked.Exchange(ref busy, 0);
            }
        }
    }

    private async Task<StepResult> SendStepAsync(HttpClient client, string url, TestStep step, CancellationToken token)
    {
        try
        {
            using var body = new StringContent(step.Body, Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            var text = await ReadLimitedAsync(response, 16384, token);
            return new StepResult(step.Name, (int)response.StatusCode, text,
                response.StatusCode == HttpStatusCode.OK ? null :
                    "Gateway did not acknowledge delivery with HTTP 200. Stopped; no automatic retry.");
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            if (token.IsCancellationRequested)
                throw;
            logger.LogWarning(exception, "Gateway delivery outcome unknown for step {StepName}.", step.Name);
            return new StepResult(step.Name, null, null,
                "Gateway delivery outcome unknown (network error, timeout or oversized response). Stopped; no automatic retry.");
        }
    }

    private async Task<string> RequestTokenAsync(HttpClient client, CancellationToken token)
    {
        var options = keycloak.Value;
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = options.ClientId,
            ["username"] = options.Username,
            ["password"] = options.Password
        });
        try
        {
            using var response = await client.PostAsync(options.TokenEndpoint, form, token);
            var text = await ReadLimitedAsync(response, 65536, token);
            if (!response.IsSuccessStatusCode)
                throw new TokenRequestException($"Keycloak token request returned HTTP {(int)response.StatusCode}.");
            using var json = JsonDocument.Parse(text);
            return json.RootElement.TryGetProperty("access_token", out var accessToken) &&
                   accessToken.ValueKind == JsonValueKind.String && accessToken.GetString() is { Length: > 0 } value
                ? value
                : throw new TokenRequestException("Keycloak token response contains no access_token.");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or JsonException ||
                                          (exception is OperationCanceledException && !token.IsCancellationRequested))
        {
            throw new TokenRequestException($"Keycloak token request failed ({exception.GetType().Name}).");
        }
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + count > maxBytes)
                throw new InvalidDataException("Target response exceeds the configured size limit.");
            buffer.Write(chunk, 0, count);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
