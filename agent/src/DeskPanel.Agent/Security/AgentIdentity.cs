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

        var certificate = File.Exists(certPath)
            ? X509CertificateLoader.LoadPkcs12(File.ReadAllBytes(certPath), password: null, X509KeyStorageFlags.Exportable)
            : CreateAndPersist(certPath);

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

    private static X509Certificate2 CreateAndPersist(string certPath)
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
        var exported = created.Export(X509ContentType.Pfx);
        AtomicFile.WriteAllBytes(certPath, exported);
        return X509CertificateLoader.LoadPkcs12(exported, password: null, X509KeyStorageFlags.Exportable);
    }

    private sealed class StoredIdentity
    {
        public Guid DeviceId { get; set; }
        public string? DisplayName { get; set; }
    }
}
