using System.Security.Cryptography;
using System.Text.Json;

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
        if (File.Exists(_path))
        {
            var loaded = JsonSerializer.Deserialize<List<PairedPhone>>(File.ReadAllText(_path)) ?? [];
            foreach (var phone in loaded)
            {
                _tokens[phone.BearerToken] = phone;
            }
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
        File.WriteAllText(_path, JsonSerializer.Serialize(_tokens.Values.ToList()));
    }
}

public sealed class PairedPhone
{
    public string BearerToken { get; set; } = "";
    public Guid PhoneDeviceId { get; set; }
    public string DisplayName { get; set; } = "";
    public string[] Scopes { get; set; } = [];
}
