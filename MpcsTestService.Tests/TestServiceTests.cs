using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MpcsTestService.Services.BusinessServices;
using MpcsTestService.Services.DatabaseFunctions;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Tests;

public sealed class TestServiceTests
{
    [Theory]
    [InlineData("""{"b":[1,2],"a":true}""", """{"a":true,"b":[1.0,2]}""", 0)]
    [InlineData("""{"a":true}""", """{"a":"true"}""", 1)]
    [InlineData("""{"a":null}""", "{}", 1)]
    [InlineData("{}", """{"extra":1}""", 1)]
    [InlineData("[1,2]", "[2,1]", 2)]
    [InlineData("[]", "[null]", 1)]
    public void Comparison_is_complete_structural_and_typed(string reference, string actual, int count) =>
        Assert.Equal(count, JsonComparison.Compare(reference, actual, []).Length);

    [Fact]
    public void Ignored_pointers_support_escaped_names_and_nested_arrays()
    {
        var differences = JsonComparison.Compare(
            """{"a/b":{"~x":1},"items":[{"time":2,"value":true}],"lastData":null}""",
            """{"a/b":{"~x":9},"items":[{"time":8,"value":"true"}]}""",
            ["/a~1b/~0x", "/items/0/time", "/lastData", "/missing"]);
        var difference = Assert.Single(differences);
        Assert.Equal("/items/0/value", difference.Path);
        Assert.Equal("true", difference.Expected);
        Assert.Equal("\"true\"", difference.Actual);
    }

    [Fact]
    public async Task Scenario_upload_reorder_replace_and_delete_are_persisted()
    {
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        var created = await Save(client, Scenario());
        var reversed = created with { Steps = created.Steps.Reverse().ToArray() };
        using var update = await client.PutAsJsonAsync($"/api/scenarios/{created.Id}", reversed);
        update.EnsureSuccessStatusCode();
        var loaded = await client.GetFromJsonAsync<TestScenario>($"/api/scenarios/{created.Id}");
        Assert.Equal(reversed.Steps, loaded!.Steps);
        Assert.Equal(Scenario().Reference, loaded.Reference);
        Assert.Single((await client.GetFromJsonAsync<ScenarioSummary[]>("/api/scenarios"))!);
        using var delete = await client.DeleteAsync($"/api/scenarios/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using var missing = await client.GetAsync($"/api/scenarios/{created.Id}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Runner_sends_in_order_waits_once_then_gets_and_compares_snapshot()
    {
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        var scenario = await Save(client, Scenario() with { WaitBeforeCheckMs = 100 });
        var sent = new List<string>();
        DateTimeOffset? lastSend = null;
        factory.Handler.Respond = async request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                sent.Add(await request.Content!.ReadAsStringAsync());
                lastSend = DateTimeOffset.UtcNow;
                return Json(HttpStatusCode.OK, "{}");
            }
            Assert.True(DateTimeOffset.UtcNow - lastSend >= TimeSpan.FromMilliseconds(85));
            Assert.Equal(2, sent.Count);
            return Json(HttpStatusCode.OK, """{"lastData":"variable","traits":{"enabled":true}}""");
        };
        using var start = await client.PostAsync($"/api/scenarios/{scenario.Id}/runs", null);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        Assert.NotNull(start.Headers.Location);
        var started = (await start.Content.ReadFromJsonAsync<TestRun>())!;
        using var edit = await client.PutAsJsonAsync($"/api/scenarios/{scenario.Id}", scenario with { Reference = "{}" });
        edit.EnsureSuccessStatusCode();
        var run = await Finished(client, started.Id);
        Assert.Equal("Passed", run.Status);
        Assert.Equal(scenario.Steps.Select(step => step.Body), sent);
        Assert.Equal(scenario.Reference, run.ScenarioSnapshot!.Reference);
        Assert.Equal(1, factory.Handler.GetCount);
        Assert.Equal(2, run.Steps.Length);
        Assert.Empty(run.Differences);
        Assert.NotNull(run.FinishedAt);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"traits":{"enabled":"true"}}""", "Failed")]
    [InlineData(HttpStatusCode.NotFound, """{"traits":{"enabled":true}}""", "Failed")]
    [InlineData(HttpStatusCode.OK, "<html>not JSON</html>", "Error")]
    [InlineData(HttpStatusCode.Redirect, "{}", "Failed")]
    public async Task Verification_reports_mismatch_or_invalid_response(HttpStatusCode status, string actual, string expected)
    {
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        var scenario = await Save(client, Scenario());
        factory.Handler.Respond = request => Task.FromResult(Json(
            request.Method == HttpMethod.Get ? status : HttpStatusCode.OK,
            request.Method == HttpMethod.Get ? actual : "{}"));
        var run = await StartAndFinish(client, scenario);
        Assert.Equal(expected, run.Status);
        Assert.Equal(actual, run.ActualResponse);
        Assert.Equal(1, factory.Handler.GetCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_gateway_send_stops_without_retry_or_verification(bool transportError)
    {
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        factory.Handler.Respond = _ => transportError
            ? throw new HttpRequestException("artificial failure")
            : Task.FromResult(Json(HttpStatusCode.ServiceUnavailable, "{}"));
        var run = await StartAndFinish(client, await Save(client, Scenario()));
        Assert.Equal("Error", run.Status);
        Assert.Single(run.Steps);
        Assert.Equal(1, factory.Handler.PostCount);
        Assert.Equal(0, factory.Handler.GetCount);
        Assert.Contains("retry", run.Error);
    }

    [Fact]
    public async Task Concurrent_start_is_rejected_and_completed_run_survives_scenario_deletion()
    {
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        var blocker = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Handler.Respond = _ => blocker.Task;
        var scenario = await Save(client, Scenario());
        using var first = await client.PostAsync($"/api/scenarios/{scenario.Id}/runs", null);
        var run = (await first.Content.ReadFromJsonAsync<TestRun>())!;
        using var second = await client.PostAsync($"/api/scenarios/{scenario.Id}/runs", null);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        factory.Handler.Respond = _ => Task.FromResult(Json(HttpStatusCode.OK, """{"traits":{"enabled":true}}"""));
        blocker.SetResult(Json(HttpStatusCode.OK, "{}"));
        Assert.Equal("Passed", (await Finished(client, run.Id)).Status);
        using var delete = await client.DeleteAsync($"/api/scenarios/{scenario.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var history = await client.GetFromJsonAsync<TestRun[]>($"/api/runs?scenarioId={scenario.Id}");
        Assert.Equal(run.Id, Assert.Single(history!).Id);
    }

    [Theory]
    [InlineData("url")]
    [InlineData("pointer")]
    [InlineData("message")]
    [InlineData("duplicate")]
    [InlineData("delay")]
    [InlineData("credentials")]
    [InlineData("oversizedMessage")]
    [InlineData("tooManyMessages")]
    [InlineData("scenarioSize")]
    public async Task Invalid_scenarios_never_send(string invalid)
    {
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        var scenario = invalid switch
        {
            "url" => Scenario() with { CheckUrl = "http://untrusted.example/check" },
            "pointer" => Scenario() with { IgnoredPaths = ["$.lastData"] },
            "message" => Scenario() with { Steps = [new TestStep("bad", """{"Topic":"t","payload":[]}""")] },
            "duplicate" => Scenario() with { Reference = """{"a":1,"a":2}""" },
            "credentials" => Scenario() with { CheckUrl = "http://user:password@test-target/check" },
            "oversizedMessage" => Scenario() with
            {
                Steps = [new TestStep("large", System.Text.Json.JsonSerializer.Serialize(new
                {
                    Topic = "t", payload = new { data = new string('x', 1_048_576) }
                }))]
            },
            "tooManyMessages" => Scenario() with { Steps = Enumerable.Repeat(Scenario().Steps[0], 101).ToArray() },
            "scenarioSize" => Scenario() with { Reference = "\"" + new string('x', 4_194_305) + "\"" },
            _ => Scenario() with { WaitBeforeCheckMs = -1 }
        };
        using var response = await client.PostAsJsonAsync("/api/scenarios", scenario);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, factory.Handler.PostCount);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task Browser_cross_origin_writes_are_forbidden()
    {
        using var factory = new TestFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Origin", "http://untrusted.example");
        using var response = await client.PostAsJsonAsync("/api/scenarios", Scenario());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Startup_marks_old_runs_interrupted_without_resending()
    {
        var database = new MemoryDatabase();
        var id = Guid.NewGuid().ToString("N");
        await database.SaveRunAsync(new TestRun { Id = id }, true, CancellationToken.None);
        using var factory = new TestFactory(database);
        using var client = factory.CreateClient();
        var run = await client.GetFromJsonAsync<TestRun>($"/api/runs/{id}");
        Assert.Equal("Interrupted", run!.Status);
        Assert.Equal(0, factory.Handler.PostCount);
    }

    private static readonly Dictionary<string, string> KeycloakSettings = new()
    {
        ["Keycloak:Url"] = "http://keycloak/realms/test/",
        ["Keycloak:ClientId"] = "mpcs-tests",
        ["Keycloak:Username"] = "tester",
        ["Keycloak:Password"] = "secret"
    };

    [Fact]
    public async Task Verification_get_uses_keycloak_password_grant_token()
    {
        using var factory = new TestFactory(settings: KeycloakSettings);
        using var client = factory.CreateClient();
        var scenario = await Save(client, Scenario());
        string? tokenForm = null;
        factory.Handler.Respond = async request =>
        {
            if (request.RequestUri!.Host == "keycloak")
            {
                Assert.Equal("http://keycloak/realms/test/protocol/openid-connect/token", request.RequestUri.ToString());
                tokenForm = await request.Content!.ReadAsStringAsync();
                return Json(HttpStatusCode.OK, """{"access_token":"abc","token_type":"Bearer"}""");
            }
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("Bearer abc", request.Headers.Authorization?.ToString());
                return Json(HttpStatusCode.OK, """{"traits":{"enabled":true}}""");
            }
            Assert.Null(request.Headers.Authorization);
            return Json(HttpStatusCode.OK, "{}");
        };
        var run = await StartAndFinish(client, scenario);
        Assert.Equal("Passed", run.Status);
        Assert.Equal("grant_type=password&client_id=mpcs-tests&username=tester&password=secret", tokenForm);
    }

    [Fact]
    public async Task Failed_token_request_reports_error_without_verification_get()
    {
        using var factory = new TestFactory(settings: KeycloakSettings);
        using var client = factory.CreateClient();
        var scenario = await Save(client, Scenario());
        factory.Handler.Respond = request => Task.FromResult(request.RequestUri!.Host == "keycloak"
            ? Json(HttpStatusCode.Unauthorized, """{"error":"invalid_grant"}""")
            : Json(HttpStatusCode.OK, "{}"));
        var run = await StartAndFinish(client, scenario);
        Assert.Equal("Error", run.Status);
        Assert.Contains("HTTP 401", run.Error);
        Assert.Equal(0, factory.Handler.GetCount);
    }

    [Fact]
    public void Partial_keycloak_configuration_fails_startup()
    {
        using var factory = new TestFactory(settings: new Dictionary<string, string> { ["Keycloak:Url"] = "http://keycloak/realms/test" });
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    internal static TestScenario Scenario() => new()
    {
        Name = "Test scenario", GatewayUrl = "http://test-target/messages", CheckUrl = "http://test-target/check",
        WaitBeforeCheckMs = 0, IgnoredPaths = ["/lastData"],
        Steps =
        [
            new("first.json", """{"Topic":"t","header":"0001","payload":{"order":1}}"""),
            new("second.json", """{"Topic":"t","header":"0001","payload":{"order":2}}""")
        ],
        Reference = """{"traits":{"enabled":true}}"""
    };

    internal static async Task<TestScenario> Save(HttpClient client, TestScenario scenario)
    {
        using var response = await client.PostAsJsonAsync("/api/scenarios", scenario);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        return (await response.Content.ReadFromJsonAsync<TestScenario>())!;
    }

    internal static async Task<TestRun> StartAndFinish(HttpClient client, TestScenario scenario)
    {
        using var start = await client.PostAsync($"/api/scenarios/{scenario.Id}/runs", null);
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        return await Finished(client, (await start.Content.ReadFromJsonAsync<TestRun>())!.Id);
    }

    internal static async Task<TestRun> Finished(HttpClient client, string id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var run = (await client.GetFromJsonAsync<TestRun>($"/api/runs/{id}", timeout.Token))!;
            if (run.Status != "Running")
                return run;
            await Task.Delay(20, timeout.Token);
        }
    }

    internal static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

internal sealed class TargetHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, Task<HttpResponseMessage>> Respond { get; set; } =
        _ => Task.FromResult(TestServiceTests.Json(HttpStatusCode.OK, "{}"));
    public int PostCount;
    public int GetCount;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post)
            Interlocked.Increment(ref PostCount);
        else
            Interlocked.Increment(ref GetCount);
        return Respond(request).WaitAsync(cancellationToken);
    }
}

internal sealed class TestFactory(IDatabaseTests? database = null, IDictionary<string, string>? settings = null)
    : WebApplicationFactory<Program>
{
    public TargetHandler Handler { get; } = new();
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("MongoDb:ConnectionString", "mongodb://localhost:1");
        builder.UseSetting("Targets:AllowedOrigins:0", "http://test-target");
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
            builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDatabaseTests>();
            services.AddSingleton(database ?? new MemoryDatabase());
            services.AddHttpClient("targets").ConfigurePrimaryHttpMessageHandler(() => Handler);
        });
    }
}

internal sealed class MemoryDatabase : IDatabaseTests
{
    private readonly ConcurrentDictionary<string, TestScenario> scenarios = new();
    private readonly ConcurrentDictionary<string, TestRun> runs = new();
    public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
    public Task<ScenarioSummary[]> ListScenariosAsync(CancellationToken token) =>
        Task.FromResult(scenarios.Values.Select(s => new ScenarioSummary(s.Id, s.Name, s.UpdatedAt)).ToArray());
    public Task<TestScenario?> GetScenarioAsync(string id, CancellationToken token) =>
        Task.FromResult(scenarios.GetValueOrDefault(id));
    public Task SaveScenarioAsync(TestScenario scenario, bool create, CancellationToken token)
    {
        if (!create && !scenarios.ContainsKey(scenario.Id))
            throw new KeyNotFoundException("Scenario not found.");
        scenarios[scenario.Id] = scenario;
        return Task.CompletedTask;
    }
    public Task<bool> DeleteScenarioAsync(string id, CancellationToken token) => Task.FromResult(scenarios.TryRemove(id, out _));
    public Task SaveRunAsync(TestRun run, bool create, CancellationToken token)
    {
        runs[run.Id] = run;
        return Task.CompletedTask;
    }
    public Task<TestRun?> GetRunAsync(string id, CancellationToken token) => Task.FromResult(runs.GetValueOrDefault(id));
    public Task<TestRun[]> ListRunsAsync(string scenarioId, CancellationToken token) =>
        Task.FromResult(runs.Values.Where(r => r.ScenarioId == scenarioId).ToArray());
    public Task InterruptRunsAsync(CancellationToken token)
    {
        foreach (var run in runs.Values.Where(r => r.Status == "Running"))
            runs[run.Id] = run with { Status = "Interrupted" };
        return Task.CompletedTask;
    }
}
