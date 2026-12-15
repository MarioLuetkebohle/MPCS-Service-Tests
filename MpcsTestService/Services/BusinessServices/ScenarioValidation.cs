using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MpcsTestService.Infrastructure;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Services.BusinessServices;

public sealed class ScenarioValidation(IOptions<TargetOptions> options)
{
    public void Validate(TestScenario scenario)
    {
        if (string.IsNullOrWhiteSpace(scenario.Name) || scenario.Name.Length > 100)
            throw new ArgumentException("Name must contain 1 to 100 characters.");
        ValidateUrl(scenario.GatewayUrl);
        ValidateUrl(scenario.CheckUrl);
        if (scenario.WaitBeforeCheckMs is < 0 or > 300000)
            throw new ArgumentException("WaitBeforeCheckMs must be between 0 and 300000.");
        if (scenario.ExpectedStatusCode is < 100 or > 599)
            throw new ArgumentException("ExpectedStatusCode must be between 100 and 599.");
        if (scenario.Steps is null || scenario.Steps.Length is < 1 or > 100)
            throw new ArgumentException("A scenario must contain 1 to 100 messages.");
        if (scenario.IgnoredPaths is null || scenario.IgnoredPaths.Length > 100 ||
            scenario.IgnoredPaths.Any(path => !JsonComparison.IsPointer(path)))
            throw new ArgumentException("IgnoredPaths must be up to 100 RFC 6901 JSON Pointers, e.g. /lastData.");
        try
        {
            if (string.IsNullOrWhiteSpace(scenario.Reference))
                throw new ArgumentException("A JSON reference is required.");
            JsonComparison.ValidateJson(scenario.Reference);
            foreach (var step in scenario.Steps)
            {
                if (step is null || string.IsNullOrWhiteSpace(step.Name) || step.Name.Length > 200 ||
                    step.PauseAfterMs is < 0 or > 60000 || string.IsNullOrWhiteSpace(step.Body))
                    throw new ArgumentException("Each step needs a name, JSON body and PauseAfterMs between 0 and 60000.");
                if (Encoding.UTF8.GetByteCount(step.Body) > 1_048_576)
                    throw new ArgumentException("Each gateway message must be at most 1 MiB.");
                JsonComparison.ValidateJson(step.Body);
                using var document = JsonDocument.Parse(step.Body);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("Gateway messages must be JSON objects.");
                var properties = root.EnumerateObject().ToArray();
                var topic = properties.Where(p => p.Name.Equals("topic", StringComparison.OrdinalIgnoreCase)).ToArray();
                var payload = properties.Where(p => p.Name.Equals("payload", StringComparison.OrdinalIgnoreCase)).ToArray();
                var header = properties.Where(p => p.Name.Equals("header", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (topic.Length != 1 || topic[0].Value.ValueKind != JsonValueKind.String ||
                    !System.Text.RegularExpressions.Regex.IsMatch(topic[0].Value.GetString()!,
                        @"\A(?!\.{1,2}\z)[a-zA-Z0-9._-]{1,249}\z") ||
                    payload.Length != 1 || payload[0].Value.ValueKind != JsonValueKind.Object ||
                    header.Length > 1 || (header.Length == 1 && header[0].Value.ValueKind != JsonValueKind.Null &&
                        (header[0].Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(header[0].Value.GetString()))))
                    throw new ArgumentException("Each gateway message requires a valid Topic, object payload and optional nonblank string header.");
            }
        }
        catch (JsonException)
        {
            throw new ArgumentException("Messages and reference must be valid JSON without duplicate property names.");
        }
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(scenario)) > 4_194_304)
            throw new ArgumentException("The complete scenario must be at most 4 MiB.");
    }

    public void ValidateUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !options.Value.AllowedOrigins.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Target URLs must use HTTP(S), without credentials or fragments, and match Targets:AllowedOrigins.");
    }
}
