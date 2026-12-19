using System.Security.Cryptography;
using DeskPanel.Agent.Discovery;
using DeskPanel.Agent.Security;

namespace DeskPanel.Agent.Pairing;

public sealed class PairingService
{
    private readonly AgentIdentity _identity;
    private readonly TokenStore _tokens;
    private readonly int _lanPort;
    private readonly object _gate = new();
    private string _oneTimeToken = CreateToken();
    private PairingSession? _session;

    public PairingService(AgentIdentity identity, TokenStore tokens, int lanPort)
    {
        _identity = identity;
        _tokens = tokens;
        _lanPort = lanPort;
    }

    public QrPayload CurrentQr()
    {
        lock (_gate)
        {
            return new QrPayload
            {
                ProtocolVersion = 1,
                DeviceId = _identity.DeviceId,
                DisplayName = _identity.DisplayName,
                Hostnames = NetworkAddresses.Hostnames(),
                LanIps = NetworkAddresses.LanIps(),
                Port = _lanPort,
                CertSha256 = _identity.CertSha256,
                OneTimePairingToken = _oneTimeToken
            };
        }
    }

    public string? CurrentVerificationCode
    {
        get
        {
            lock (_gate)
            {
                return _session is { Completed: false } ? _session.VerificationCode : null;
            }
        }
    }

    public Guid? CurrentSessionId
    {
        get
        {
            lock (_gate)
            {
                return _session is { Completed: false } ? _session.SessionId : null;
            }
        }
    }

    public PairConfirmResult ConfirmDesktop()
    {
        lock (_gate)
        {
            if (_session is null)
            {
                return PairConfirmResult.Expired();
            }

            return Confirm(_session.SessionId, _session.VerificationCode, "desktop");
        }
    }

    public PairStartResult Start(string oneTimeToken, Guid phoneDeviceId, string displayName)
    {
        lock (_gate)
        {
            var expected = System.Text.Encoding.UTF8.GetBytes(_oneTimeToken);
            var actual = System.Text.Encoding.UTF8.GetBytes(oneTimeToken);
            if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual))
            {
                return PairStartResult.Fail();
            }

            _session = new PairingSession
            {
                SessionId = Guid.NewGuid(),
                PhoneDeviceId = phoneDeviceId,
                DisplayName = displayName,
                VerificationCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"),
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
            };
            return PairStartResult.Ok(_session.SessionId, _session.VerificationCode, _session.ExpiresAt);
        }
    }

    public PairConfirmResult Confirm(Guid sessionId, string verificationCode, string side)
    {
        lock (_gate)
        {
            if (_session is null || _session.SessionId != sessionId)
            {
                return PairConfirmResult.Expired();
            }

            if (_session.Completed && _session.IssuedToken is not null)
            {
                return PairConfirmResult.Paired(_session.IssuedToken, _identity.DeviceId, _identity.CertSha256);
            }

            if (_session.ExpiresAt < DateTimeOffset.UtcNow)
            {
                _session = null;
                return PairConfirmResult.Expired();
            }

            if (!string.Equals(_session.VerificationCode, verificationCode, StringComparison.Ordinal))
            {
                return PairConfirmResult.Rejected();
            }

            if (string.Equals(side, "phone", StringComparison.OrdinalIgnoreCase))
            {
                _session.PhoneConfirmed = true;
            }
            else if (string.Equals(side, "desktop", StringComparison.OrdinalIgnoreCase))
            {
                _session.DesktopConfirmed = true;
            }
            else
            {
                return PairConfirmResult.Rejected();
            }

            if (_session.PhoneConfirmed && _session.DesktopConfirmed)
            {
                var token = _tokens.Issue(_session.PhoneDeviceId, _session.DisplayName);
                _session.Completed = true;
                _session.IssuedToken = token;
                _oneTimeToken = CreateToken();
                return PairConfirmResult.Paired(token, _identity.DeviceId, _identity.CertSha256);
            }

            return _session.PhoneConfirmed
                ? PairConfirmResult.PendingDesktop()
                : PairConfirmResult.PendingPhone();
        }
    }

    private static string CreateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private sealed class PairingSession
    {
        public Guid SessionId { get; init; }
        public Guid PhoneDeviceId { get; init; }
        public string DisplayName { get; init; } = "";
        public string VerificationCode { get; init; } = "";
        public DateTimeOffset ExpiresAt { get; init; }
        public bool PhoneConfirmed { get; set; }
        public bool DesktopConfirmed { get; set; }
        public bool Completed { get; set; }
        public string? IssuedToken { get; set; }
    }
}

public sealed class QrPayload
{
    public int ProtocolVersion { get; set; }
    public Guid DeviceId { get; set; }
    public string DisplayName { get; set; } = "";
    public string[] Hostnames { get; set; } = [];
    public string[] LanIps { get; set; } = [];
    public int Port { get; set; }
    public string CertSha256 { get; set; } = "";
    public string OneTimePairingToken { get; set; } = "";
}

public readonly record struct PairStartResult(bool Success, Guid SessionId, string VerificationCode, DateTimeOffset ExpiresAt)
{
    public static PairStartResult Fail() => new(false, Guid.Empty, "", DateTimeOffset.MinValue);
    public static PairStartResult Ok(Guid id, string code, DateTimeOffset expires) => new(true, id, code, expires);
}

public sealed class PairConfirmResult
{
    public string Status { get; init; } = "";
    public string? BearerToken { get; init; }
    public string[]? Scopes { get; init; }
    public Guid? AgentDeviceId { get; init; }
    public string? CertSha256 { get; init; }

    public static PairConfirmResult PendingDesktop() => new() { Status = "pendingDesktop" };
    public static PairConfirmResult PendingPhone() => new() { Status = "pendingPhone" };
    public static PairConfirmResult Rejected() => new() { Status = "rejected" };
    public static PairConfirmResult Expired() => new() { Status = "expired" };
    public static PairConfirmResult Paired(string token, Guid agentId, string cert) => new()
    {
        Status = "paired",
        BearerToken = token,
        Scopes = ["telemetry.read", "action.invoke", "layout.read", "ota.read"],
        AgentDeviceId = agentId,
        CertSha256 = cert
    };
}
