using System.Security.Cryptography;
using DeskPanel.Agent.Discovery;
using DeskPanel.Agent.Security;

namespace DeskPanel.Agent.Pairing;

public sealed class PairingService
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(5);
    private const int MaxFailuresPerMinute = 5;

    private readonly AgentIdentity _identity;
    private readonly TokenStore _tokens;
    private readonly int _lanPort;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _failures = new(StringComparer.Ordinal);
    private string _oneTimeToken = "";
    private DateTimeOffset _tokenIssuedAt;
    private PairingSession? _session;

    public PairingService(AgentIdentity identity, TokenStore tokens, int lanPort, TimeProvider? clock = null)
    {
        _identity = identity;
        _tokens = tokens;
        _lanPort = lanPort;
        _clock = clock ?? TimeProvider.System;
        RotateToken();
    }

    private DateTimeOffset Now => _clock.GetUtcNow();

    public QrPayload CurrentQr()
    {
        lock (_gate)
        {
            if (Now - _tokenIssuedAt >= TokenLifetime)
            {
                RotateToken();
            }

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

    public PairingStatus Status()
    {
        lock (_gate)
        {
            var session = PendingSession();
            return session is null
                ? new PairingStatus { Pending = false }
                : new PairingStatus
                {
                    Pending = true,
                    SessionId = session.SessionId,
                    PhoneName = session.DisplayName,
                    VerificationCode = session.VerificationCode,
                    PhoneConfirmed = session.PhoneConfirmed,
                    ExpiresAt = session.ExpiresAt
                };
        }
    }

    /// <summary>True while a client has hit the failure limit within the last minute.</summary>
    public bool IsThrottled(string client)
    {
        lock (_gate)
        {
            return RecentFailures(client).Count >= MaxFailuresPerMinute;
        }
    }

    public PairConfirmResult ConfirmDesktop(Guid sessionId)
    {
        lock (_gate)
        {
            var session = PendingSession();
            if (session is null || session.SessionId != sessionId)
            {
                return PairConfirmResult.Expired();
            }

            return ConfirmLocked(session.SessionId, session.VerificationCode, "desktop", client: null);
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            if (_session is { Completed: false })
            {
                _session = null;
            }
        }
    }

    public PairStartResult Start(string oneTimeToken, Guid phoneDeviceId, string displayName, string client = "")
    {
        lock (_gate)
        {
            var expected = System.Text.Encoding.UTF8.GetBytes(_oneTimeToken);
            var actual = System.Text.Encoding.UTF8.GetBytes(oneTimeToken ?? "");
            var tokenValid = expected.Length == actual.Length &&
                CryptographicOperations.FixedTimeEquals(expected, actual) &&
                Now - _tokenIssuedAt < TokenLifetime;
            if (!tokenValid)
            {
                RecordFailure(client);
                return PairStartResult.Fail();
            }

            if (PendingSession() is not null)
            {
                return PairStartResult.Busy();
            }

            _session = new PairingSession
            {
                SessionId = Guid.NewGuid(),
                PhoneDeviceId = phoneDeviceId,
                DisplayName = TrimName(displayName),
                VerificationCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6"),
                ExpiresAt = Now + SessionLifetime
            };
            RotateToken();
            return PairStartResult.Ok(_session.SessionId, _session.VerificationCode, _session.ExpiresAt);
        }
    }

    public PairConfirmResult Confirm(Guid sessionId, string verificationCode, string side, string client = "")
    {
        lock (_gate)
        {
            return ConfirmLocked(sessionId, verificationCode, side, client);
        }
    }

    private PairConfirmResult ConfirmLocked(Guid sessionId, string verificationCode, string side, string? client)
    {
        if (_session is null || _session.SessionId != sessionId)
        {
            if (client is not null)
            {
                RecordFailure(client);
            }

            return PairConfirmResult.Expired();
        }

        if (_session.Completed && _session.IssuedToken is not null)
        {
            return PairConfirmResult.Paired(_session.IssuedToken, _identity.DeviceId, _identity.CertSha256);
        }

        if (_session.ExpiresAt < Now)
        {
            _session = null;
            return PairConfirmResult.Expired();
        }

        if (!string.Equals(_session.VerificationCode, verificationCode, StringComparison.Ordinal))
        {
            if (client is not null)
            {
                RecordFailure(client);
            }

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
            RotateToken();
            return PairConfirmResult.Paired(token, _identity.DeviceId, _identity.CertSha256);
        }

        return _session.PhoneConfirmed
            ? PairConfirmResult.PendingDesktop()
            : PairConfirmResult.PendingPhone();
    }

    private PairingSession? PendingSession() =>
        _session is { Completed: false } session && session.ExpiresAt >= Now ? session : null;

    private void RotateToken()
    {
        _oneTimeToken = CreateToken();
        _tokenIssuedAt = Now;
    }

    private Queue<DateTimeOffset> RecentFailures(string client)
    {
        if (!_failures.TryGetValue(client, out var queue))
        {
            queue = new Queue<DateTimeOffset>();
            _failures[client] = queue;
        }

        while (queue.Count > 0 && Now - queue.Peek() > TimeSpan.FromMinutes(1))
        {
            queue.Dequeue();
        }

        return queue;
    }

    private void RecordFailure(string client) => RecentFailures(client).Enqueue(Now);

    private static string TrimName(string? name)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > 64 ? clean[..64] : clean;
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

public sealed class PairingStatus
{
    public bool Pending { get; init; }
    public Guid? SessionId { get; init; }
    public string? PhoneName { get; init; }
    public string? VerificationCode { get; init; }
    public bool PhoneConfirmed { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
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

public readonly record struct PairStartResult(bool Success, bool IsBusy, Guid SessionId, string VerificationCode, DateTimeOffset ExpiresAt)
{
    public static PairStartResult Fail() => new(false, false, Guid.Empty, "", DateTimeOffset.MinValue);
    public static PairStartResult Busy() => new(false, true, Guid.Empty, "", DateTimeOffset.MinValue);
    public static PairStartResult Ok(Guid id, string code, DateTimeOffset expires) => new(true, false, id, code, expires);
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
