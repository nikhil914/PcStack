using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskPanel.Agent.Storage;

namespace DeskPanel.Agent.Security;

/// <summary>Paired phones. Only SHA-256 hashes of bearer tokens are kept on disk and in memory.</summary>
public sealed class TokenStore
{
    private readonly string _path;
    private readonly Dictionary<string, PairedPhone> _phones = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public TokenStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "tokens.json");
        var migrated = false;
        foreach (var phone in Load(_path))
        {
            if (!string.IsNullOrEmpty(phone.BearerToken))
            {
                phone.TokenHash = Hash(phone.BearerToken);
                phone.BearerToken = null;
                migrated = true;
            }

            if (!string.IsNullOrEmpty(phone.TokenHash))
            {
                _phones[phone.TokenHash] = phone;
            }
        }

        if (migrated)
        {
            lock (_gate)
            {
                Persist();
            }
        }
    }

    public string Issue(Guid phoneDeviceId, string displayName)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        lock (_gate)
        {
            var hash = Hash(token);
            _phones[hash] = new PairedPhone
            {
                TokenHash = hash,
                PhoneDeviceId = phoneDeviceId,
                DisplayName = displayName,
                PairedAt = DateTimeOffset.UtcNow,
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
            return _phones.TryGetValue(Hash(token), out phone!);
        }
    }

    /// <summary>Short stable id for a paired phone, safe to show in the settings page.</summary>
    public static string PublicId(PairedPhone phone) => phone.TokenHash[..16];

    public PairedPhone? Find(string publicId)
    {
        lock (_gate)
        {
            return _phones.Values.FirstOrDefault(p => PublicId(p) == publicId);
        }
    }

    public bool Rename(string publicId, string name)
    {
        lock (_gate)
        {
            var phone = _phones.Values.FirstOrDefault(p => PublicId(p) == publicId);
            if (phone is null)
            {
                return false;
            }

            phone.DisplayName = name;
            Persist();
            return true;
        }
    }

    public PairedPhone? Revoke(string publicId)
    {
        lock (_gate)
        {
            var phone = _phones.Values.FirstOrDefault(p => PublicId(p) == publicId);
            if (phone is null)
            {
                return null;
            }

            _phones.Remove(phone.TokenHash);
            Persist();
            return phone;
        }
    }

    public void MarkSeen(string tokenHash)
    {
        lock (_gate)
        {
            if (_phones.TryGetValue(tokenHash, out var phone))
            {
                phone.LastSeen = DateTimeOffset.UtcNow;
                Persist();
            }
        }
    }

    public IReadOnlyList<PairedPhone> List()
    {
        lock (_gate)
        {
            return _phones.Values.ToList();
        }
    }

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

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

    private void Persist()
    {
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_phones.Values.ToList()));
    }
}

public sealed class PairedPhone
{
    public string TokenHash { get; set; } = "";

    /// <summary>Only read from files written before tokens were hashed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BearerToken { get; set; }

    public Guid PhoneDeviceId { get; set; }
    public string DisplayName { get; set; } = "";
    public DateTimeOffset? PairedAt { get; set; }
    public DateTimeOffset? LastSeen { get; set; }
    public string[] Scopes { get; set; } = [];
}
