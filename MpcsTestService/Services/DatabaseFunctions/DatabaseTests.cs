using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Services.DatabaseFunctions;

public interface IDatabaseTests
{
    Task InitializeAsync(CancellationToken token);
    Task<ScenarioSummary[]> ListScenariosAsync(CancellationToken token);
    Task<TestScenario?> GetScenarioAsync(string id, CancellationToken token);
    Task SaveScenarioAsync(TestScenario scenario, bool create, CancellationToken token);
    Task<bool> DeleteScenarioAsync(string id, CancellationToken token);
    Task SaveRunAsync(TestRun run, bool create, CancellationToken token);
    Task<TestRun?> GetRunAsync(string id, CancellationToken token);
    Task<TestRun[]> ListRunsAsync(string scenarioId, CancellationToken token);
    Task InterruptRunsAsync(CancellationToken token);
}

public sealed class DatabaseTests(IMongoClient client) : IDatabaseTests
{
    public const string DatabaseName = "MPCS_MS_TESTS";
    private readonly IMongoCollection<BsonDocument> scenarios = client.GetDatabase(DatabaseName).GetCollection<BsonDocument>("scenarios");
    private readonly IMongoCollection<BsonDocument> runs = client.GetDatabase(DatabaseName).GetCollection<BsonDocument>("runs");

    public async Task InitializeAsync(CancellationToken token)
    {
        await client.GetDatabase(DatabaseName).RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: token);
        await scenarios.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("name")), cancellationToken: token);
        await runs.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("scenarioId").Descending("startedAt")), cancellationToken: token);
    }

    public async Task<ScenarioSummary[]> ListScenariosAsync(CancellationToken token)
    {
        var documents = await scenarios.Find(FilterDefinition<BsonDocument>.Empty).Sort("{ name: 1, _id: 1 }")
            .Project("{ _id: 1, name: 1, updatedAt: 1 }").Limit(1000).ToListAsync(token);
        return documents.Select(d => new ScenarioSummary(d["_id"].AsString, d["name"].AsString,
            new DateTimeOffset(d["updatedAt"].ToUniversalTime()))).ToArray();
    }

    public async Task<TestScenario?> GetScenarioAsync(string id, CancellationToken token) =>
        Read<TestScenario>(await scenarios.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync(token));

    public async Task SaveScenarioAsync(TestScenario scenario, bool create, CancellationToken token)
    {
        var document = new BsonDocument
        {
            ["_id"] = scenario.Id, ["name"] = scenario.Name, ["updatedAt"] = scenario.UpdatedAt.UtcDateTime,
            ["content"] = JsonSerializer.Serialize(scenario)
        };
        if (create)
            await scenarios.InsertOneAsync(document, cancellationToken: token);
        else if ((await scenarios.ReplaceOneAsync(Builders<BsonDocument>.Filter.Eq("_id", scenario.Id),
                     document, cancellationToken: token)).MatchedCount == 0)
            throw new KeyNotFoundException("Scenario not found.");
    }

    public async Task<bool> DeleteScenarioAsync(string id, CancellationToken token) =>
        (await scenarios.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id), token)).DeletedCount == 1;

    public async Task SaveRunAsync(TestRun run, bool create, CancellationToken token)
    {
        var document = new BsonDocument
        {
            ["_id"] = run.Id, ["scenarioId"] = run.ScenarioId, ["status"] = run.Status,
            ["startedAt"] = run.StartedAt.UtcDateTime, ["content"] = JsonSerializer.Serialize(run)
        };
        if (create)
            await runs.InsertOneAsync(document, cancellationToken: token);
        else if ((await runs.ReplaceOneAsync(Builders<BsonDocument>.Filter.Eq("_id", run.Id),
                     document, cancellationToken: token)).MatchedCount == 0)
            throw new KeyNotFoundException("Run not found.");
    }

    public async Task<TestRun?> GetRunAsync(string id, CancellationToken token) =>
        Read<TestRun>(await runs.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync(token));

    public async Task<TestRun[]> ListRunsAsync(string scenarioId, CancellationToken token)
    {
        var documents = await runs.Find(Builders<BsonDocument>.Filter.Eq("scenarioId", scenarioId))
            .Sort("{ startedAt: -1, _id: -1 }").Limit(25).ToListAsync(token);
        return documents.Select(d => Read<TestRun>(d)! with { ScenarioSnapshot = null }).ToArray();
    }

    public async Task InterruptRunsAsync(CancellationToken token)
    {
        var documents = await runs.Find(Builders<BsonDocument>.Filter.Eq("status", "Running")).ToListAsync(token);
        foreach (var document in documents)
        {
            var run = Read<TestRun>(document)!;
            await SaveRunAsync(run with
            {
                Status = "Interrupted", FinishedAt = DateTimeOffset.UtcNow,
                Error = "Service restarted. Delivery may have occurred; this run will not be resumed or resent."
            }, false, token);
        }
    }

    private static T? Read<T>(BsonDocument? document) where T : class =>
        document is null ? null : JsonSerializer.Deserialize<T>(document["content"].AsString)
            ?? throw new InvalidDataException("Stored test document is invalid.");
}
