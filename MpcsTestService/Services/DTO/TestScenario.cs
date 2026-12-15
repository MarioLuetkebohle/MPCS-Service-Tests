namespace MpcsTestService.Services.DTO;

/// <summary>A saved sequence of gateway messages followed by a single GET assertion.</summary>
public sealed record TestScenario
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string GatewayUrl { get; init; } = "";
    public string CheckUrl { get; init; } = "";
    public int WaitBeforeCheckMs { get; init; } = 2000;
    public int ExpectedStatusCode { get; init; } = 200;
    public string[] IgnoredPaths { get; init; } = [];
    public TestStep[] Steps { get; init; } = [];
    public string Reference { get; init; } = "";
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>An original gateway JSON envelope and a delay after its acknowledgement.</summary>
public sealed record TestStep(string Name, string Body, int PauseAfterMs = 0);

/// <summary>A scenario list entry, without uploaded message bodies.</summary>
public sealed record ScenarioSummary(string Id, string Name, DateTimeOffset UpdatedAt);

/// <summary>A reproducible test run, including input snapshot and observed HTTP results.</summary>
public sealed record TestRun
{
    public string Id { get; init; } = "";
    public string ScenarioId { get; init; } = "";
    public string ScenarioName { get; init; } = "";
    public string Status { get; init; } = "Running";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public TestScenario? ScenarioSnapshot { get; init; }
    public StepResult[] Steps { get; init; } = [];
    public JsonDifference[] Differences { get; init; } = [];
    public int? CheckStatusCode { get; init; }
    public string? ActualResponse { get; init; }
    public string? Error { get; init; }
}

/// <summary>A gateway delivery attempt. Failed sends are never retried automatically.</summary>
public sealed record StepResult(string Name, int? StatusCode, string? Response, string? Error = null);

/// <summary>A typed JSON mismatch at an RFC 6901 JSON Pointer.</summary>
public sealed record JsonDifference(string Path, string Expected, string Actual);
