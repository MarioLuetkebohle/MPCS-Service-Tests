using MpcsTestService.Services.DatabaseFunctions;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Services.BusinessServices;

public interface ITestServices
{
    Task<ScenarioSummary[]> ListAsync(CancellationToken token);
    Task<TestScenario> GetAsync(string id, CancellationToken token);
    Task<TestScenario> SaveAsync(TestScenario scenario, string? id, CancellationToken token);
    Task DeleteAsync(string id, CancellationToken token);
    Task<TestRun> StartAsync(string scenarioId, CancellationToken token);
    Task<TestRun> GetRunAsync(string id, CancellationToken token);
    Task<TestRun[]> ListRunsAsync(string scenarioId, CancellationToken token);
}

public sealed class TestServices(IDatabaseTests database, ScenarioValidation validation, TestRunner runner) : ITestServices
{
    public Task<ScenarioSummary[]> ListAsync(CancellationToken token) => database.ListScenariosAsync(token);

    public async Task<TestScenario> GetAsync(string id, CancellationToken token) =>
        await database.GetScenarioAsync(id, token) ?? throw new KeyNotFoundException("Scenario not found.");

    public async Task<TestScenario> SaveAsync(TestScenario scenario, string? id, CancellationToken token)
    {
        validation.Validate(scenario);
        var saved = scenario with { Id = id ?? Guid.NewGuid().ToString("N"), UpdatedAt = DateTimeOffset.UtcNow };
        await database.SaveScenarioAsync(saved, id is null, token);
        return saved;
    }

    public async Task DeleteAsync(string id, CancellationToken token)
    {
        if (!await database.DeleteScenarioAsync(id, token))
            throw new KeyNotFoundException("Scenario not found.");
    }

    public async Task<TestRun> StartAsync(string scenarioId, CancellationToken token)
    {
        var scenario = await GetAsync(scenarioId, token);
        validation.Validate(scenario);
        return await runner.StartRunAsync(scenario, token);
    }

    public async Task<TestRun> GetRunAsync(string id, CancellationToken token) =>
        await database.GetRunAsync(id, token) ?? throw new KeyNotFoundException("Run not found.");

    public Task<TestRun[]> ListRunsAsync(string scenarioId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(scenarioId))
            throw new ArgumentException("scenarioId is required.");
        return database.ListRunsAsync(scenarioId, token);
    }
}
