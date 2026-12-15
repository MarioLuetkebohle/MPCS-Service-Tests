using Microsoft.AspNetCore.Mvc;
using MpcsTestService.Services.BusinessServices;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Controllers;

[ApiController]
[Route("api")]
public sealed class TestsController(ITestServices tests) : ControllerBase
{
    /// <summary>Lists saved test scenarios without uploaded bodies.</summary>
    [HttpGet("scenarios")]
    public async Task<ActionResult<ScenarioSummary[]>> List(CancellationToken token) =>
        Ok(await tests.ListAsync(token));

    /// <summary>Loads a scenario, its original messages and expected JSON response.</summary>
    [HttpGet("scenarios/{id}")]
    public async Task<ActionResult<TestScenario>> Get(string id, CancellationToken token) =>
        Ok(await tests.GetAsync(id, token));

    /// <summary>Creates a test scenario without executing any requests.</summary>
    [HttpPost("scenarios")]
    [ProducesResponseType<TestScenario>(StatusCodes.Status201Created)]
    public async Task<ActionResult<TestScenario>> Create(TestScenario scenario, CancellationToken token)
    {
        var saved = await tests.SaveAsync(scenario, null, token);
        return CreatedAtAction(nameof(Get), new { id = saved.Id }, saved);
    }

    /// <summary>Replaces a complete test scenario, including message order.</summary>
    [HttpPut("scenarios/{id}")]
    public async Task<ActionResult<TestScenario>> Update(string id, TestScenario scenario, CancellationToken token) =>
        Ok(await tests.SaveAsync(scenario, id, token));

    /// <summary>Deletes a scenario while preserving existing run reports.</summary>
    [HttpDelete("scenarios/{id}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(string id, CancellationToken token)
    {
        await tests.DeleteAsync(id, token);
        return NoContent();
    }

    /// <summary>Starts one sequential test run from a saved scenario snapshot.</summary>
    [HttpPost("scenarios/{id}/runs")]
    [ProducesResponseType<TestRun>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TestRun>> Start(string id, CancellationToken token)
    {
        var run = await tests.StartAsync(id, token);
        return AcceptedAtAction(nameof(GetRun), new { id = run.Id }, run);
    }

    /// <summary>Loads test progress, observed responses and reference differences.</summary>
    [HttpGet("runs/{id}")]
    public async Task<ActionResult<TestRun>> GetRun(string id, CancellationToken token) =>
        Ok(await tests.GetRunAsync(id, token));

    /// <summary>Lists the latest 25 runs for a scenario, without input snapshots.</summary>
    [HttpGet("runs")]
    public async Task<ActionResult<TestRun[]>> ListRuns([FromQuery] string scenarioId, CancellationToken token) =>
        Ok(await tests.ListRunsAsync(scenarioId, token));
}
