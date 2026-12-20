using System.Text.Json;
using System.Text.Json.Nodes;
using DeskPanel.Agent.Storage;
using DeskPanel.Protocol;

namespace DeskPanel.Agent.Layout;

public sealed class LayoutStore
{
    private const string SchemaId = "https://deskpanel.local/schemas/layout.schema.json";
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
        var outcome = _validator.Validate(SchemaId, layout);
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
            var current = _layout["revision"]?.GetValue<int>() ?? 0;
            var incoming = layout["revision"]?.GetValue<int>() ?? 0;
            if (incoming <= current)
            {
                return new ValidationOutcome(false, [$"Layout changed elsewhere: the saved revision is {current}. Reload and try again."])
                {
                    Conflict = true
                };
            }

            _layout = layout.DeepClone();
            AtomicFile.WriteAllText(_path, _layout.ToJsonString(Indented));
        }

        return outcome;
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private JsonNode LoadInitial()
    {
        if (File.Exists(_path))
        {
            var stored = TryLoadStored();
            if (stored is not null)
            {
                return stored;
            }

            File.Copy(_path, _path + ".corrupt", overwrite: true);
            Console.Error.WriteLine($"Saved layout at {_path} is invalid; kept a copy as {_path}.corrupt and restored the default layout.");
        }

        var layout = DefaultLayout();
        AtomicFile.WriteAllText(_path, layout.ToJsonString(Indented));
        return layout;
    }

    private JsonNode? TryLoadStored()
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(_path));
            if (node is null)
            {
                return null;
            }

            var outcome = _validator.Validate(SchemaId, node);
            return outcome.IsValid && LayoutGrid.FindProblems(node).Count == 0 ? node : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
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
