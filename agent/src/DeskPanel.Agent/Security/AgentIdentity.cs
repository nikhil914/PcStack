using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskPanel.Agent.Storage;

namespace DeskPanel.Agent.Security;

public sealed class AgentIdentity
{
    public required Guid DeviceId { get; init; }
    public required string DisplayName { get; init; }
    public required X509Certificate2 Certificate { get; init; }
    public required string CertSha256 { get; init; }
}

public sealed class IdentityStore
{
    private readonly string _directory;

    public IdentityStore(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(_directory);
    }

    public AgentIdentity LoadOrCreate()
    {
        var idPath = Path.Combine(_directory, "identity.json");
        var certPath = Path.Combine(_directory, "agent.pfx");

        Guid deviceId;
        string displayName = Environment.MachineName;
        var stored = ReadStoredIdentity(idPath);
        if (stored is not null)
        {
            deviceId = stored.DeviceId == Guid.Empty ? Guid.NewGuid() : stored.DeviceId;
            if (!string.IsNullOrWhiteSpace(stored.DisplayName))
            {
                displayName = stored.DisplayName;
            }
        }
        else
        {
            deviceId = Guid.NewGuid();
        }

        AtomicFile.WriteAllText(idPath, JsonSerializer.Serialize(new StoredIdentity
        {
            DeviceId = deviceId,
            DisplayName = displayName
        }));

        var pfx = LoadOrCreatePfx(certPath);
        var certificate = X509CertificateLoader.LoadPkcs12(pfx, password: null, X509KeyStorageFlags.Exportable);

        return new AgentIdentity
        {
            DeviceId = deviceId,
            DisplayName = displayName,
            Certificate = certificate,
            CertSha256 = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant()
        };
    }

    private static StoredIdentity? ReadStoredIdentity(string idPath)
    {
        if (!File.Exists(idPath))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StoredIdentity>(File.ReadAllText(idPath));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// On Windows the PKCS#12 bytes are kept DPAPI-protected for the current user in agent.pfx.protected;
    /// an older plain agent.pfx is migrated once and deleted. Elsewhere agent.pfx stays as it was.
    /// </summary>
    private static byte[] LoadOrCreatePfx(string certPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (File.Exists(certPath))
            {
                return File.ReadAllBytes(certPath);
            }

            var created = CreatePfx();
            AtomicFile.WriteAllBytes(certPath, created);
            return created;
        }

        var protectedPath = certPath + ".protected";
        if (File.Exists(protectedPath))
        {
            return ProtectedData.Unprotect(File.ReadAllBytes(protectedPath), Entropy, DataProtectionScope.CurrentUser);
        }

        var pfx = File.Exists(certPath) ? File.ReadAllBytes(certPath) : CreatePfx();
        AtomicFile.WriteAllBytes(protectedPath, ProtectedData.Protect(pfx, Entropy, DataProtectionScope.CurrentUser));
        if (File.Exists(certPath))
        {
            File.Delete(certPath);
        }

        return pfx;
    }

    private static readonly byte[] Entropy = "DeskPanel.Agent.Identity"u8.ToArray();

    private static byte[] CreatePfx()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(
            "CN=DeskPanel",
            ecdsa,
            HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName(Environment.MachineName);
        san.AddIpAddress(System.Net.IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());

        using var created = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(10));
        return created.Export(X509ContentType.Pfx);
    }

    private sealed class StoredIdentity
    {
        public Guid DeviceId { get; set; }
        public string? DisplayName { get; set; }
    }
}
