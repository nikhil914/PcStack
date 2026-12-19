using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;

namespace DeskPanel.Protocol;

public sealed class SchemaValidator
{
    private readonly Dictionary<string, JsonSchema> _schemas = new(StringComparer.Ordinal);
    private readonly EvaluationOptions _options = new()
    {
        OutputFormat = OutputFormat.List,
        RequireFormatValidation = true
    };

    public SchemaValidator(string protocolRoot)
    {
        var schemaDir = ResolveSchemaDirectory(protocolRoot);
        foreach (var file in Directory.GetFiles(schemaDir, "*.json"))
        {
            var schema = JsonSchema.FromFile(file);
            SchemaRegistry.Global.Register(schema);
            if (schema.BaseUri is not null)
            {
                _schemas[schema.BaseUri.ToString()] = schema;
            }

            RegisterDefinitions(file);
        }
    }

    public ValidationOutcome Validate(string schemaId, JsonNode instance)
    {
        if (!_schemas.TryGetValue(schemaId, out var schema))
        {
            throw new InvalidOperationException($"Unknown schema '{schemaId}'.");
        }

        var result = schema.Evaluate(instance, _options);
        var errors = result.IsValid ? Array.Empty<string>() : Flatten(result).ToArray();
        return new ValidationOutcome(result.IsValid, errors);
    }

    public ValidationOutcome ValidateFile(string schemaId, string jsonPath)
    {
        var node = JsonNode.Parse(File.ReadAllText(jsonPath))
            ?? throw new InvalidOperationException($"Empty JSON: {jsonPath}");
        return Validate(schemaId, node);
    }

    private void RegisterDefinitions(string file)
    {
        var document = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
        if (document?["$id"] is not JsonValue idValue || document["$defs"] is not JsonObject defs)
        {
            return;
        }

        var baseId = idValue.GetValue<string>();
        foreach (var (name, node) in defs)
        {
            if (node is null)
            {
                continue;
            }

            var rewritten = RewriteRefs(node.DeepClone(), baseId);
            var defSchema = JsonSchema.FromText(rewritten.ToJsonString());
            SchemaRegistry.Global.Register(defSchema);
            _schemas[$"{baseId}#/$defs/{name}"] = defSchema;
        }
    }

    private static JsonNode RewriteRefs(JsonNode node, string baseId)
    {
        if (node is JsonObject obj)
        {
            if (obj["$ref"] is JsonValue refValue)
            {
                var reference = refValue.GetValue<string>();
                obj["$ref"] = Absolutize(reference, baseId);
            }

            foreach (var property in obj.ToList())
            {
                if (property.Value is not null)
                {
                    RewriteRefs(property.Value, baseId);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item is not null)
                {
                    RewriteRefs(item, baseId);
                }
            }
        }

        return node;
    }

    private static string Absolutize(string reference, string baseId)
    {
        if (reference.StartsWith("https://", StringComparison.Ordinal) ||
            reference.StartsWith("http://", StringComparison.Ordinal))
        {
            return reference;
        }

        if (reference.StartsWith('#'))
        {
            return baseId + reference;
        }

        var hash = reference.IndexOf('#');
        var file = hash >= 0 ? reference[..hash] : reference;
        var fragment = hash >= 0 ? reference[hash..] : string.Empty;
        if (Regex.IsMatch(file, "^[A-Za-z0-9._-]+\\.schema\\.json$"))
        {
            return "https://deskpanel.local/schemas/" + file + fragment;
        }

        return reference;
    }

    private static string ResolveSchemaDirectory(string protocolRoot)
    {
        var nested = Path.Combine(protocolRoot, "schemas");
        if (Directory.Exists(nested))
        {
            return nested;
        }

        var output = Path.Combine(AppContext.BaseDirectory, "schemas");
        if (Directory.Exists(output))
        {
            return output;
        }

        throw new DirectoryNotFoundException("Could not locate protocol schemas.");
    }

    private static IEnumerable<string> Flatten(EvaluationResults results)
    {
        if (results.Errors is not null)
        {
            foreach (var error in results.Errors)
            {
                yield return $"{results.InstanceLocation}: {error.Key} {error.Value}";
            }
        }

        if (results.Details is null)
        {
            yield break;
        }

        foreach (var detail in results.Details)
        {
            foreach (var nested in Flatten(detail))
            {
                yield return nested;
            }
        }
    }
}

public readonly record struct ValidationOutcome(bool IsValid, IReadOnlyList<string> Errors);

public static class LayoutGrid
{
    public static IReadOnlyList<string> FindProblems(JsonNode layout)
    {
        var problems = new List<string>();
        foreach (var pageNode in layout["pages"]?.AsArray() ?? [])
        {
            if (pageNode is null)
            {
                continue;
            }

            var pageId = pageNode["id"]?.GetValue<string>() ?? "?";
            var cols = pageNode["grid"]?["cols"]?.GetValue<int>() ?? 12;
            var rows = pageNode["grid"]?["rows"]?.GetValue<int>() ?? 6;
            var occupied = new HashSet<string>(StringComparer.Ordinal);
            foreach (var widgetNode in pageNode["widgets"]?.AsArray() ?? [])
            {
                if (widgetNode is null)
                {
                    continue;
                }

                var widgetId = widgetNode["id"]?.GetValue<string>() ?? "?";
                var frame = widgetNode["frame"]!;
                var x = frame["x"]!.GetValue<int>();
                var y = frame["y"]!.GetValue<int>();
                var w = frame["w"]!.GetValue<int>();
                var h = frame["h"]!.GetValue<int>();
                if (x + w > cols || y + h > rows)
                {
                    problems.Add($"{pageId}/{widgetId} overflows {cols}x{rows}");
                    continue;
                }

                for (var yy = y; yy < y + h; yy++)
                {
                    for (var xx = x; xx < x + w; xx++)
                    {
                        var key = $"{xx},{yy}";
                        if (!occupied.Add(key))
                        {
                            problems.Add($"{pageId}/{widgetId} overlaps cell {key}");
                        }
                    }
                }
            }
        }

        return problems;
    }
}
