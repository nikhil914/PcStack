using System.Text.Json;
using System.Text.Json.Nodes;
using DeskPanel.Protocol;

namespace DeskPanel.Agent.Layout;

public sealed class LayoutStore
{
    private readonly string _path;
    private readonly SchemaValidator _validator;
    private readonly object _gate = new();
    private JsonNode _layout;

    public LayoutStore(string directory, SchemaValidator validator)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "layout.json");
        _validator = validator;
        _layout = LoadInitial();
    }

    public JsonNode Current
    {
        get
        {
            lock (_gate)
            {
                return _layout.DeepClone();
            }
        }
    }

    public int Revision
    {
        get
        {
            lock (_gate)
            {
                return _layout["revision"]?.GetValue<int>() ?? 1;
            }
        }
    }

    public ValidationOutcome Replace(JsonNode layout)
    {
        var outcome = _validator.Validate("https://deskpanel.local/schemas/layout.schema.json", layout);
        if (!outcome.IsValid)
        {
            return outcome;
        }

        var problems = LayoutGrid.FindProblems(layout);
        if (problems.Count > 0)
        {
            return new ValidationOutcome(false, problems);
        }

        lock (_gate)
        {
            _layout = layout.DeepClone();
            File.WriteAllText(_path, _layout.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        return outcome;
    }

    private JsonNode LoadInitial()
    {
        if (File.Exists(_path))
        {
            return JsonNode.Parse(File.ReadAllText(_path)) ?? DefaultLayout();
        }

        var layout = DefaultLayout();
        File.WriteAllText(_path, layout.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return layout;
    }

    private static JsonNode DefaultLayout()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "layout.default.json"),
            Path.Combine(ProtocolPaths.FindProtocolRoot(), "examples", "layout.default.json")
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                return JsonNode.Parse(File.ReadAllText(path))!;
            }
        }

        throw new FileNotFoundException("Default layout is missing.");
    }
}
