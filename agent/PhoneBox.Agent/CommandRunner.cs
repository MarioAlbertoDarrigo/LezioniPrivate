using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace PhoneBox.Agent;

public sealed record CommandResult(string Output, long At, bool Ok, bool Running, double DurationMs, bool ConfirmationRequired = false);

/// <summary>
/// Runs the PowerShell/shell commands of "command" widgets (<c>B8-1</c>). Commands live only in config.json on this PC;
/// HTTP <c>GET</c> requests (<see cref="GetSnapshot"/>) never start a process and only read cached output or report
/// <c>ConfirmationRequired = true</c>. Execution always passes through <see cref="IUserCommandGate"/>.
/// </summary>
public sealed class CommandRunner(ConfigStore cfg, ILogger<CommandRunner> log, IUserCommandGate? gate = null)
{
    private const int MaxOutput = 4000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly ConcurrentDictionary<string, CommandResult> _results = new();
    private readonly ConcurrentDictionary<string, byte> _running = new();

    /// <summary>
    /// Pure read-only snapshot for HTTP <c>GET /api/widget/{page}/{widget}</c> (<c>B8-1</c>).
    /// Never starts a worker or child process under any circumstance.
    /// </summary>
    public CommandResult? GetSnapshot(string pageId, string widgetId)
    {
        var w = FindWidget(pageId, widgetId);
        if (w is null) return null;
        var command = ResolveCommand(w);
        var prefix = $"{pageId}/{widgetId}:";
        var key = $"{prefix}{command.GetHashCode()}";
        var liveKey = FindWidget(pageId, widgetId) is { } current ? $"{prefix}{ResolveCommand(current).GetHashCode()}" : null;
        foreach (var k in _results.Keys)
            if (k.StartsWith(prefix, StringComparison.Ordinal) && k != key && k != liveKey)
                _results.TryRemove(k, out _);

        var cached = _results.GetValueOrDefault(key);
        var running = _running.ContainsKey(key);
        if (cached is not null)
            return cached with { Running = running };

        var empty = command.Trim() == "";
        return new CommandResult(empty ? "(no command)" : "(confirmation required)", 0, empty, running, 0, ConfirmationRequired: !empty);
    }

    /// <returns>The cached result (possibly stale or empty while the first run is in progress), or null if there is no such widget.</returns>
    public CommandResult? Get(string pageId, string widgetId, bool force = false, string? lease = null, string? device = null, IUserCommandGate? gateOverride = null)
    {
        var w = FindWidget(pageId, widgetId);
        if (w is null) return null;
        var command = ResolveCommand(w);
        var interval = Math.Clamp(w.Int("interval") ?? 30, 5, 86400);
        var prefix = $"{pageId}/{widgetId}:";
        var key = $"{prefix}{command.GetHashCode()}";
        // Drop the results of commands this widget no longer has. Against the settings as they are now, not the ones
        // this request read: a request that read an older command must not evict the result of the current one.
        var liveKey = FindWidget(pageId, widgetId) is { } current ? $"{prefix}{ResolveCommand(current).GetHashCode()}" : null;
        foreach (var k in _results.Keys)
            if (k.StartsWith(prefix, StringComparison.Ordinal) && k != key && k != liveKey)
                _results.TryRemove(k, out _);

        var activeGate = gateOverride ?? gate ?? UserCommandGate.Current;
        var targetId = $"{pageId}/{widgetId}";
        if (ReferenceEquals(activeGate, UserCommandGate.Shared))
        {
            var conf = ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
            if (!conf.TryConsume(lease, UserCommandGate.FormatLeaseTarget("command-widget", targetId), device, out var reason))
            {
                var currentCfg = cfg.Get();
                var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
                secLog.Record(targetId, reason, device: device, cfg: currentCfg, eventType: SecurityRejectionLog.CustomCommandRejected);
                var existing = _results.GetValueOrDefault(key);
                var isRunning = _running.ContainsKey(key);
                return existing is not null
                    ? existing with { Running = isRunning, ConfirmationRequired = true }
                    : new CommandResult(command.Trim() == "" ? "(no command)" : "(confirmation required)", 0, false, isRunning, 0, ConfirmationRequired: true);
            }
        }

        var cached = _results.GetValueOrDefault(key);
        var now = Now();
        var stale = cached is null || now - cached.At < 0 || now - cached.At >= interval * 1000L;
        if ((stale || force) && command.Trim() != "" && _running.TryAdd(key, 0))
            _ = StartWorker(async () =>
            {
                try
                {
                    // Checked again when the worker starts: the page may have been hidden, or the command changed,
                    // while this run waited to be scheduled. Checked once more for its result (below).
                    if (!StillCurrent(pageId, widgetId, command)) return;
                    var res = await RunAsync(targetId, command, activeGate, lease, device, alreadyConsumed: true);
                    if (StillCurrent(pageId, widgetId, command))
                        _results[key] = res;
                }
                finally { _running.TryRemove(key, out _); }
            });
        var running = _running.ContainsKey(key);
        return cached is null
            ? new CommandResult(command.Trim() == "" ? "(no command)" : "", 0, true, running, 0)
            : cached with { Running = running };
    }

    public async Task<(UserCommandGateDecision Decision, CommandResult? Result)> RunConfirmedAsync(
        string pageId,
        string widgetId,
        string? lease = null,
        string? device = null,
        string? clientIp = null,
        ActionConfirmations? confirmations = null,
        SecurityRejectionLog? securityLog = null,
        IUserCommandGate? gateOverride = null)
    {
        var w = FindWidget(pageId, widgetId);
        if (w is null) return (UserCommandGateDecision.Allowed, null);
        var activeGate = gateOverride ?? gate ?? UserCommandGate.Current;
        var targetId = $"{pageId}/{widgetId}";
        if (ReferenceEquals(activeGate, UserCommandGate.Shared))
        {
            var conf = confirmations ?? ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
            var callerDevice = string.IsNullOrWhiteSpace(device) ? (clientIp ?? "local") : device;
            if (!conf.TryConsume(lease, UserCommandGate.FormatLeaseTarget("command-widget", targetId), callerDevice, out var reason))
            {
                var currentCfg = cfg.Get();
                var secLog = securityLog ?? SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
                secLog.Record(targetId, reason, clientIp, callerDevice, currentCfg, SecurityRejectionLog.CustomCommandRejected);
                var dec = reason == SecurityRejectionLog.InvalidOrExpiredConfirmation
                    ? UserCommandGateDecision.InvalidOrExpiredConfirmation
                    : UserCommandGateDecision.MissingConfirmation;
                return (dec, new CommandResult("(confirmation required)", 0, false, false, 0, ConfirmationRequired: true));
            }
        }

        var command = ResolveCommand(w);
        var key = $"{pageId}/{widgetId}:{command.GetHashCode()}";
        var res = await RunAsync(targetId, command, activeGate, lease, device, alreadyConsumed: true).ConfigureAwait(false);
        if (StillCurrent(pageId, widgetId, command))
            _results[key] = res;
        return (UserCommandGateDecision.Allowed, res);
    }

    /// <summary>Starts a command run in the background; tests replace it to hold a run between its request and its start.</summary>
    internal Func<Func<Task>, Task> StartWorker { get; init; } = work => Task.Run(work);

    private bool StillCurrent(string pageId, string widgetId, string command) =>
        FindWidget(pageId, widgetId) is { } live && ResolveCommand(live) == command;

    private WidgetConfig? FindWidget(string pageId, string widgetId) =>
        cfg.Get().Pages.FirstOrDefault(p => p.Enabled && p.Id == pageId)?.Widgets?.FirstOrDefault(x => x.Id == widgetId && x.Type == "command");

    private static string ResolveCommand(WidgetConfig w) =>
        (!OperatingSystem.IsWindows() && w.Str("commandUnix") is { } unix && !string.IsNullOrWhiteSpace(unix) ? unix : null) ?? w.Str("command") ?? "";

    private async Task<CommandResult> RunAsync(string targetId, string command, IUserCommandGate activeGate, string? lease, string? device = null, bool alreadyConsumed = false)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var shell = OperatingSystem.IsWindows() ? "powershell.exe" : OperatingSystem.IsMacOS() ? "/bin/zsh" : File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var psi = activeGate.CreateStartInfo(shell,
                useShellExecute: false,
                createNoWindow: true,
                redirectStandardOutput: true,
                redirectStandardError: true,
                workingDirectory: Directory.Exists(home) ? home : AppPaths.NeutralCwd);
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            string[] args = OperatingSystem.IsWindows()
                ? ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
                   "[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + command]
                : ["-lc", command]; // login shell: the user's PATH (docker, brew…) is available
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = activeGate.ExecuteApproved("command-widget", targetId, psi, lease, device, cfg: cfg.Get(), alreadyConsumedByCaller: alreadyConsumed)!;
            var stdout = new Capture();
            var stderr = new Capture();
            var pumps = Task.WhenAll(stdout.Pump(p.StandardOutput.BaseStream), stderr.Pump(p.StandardError.BaseStream));
            using var cts = new CancellationTokenSource(Timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return new CommandResult($"timed out after {Timeout.TotalSeconds:0} s", Now(), false, false, sw.Elapsed.TotalMilliseconds);
            }
            // The shell is done. A process it left running in the background (start /b, cmd &) inherits the output pipe
            // and may keep it open for ever: wait a moment for the rest of the output, not for that process.
            await Task.WhenAny(pumps, Task.Delay(TimeSpan.FromSeconds(1)));
            var output = stdout.Text().TrimEnd();
            var err = stderr.Text().Trim();
            var ok = p.ExitCode == 0;
            if (output == "" && err != "") output = err;
            output = TruncateOutput(output, MaxOutput);
            return new CommandResult(output, Now(), ok, false, sw.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            log.LogWarning("command widget failed: {Msg}", ex.Message);
            return new CommandResult(ex.Message, Now(), false, false, sw.Elapsed.TotalMilliseconds);
        }
    }

    internal static string TruncateOutput(string output, int maxChars = MaxOutput)
    {
        if (output.Length <= maxChars) return output;
        var cut = maxChars > 0 && char.IsHighSurrogate(output[maxChars - 1]) ? maxChars - 1 : maxChars;
        return output[..cut] + "…";
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Collects a stream's bytes (up to a cap, the rest is drained and dropped) and can be read at any time.</summary>
    private sealed class Capture
    {
        private const int Cap = 64 * 1024;
        private readonly MemoryStream _buf = new();

        public async Task Pump(Stream s)
        {
            var chunk = new byte[8192];
            try
            {
                int n;
                while ((n = await s.ReadAsync(chunk)) > 0)
                    lock (_buf) if (_buf.Length < Cap) _buf.Write(chunk, 0, (int)Math.Min(n, Cap - _buf.Length));
            }
            catch (Exception) { /* the process object was disposed while a background process still held the pipe */ }
        }

        public string Text()
        {
            lock (_buf)
            {
                var bytes = _buf.GetBuffer();
                var len = (int)_buf.Length;
                if (len == Cap) len = TrimIncompleteUtf8Tail(bytes.AsSpan(0, len));
                return Encoding.UTF8.GetString(bytes, 0, len);
            }
        }

        private static int TrimIncompleteUtf8Tail(ReadOnlySpan<byte> span)
        {
            var cont = 0;
            while (cont < 3 && cont < span.Length && (span[span.Length - 1 - cont] & 0xC0) == 0x80) cont++;
            if (cont >= span.Length) return span.Length;
            var leadIdx = span.Length - 1 - cont;
            var lead = span[leadIdx];
            if (lead < 0x80) return span.Length;
            var needed = (lead & 0xE0) == 0xC0 ? 2 : (lead & 0xF0) == 0xE0 ? 3 : (lead & 0xF8) == 0xF0 ? 4 : 1;
            return cont + 1 < needed ? leadIdx : span.Length;
        }
    }
}
