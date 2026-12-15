using System.Text.Json;
using System.Text.Json.Nodes;
using MpcsTestService.Services.DTO;

namespace MpcsTestService.Services.BusinessServices;

public static class JsonComparison
{
    public static bool IsPointer(string? path) =>
        path is not null && path.StartsWith('/') &&
        !System.Text.RegularExpressions.Regex.IsMatch(path, "~(?![01])");

    public static JsonDifference[] Compare(string reference, string actual, IEnumerable<string> ignoredPaths)
    {
        var expectedNode = JsonNode.Parse(reference);
        var actualNode = JsonNode.Parse(actual);
        var ignored = ignoredPaths.ToHashSet(StringComparer.Ordinal);
        var differences = new List<JsonDifference>();
        Visit(expectedNode, actualNode, "");
        return differences.ToArray();

        void Visit(JsonNode? expected, JsonNode? received, string path)
        {
            if (ignored.Contains(path) || JsonNode.DeepEquals(expected, received) || differences.Count >= 200)
                return;
            if (expected is JsonObject expectedObject && received is JsonObject actualObject)
            {
                foreach (var key in expectedObject.Select(item => item.Key)
                             .Union(actualObject.Select(item => item.Key), StringComparer.Ordinal))
                {
                    var childPath = path + "/" + key.Replace("~", "~0").Replace("/", "~1");
                    if (ignored.Contains(childPath))
                        continue;
                    var hasExpected = expectedObject.TryGetPropertyValue(key, out var expectedValue);
                    var hasActual = actualObject.TryGetPropertyValue(key, out var actualValue);
                    if (!hasExpected || !hasActual)
                        Add(childPath, hasExpected ? Display(expectedValue) : "<missing>",
                            hasActual ? Display(actualValue) : "<missing>");
                    else
                        Visit(expectedValue, actualValue, childPath);
                }
            }
            else if (expected is JsonArray expectedArray && received is JsonArray actualArray)
            {
                for (var index = 0; index < Math.Max(expectedArray.Count, actualArray.Count); index++)
                {
                    var childPath = path + "/" + index;
                    if (ignored.Contains(childPath))
                        continue;
                    if (index >= expectedArray.Count || index >= actualArray.Count)
                        Add(childPath, index < expectedArray.Count ? Display(expectedArray[index]) : "<missing>",
                            index < actualArray.Count ? Display(actualArray[index]) : "<missing>");
                    else
                        Visit(expectedArray[index], actualArray[index], childPath);
                }
            }
            else
                Add(path, Display(expected), Display(received));
        }

        void Add(string path, string expected, string received)
        {
            if (differences.Count < 200)
                differences.Add(new JsonDifference(path, expected, received));
        }
    }

    private static string Display(JsonNode? value)
    {
        var text = value?.ToJsonString() ?? "null";
        return text.Length <= 256 ? text : text[..256] + "...";
    }

    public static void ValidateJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        CheckDuplicates(document.RootElement);
    }

    private static void CheckDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new JsonException("Duplicate JSON properties are not supported.");
                CheckDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var value in element.EnumerateArray())
                CheckDuplicates(value);
    }
}
