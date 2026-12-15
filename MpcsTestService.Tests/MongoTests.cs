using MongoDB.Bson;
using MongoDB.Driver;
using MpcsTestService.Services.DatabaseFunctions;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Tests;

public sealed class MongoTests
{
    [MongoFact]
    public async Task Scenarios_and_run_snapshots_roundtrip_in_named_database_and_restart_recovery()
    {
        var mongo = new MongoClient(Environment.GetEnvironmentVariable("MPCS_TEST_MONGO_CONNECTION"));
        var database = new DatabaseTests(mongo);
        var id = Guid.NewGuid().ToString("N");
        var runId = Guid.NewGuid().ToString("N");
        try
        {
            await database.InitializeAsync(CancellationToken.None);
            var scenario = TestServiceTests.Scenario() with { Id = id, UpdatedAt = DateTimeOffset.UtcNow };
            await database.SaveScenarioAsync(scenario, true, CancellationToken.None);
            var loaded = (await database.GetScenarioAsync(id, CancellationToken.None))!;
            Assert.Equal(scenario.Steps, loaded.Steps);
            Assert.Equal(scenario.Reference, loaded.Reference);
            Assert.Contains(await database.ListScenariosAsync(CancellationToken.None), s => s.Id == id);
            var run = new TestRun
            {
                Id = runId, ScenarioId = id, ScenarioName = scenario.Name, ScenarioSnapshot = scenario,
                StartedAt = DateTimeOffset.UtcNow
            };
            await database.SaveRunAsync(run, true, CancellationToken.None);
            await database.InterruptRunsAsync(CancellationToken.None);
            var recovered = (await database.GetRunAsync(runId, CancellationToken.None))!;
            Assert.Equal("Interrupted", recovered.Status);
            Assert.Equal(scenario.Steps, recovered.ScenarioSnapshot!.Steps);
            Assert.Equal(scenario.Reference, recovered.ScenarioSnapshot.Reference);
            Assert.NotNull(recovered.FinishedAt);
            Assert.Null(Assert.Single(await database.ListRunsAsync(id, CancellationToken.None)).ScenarioSnapshot);
            Assert.True(await database.DeleteScenarioAsync(id, CancellationToken.None));
            Assert.NotNull(await database.GetRunAsync(runId, CancellationToken.None));
        }
        finally
        {
            await database.DeleteScenarioAsync(id, CancellationToken.None);
            await mongo.GetDatabase(DatabaseTests.DatabaseName).GetCollection<BsonDocument>("runs")
                .DeleteOneAsync(new BsonDocument("_id", runId));
        }
    }
}

internal sealed class MongoFactAttribute : FactAttribute
{
    public MongoFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MPCS_TEST_MONGO_CONNECTION")))
            Skip = "Set MPCS_TEST_MONGO_CONNECTION to an isolated test MongoDB.";
    }
}
