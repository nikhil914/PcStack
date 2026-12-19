using System.Security.Cryptography;
using System.Text.Json;
using DeskPanel.Agent.Storage;

namespace DeskPanel.Agent.Security;

public sealed class TokenStore
{
    private readonly string _path;
    private readonly Dictionary<string, PairedPhone> _tokens = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public TokenStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "tokens.json");
        foreach (var phone in Load(_path))
        {
            if (!string.IsNullOrEmpty(phone.BearerToken))
            {
                _tokens[phone.BearerToken] = phone;
            }
        }
    }

    private static List<PairedPhone> Load(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<PairedPhone>>(File.ReadAllText(path)) ?? [];
        }
        catch (JsonException)
        {
            File.Copy(path, path + ".corrupt", overwrite: true);
            Console.Error.WriteLine($"Paired phone list at {path} is unreadable; kept a copy as {path}.corrupt and started empty.");
            return [];
        }
    }

    public string Issue(Guid phoneDeviceId, string displayName)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        lock (_gate)
        {
            _tokens[token] = new PairedPhone
            {
                BearerToken = token,
                PhoneDeviceId = phoneDeviceId,
                DisplayName = displayName,
                Scopes = ["telemetry.read", "action.invoke", "layout.read", "ota.read"]
            };
            Persist();
        }

        return token;
    }

    public bool TryGet(string token, out PairedPhone phone)
    {
        lock (_gate)
        {
            return _tokens.TryGetValue(token, out phone!);
        }
    }

    public IReadOnlyList<PairedPhone> List()
    {
        lock (_gate)
        {
            return _tokens.Values.ToList();
        }
    }

    private void Persist()
    {
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_tokens.Values.ToList()));
    }
}

public sealed class PairedPhone
{
    public string BearerToken { get; set; } = "";
    public Guid PhoneDeviceId { get; set; }
    public string DisplayName { get; set; } = "";
    public string[] Scopes { get; set; } = [];
}
