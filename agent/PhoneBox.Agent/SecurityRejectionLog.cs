using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

public sealed record SecurityRejectionEntry(
    [property: JsonPropertyName("timestamp")] string Timestamp,
    [property: JsonPropertyName("eventType")] string EventType,
    [property: JsonPropertyName("actionId")] string ActionId,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("device")] string Device,
    [property: JsonPropertyName("targetId")] string TargetId,
    [property: JsonPropertyName("clientIp")] string ClientIp);

/// <summary>
/// Server-issued, single-use confirmation challenges (leases) with a short TTL.
/// Bound to both the exact target identifier (<c>shortcut:id</c>, <c>shortcut:id:hold:target</c>, <c>kill:pid:N</c>,
/// <c>kill:proc:name</c>) and the calling device identity, and consumed atomically on first use.
/// </summary>
public sealed class ActionConfirmations(Func<long>? nowMs = null, long ttlMs = ActionConfirmations.DefaultTtlMs)
{
    public const long DefaultTtlMs = 30_000;
    private const int MaxPending = 128;

    private sealed record LeaseEntry(string Target, string Device, long IssuedAt);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, LeaseEntry> _pending = new(StringComparer.Ordinal);
    private readonly Func<long> _now = nowMs ?? (() => Environment.TickCount64);
    private readonly long _ttlMs = ttlMs > 0 ? ttlMs : DefaultTtlMs;

    public static ActionConfirmations Shared { get; } = new();
    internal static readonly AsyncLocal<ActionConfirmations?> Current = new();

    public string Arm(string target, string? device)
    {
        var normTarget = (target ?? "").Trim();
        var normDevice = NormalizeDevice(device);
        var now = _now();
        lock (_gate)
        {
            SweepLocked(now);
            if (_pending.Count >= MaxPending)
            {
                var oldest = _pending.OrderBy(p => p.Value.IssuedAt).First().Key;
                _pending.Remove(oldest);
            }
            var lease = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            _pending[lease] = new LeaseEntry(normTarget, normDevice, now);
            return lease;
        }
    }

    public bool Consume(string? lease, string target, string? device) =>
        TryConsume(lease, target, device, out _);

    public bool TryConsume(string? lease, string target, string? device, out string failureReason)
    {
        if (string.IsNullOrWhiteSpace(lease))
        {
            failureReason = SecurityRejectionLog.MissingConfirmation;
            return false;
        }
        var normTarget = (target ?? "").Trim();
        var normDevice = NormalizeDevice(device);
        var now = _now();
        lock (_gate)
        {
            if (!_pending.Remove(lease.Trim(), out var entry))
            {
                SweepLocked(now);
                failureReason = SecurityRejectionLog.InvalidOrExpiredConfirmation;
                return false;
            }
            SweepLocked(now);
            if (now - entry.IssuedAt < 0 || now - entry.IssuedAt > _ttlMs)
            {
                failureReason = SecurityRejectionLog.InvalidOrExpiredConfirmation;
                return false;
            }
            if (!string.Equals(entry.Target, normTarget, StringComparison.Ordinal)
                || !string.Equals(entry.Device, normDevice, StringComparison.Ordinal))
            {
                failureReason = SecurityRejectionLog.InvalidOrExpiredConfirmation;
                return false;
            }
            failureReason = "";
            return true;
        }
    }

    private void SweepLocked(long now)
    {
        foreach (var key in _pending.Where(p => now - p.Value.IssuedAt > _ttlMs || now - p.Value.IssuedAt < 0).Select(p => p.Key).ToArray())
            _pending.Remove(key);
    }

    public static string NormalizeDevice(string? device) =>
        string.IsNullOrWhiteSpace(device) ? "local" : device.Trim();
}

/// <summary>
/// Appends security rejection events (missing confirmation, unknown action, unauthorized custom command,
/// unconfirmed process termination, protected process, unauthorized request) in JSON Lines (.jsonl) format to
/// <c>~/Library/Application Support/PhoneBox/logs/security-rejections.jsonl</c> on macOS (or configured path).
/// Rotates files (.1, .2, .3) when exceeding <see cref="DefaultMaxBytes"/> (5 MB) and never writes secrets or tokens.
/// </summary>
public sealed partial class SecurityRejectionLog(string? path = null, TimeProvider? clock = null, long maxBytes = SecurityRejectionLog.DefaultMaxBytes)
{
    public const long DefaultMaxBytes = 5 * 1024 * 1024; // 5 MB
    public const int MaxRotatedFiles = 3;
    public const int MaxFieldChars = 128;

    // Event types
    public const string QuickActionRejected = "quick_action_rejected";
    public const string CustomCommandRejected = "custom_command_rejected";
    public const string ProcessKillRejected = "process_kill_rejected";
    public const string UnauthorizedRequest = "unauthorized_request";

    // Rejection reasons
    public const string MissingConfirmation = "missing_confirmation";
    public const string InvalidOrExpiredConfirmation = "invalid_or_expired_confirmation";
    public const string UnknownAction = "unknown_action";
    public const string UnauthorizedCustomCommand = "unauthorized_custom_command";
    public const string KillDisabled = "kill_disabled";
    public const string ProtectedProcess = "protected_process";
    public const string InvalidValue = "invalid_value";
    public const string InvalidActionId = "invalid_action_id";
    public const string AutomatedTriggerBlocked = "automated_trigger_blocked";
    public const string MissingOrInvalidToken = "missing_or_invalid_token";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
    };

    /// <summary>Per-test override so tests running without an explicit instance write to their isolated temp file.</summary>
    internal static readonly AsyncLocal<SecurityRejectionLog?> Current = new();

    public static SecurityRejectionLog Shared { get; } = new();

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly long _maxBytes = maxBytes > 0 ? maxBytes : DefaultMaxBytes;

    public string FilePath { get; } = AppPaths.ResolveSecurityLogPath(path);

    public SecurityRejectionEntry Record(
        string? actionId,
        string reason,
        string? clientIp = null,
        string? device = null,
        AgentConfig? cfg = null,
        string? eventType = null)
    {
        var secrets = CollectSecrets(cfg);
        var cleanAction = Sanitize(actionId, "unknown", secrets);
        var cleanReason = Sanitize(reason, UnknownAction, secrets);
        var cleanIp = Sanitize(clientIp, "127.0.0.1", secrets);
        var cleanDevice = Sanitize(string.IsNullOrWhiteSpace(device) ? cleanIp : device, cleanIp, secrets);
        var resolvedEventType = Sanitize(
            string.IsNullOrWhiteSpace(eventType) ? InferEventType(cleanAction, cleanReason) : eventType,
            QuickActionRejected,
            secrets);
        var ts = _clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

        var entry = new SecurityRejectionEntry(
            Timestamp: ts,
            EventType: resolvedEventType,
            ActionId: cleanAction,
            Reason: cleanReason,
            Device: cleanDevice,
            TargetId: cleanAction,
            ClientIp: cleanIp);

        var line = JsonSerializer.Serialize(entry, JsonOpts) + "\n";
        var lineBytes = Encoding.UTF8.GetByteCount(line);

        lock (_gate)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) AppPaths.EnsurePrivateDirectory(dir);
                RotateIfNeededLocked(lineBytes);
                if (!File.Exists(FilePath))
                {
                    AppPaths.WriteAllTextPrivate(FilePath, line);
                }
                else
                {
                    File.AppendAllText(FilePath, line, new UTF8Encoding(false));
                    AppPaths.RestrictToOwner(FilePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return entry;
    }

    private void RotateIfNeededLocked(int incomingBytes)
    {
        if (!File.Exists(FilePath)) return;
        var info = new FileInfo(FilePath);
        if (info.Length + incomingBytes <= _maxBytes) return;

        for (var i = MaxRotatedFiles; i >= 1; i--)
        {
            var src = i == 1 ? FilePath : $"{FilePath}.{i - 1}";
            var dst = $"{FilePath}.{i}";
            if (!File.Exists(src)) continue;
            File.Move(src, dst, overwrite: true);
            AppPaths.RestrictToOwner(dst);
        }
    }

    private static string InferEventType(string actionId, string reason)
    {
        if (reason == MissingOrInvalidToken) return UnauthorizedRequest;
        if (reason is KillDisabled or ProtectedProcess
            || actionId.StartsWith("pid:", StringComparison.OrdinalIgnoreCase)
            || actionId.StartsWith("proc:", StringComparison.OrdinalIgnoreCase))
            return ProcessKillRejected;
        if (reason == UnauthorizedCustomCommand)
            return CustomCommandRejected;
        return QuickActionRejected;
    }

    public IReadOnlyList<SecurityRejectionEntry> ReadEntries()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath)) return [];
            var list = new List<SecurityRejectionEntry>();
            foreach (var line in File.ReadLines(FilePath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    if (JsonSerializer.Deserialize<SecurityRejectionEntry>(line) is { } entry)
                        list.Add(entry);
                }
                catch (JsonException) { }
            }
            return list;
        }
    }

    private static readonly ConcurrentDictionary<string, string> SessionCredentialToDevice = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> DeviceToSessionCredential = new(StringComparer.Ordinal);

    public static void BindAuthenticatedSession(string? credential, string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(credential) || string.IsNullOrWhiteSpace(deviceId)) return;
        var credHash = HashSessionCredential(credential.Trim());
        var normDev = deviceId.Trim();
        SessionCredentialToDevice[credHash] = normDev;
        DeviceToSessionCredential[normDev] = credHash;
    }

    public static void ClearAuthenticatedSessions()
    {
        SessionCredentialToDevice.Clear();
        DeviceToSessionCredential.Clear();
    }

    private static string HashSessionCredential(string rawCredential) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawCredential)))[..16];

    /// <summary>
    /// Derives the authenticated caller's device identity from the server-authenticated pairing session
    /// (<c>Authorization</c> bearer key / <c>__Host-phonebox-browser</c> session cookie / <c>PhoneBox.AuthenticatedDevice</c>)
    /// rather than trusting an unverified <c>X-PhoneBox-Device</c> header.
    /// If <c>X-PhoneBox-Device</c> is present and conflicts with the authenticated session's device identity,
    /// <c>DeviceMismatch</c> is <c>true</c> so the caller immediately rejects the request.
    /// </summary>
    public static (string ClientIp, string Device, bool DeviceMismatch) ResolveAuthenticatedCaller(HttpContext? ctx)
    {
        if (ctx is null) return ("127.0.0.1", "local", false);
        var ip = ctx.Connection.RemoteIpAddress?.ToString();
        if (string.IsNullOrWhiteSpace(ip)) ip = "127.0.0.1";
        var headerDevice = ctx.Request.Headers["X-PhoneBox-Device"].ToString().Trim();

        if (ctx.Items.TryGetValue("PhoneBox.AuthenticatedDevice", out var itemObj)
            && itemObj is string authDevice
            && !string.IsNullOrWhiteSpace(authDevice))
        {
            var mismatch = !string.IsNullOrEmpty(headerDevice)
                           && !string.Equals(headerDevice, authDevice, StringComparison.Ordinal);
            return (ip, authDevice, mismatch);
        }

        var rawAuth = ctx.Request.Headers.Authorization.ToString().Trim();
        if (string.IsNullOrEmpty(rawAuth) && ctx.Request.Cookies.TryGetValue("__Host-phonebox-browser", out var browserCookie) && !string.IsNullOrWhiteSpace(browserCookie))
            rawAuth = "cookie:" + browserCookie.Trim();
        if (string.IsNullOrEmpty(rawAuth) && ctx.Request.Headers.TryGetValue("X-PhoneBox-Session", out var sessionHdr) && !string.IsNullOrWhiteSpace(sessionHdr.ToString()))
            rawAuth = "session:" + sessionHdr.ToString().Trim();

        if (!string.IsNullOrEmpty(rawAuth))
        {
            var credHash = HashSessionCredential(rawAuth);
            if (SessionCredentialToDevice.TryGetValue(credHash, out var boundDevice))
            {
                var mismatch = !string.IsNullOrEmpty(headerDevice)
                               && !string.Equals(headerDevice, boundDevice, StringComparison.Ordinal);
                return (ip, boundDevice, mismatch);
            }

            if (!string.IsNullOrEmpty(headerDevice))
            {
                if (DeviceToSessionCredential.TryGetValue(headerDevice, out var existingCredHash)
                    && !string.Equals(existingCredHash, credHash, StringComparison.Ordinal))
                {
                    return (ip, "session:" + credHash, true);
                }
                SessionCredentialToDevice[credHash] = headerDevice;
                DeviceToSessionCredential[headerDevice] = credHash;
                return (ip, headerDevice, false);
            }

            var derived = "session:" + credHash;
            SessionCredentialToDevice[credHash] = derived;
            DeviceToSessionCredential[derived] = credHash;
            return (ip, derived, false);
        }

        if (!string.IsNullOrEmpty(headerDevice) && DeviceToSessionCredential.ContainsKey(headerDevice))
        {
            return (ip, ip, true);
        }

        var fallbackDevice = string.IsNullOrEmpty(headerDevice) ? ip : headerDevice;
        return (ip, fallbackDevice, false);
    }

    public static (string ClientIp, string Device) CallerOf(HttpContext? ctx)
    {
        var (ip, device, _) = ResolveAuthenticatedCaller(ctx);
        return (ip, device);
    }

    private static string[] CollectSecrets(AgentConfig? cfg)
    {
        if (cfg is null) return [];
        string?[] candidates =
        [
            cfg.Lan?.Token,
            cfg.Lan?.WebhookToken,
            cfg.Slack?.Token,
            cfg.HomeAssistant?.Token,
            cfg.Controls?.SpotifyToken,
            cfg.Controls?.SpotifyRefreshToken,
            cfg.Controls?.PlexToken,
            cfg.Steam?.ApiKey,
            cfg.Discord?.ClientSecret,
            cfg.Photos?.ImmichKey,
            cfg.Jellyfin?.ApiKey,
        ];
        return candidates
            .Where(s => !string.IsNullOrWhiteSpace(s) && s.Trim().Length >= 4)
            .Select(s => s!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    internal static string Sanitize(string? value, string fallback, IReadOnlyList<string>? knownSecrets = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch is '\r' or '\n' or '\t' or '\u2028' or '\u2029') sb.Append(' ');
            else if (!char.IsControl(ch)) sb.Append(ch);
        }
        var text = sb.ToString().Trim();
        if (text.Length == 0) return fallback;

        if (knownSecrets is not null)
        {
            foreach (var secret in knownSecrets)
            {
                if (!string.IsNullOrEmpty(secret))
                    text = text.Replace(secret, "[REDACTED]", StringComparison.OrdinalIgnoreCase);
            }
        }

        text = AuthSchemeRegex().Replace(text, "[REDACTED]");
        text = QuerySecretRegex().Replace(text, "$1=[REDACTED]");
        text = KnownTokenPrefixRegex().Replace(text, "[REDACTED]");
        return TruncateUtf16Safe(text, MaxFieldChars);
    }

    /// <summary>Truncates to at most <paramref name="maxChars"/> UTF-16 code units without splitting a surrogate pair.</summary>
    public static string TruncateUtf16Safe(string text, int maxChars = MaxFieldChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars) return text ?? "";
        var cut = char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
        return text[..cut];
    }

    [GeneratedRegex(@"\b(?:Bearer|Basic)\s+[^\s,;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthSchemeRegex();

    [GeneratedRegex(@"\b(token|access_token|refresh_token|api_key|apikey|key|secret|password|passwd|auth|authorization)\s*[:=]\s*[^\s&;,""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuerySecretRegex();

    [GeneratedRegex(@"\b(?:xox[baprs]-[A-Za-z0-9\-]+|sk-[A-Za-z0-9_\-]{8,}|gh[pousr]_[A-Za-z0-9_]{8,})\b", RegexOptions.CultureInvariant)]
    private static partial Regex KnownTokenPrefixRegex();
}
