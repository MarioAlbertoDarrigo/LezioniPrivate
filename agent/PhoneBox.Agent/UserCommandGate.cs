using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PhoneBoxSemanticArchCheck")]

namespace PhoneBox.Agent;

public sealed record UserCommandGateDecision(
    bool Approved,
    int HttpStatusCode = StatusCodes.Status428PreconditionRequired,
    string ErrorCode = SecurityRejectionLog.MissingConfirmation,
    string Message = Shortcuts.ConfirmationRequiredMessage)
{
    public static readonly UserCommandGateDecision Allowed = new(true, StatusCodes.Status200OK, "", "");
    public static readonly UserCommandGateDecision MissingConfirmation = new(false, StatusCodes.Status428PreconditionRequired, SecurityRejectionLog.MissingConfirmation, Shortcuts.ConfirmationRequiredMessage);
    public static readonly UserCommandGateDecision InvalidOrExpiredConfirmation = new(false, StatusCodes.Status428PreconditionRequired, SecurityRejectionLog.InvalidOrExpiredConfirmation, Shortcuts.ConfirmationRequiredMessage);
}

public sealed class UserCommandConfirmationRequiredException(
    string reason = SecurityRejectionLog.MissingConfirmation,
    string message = Shortcuts.ConfirmationRequiredMessage)
    : InvalidOperationException(message)
{
    public string ErrorCode => reason;
    public int HttpStatusCode => StatusCodes.Status428PreconditionRequired;
}

/// <summary>
/// Single mandatory classifier and gate (<c>B8-1</c>, <c>B9-1</c>, <c>B10-1</c>, <c>m8-4</c>, <c>m9-1</c>, <c>m9-2</c>,
/// <c>m9-4</c>, <c>m10-2</c>, <c>m10-3</c>) through which every user-defined command and desktop process launch
/// (<c>POST /api/run/{id}</c>, <see cref="Shortcuts"/>, <see cref="CommandRunner"/>, <see cref="ControlTasks"/>,
/// <see cref="ControlDeck"/>, <see cref="AppCatalog"/>, <see cref="SteamLibrary"/>, <see cref="OtherGames"/>,
/// <see cref="FeedMonitor"/>, <see cref="Tray"/>, <see cref="MacMenuBar"/>, and <see cref="Program"/>) must pass.
/// Unifies confirmation checks with <see cref="ActionConfirmations"/> (single-use server-issued challenge bound to
/// target action and authenticated session device with 30 s TTL) and <see cref="SecurityRejectionLog"/>.
/// </summary>
public interface IUserCommandGate
{
    bool ClassifyRequiresConfirmation(
        string source,
        ProcessStartInfo startInfo,
        Shortcut? shortcut = null,
        AgentConfig? cfg = null);

    ProcessStartInfo CreateStartInfo(
        string? fileName = null,
        string? arguments = null,
        bool? useShellExecute = null,
        bool? createNoWindow = null,
        bool? redirectStandardOutput = null,
        bool? redirectStandardError = null,
        bool? redirectStandardInput = null,
        string? workingDirectory = null,
        IEnumerable<string>? argumentList = null);

    Process? ExecuteApproved(
        string source,
        string targetId,
        ProcessStartInfo startInfo,
        string? leaseToken = null,
        string? device = null,
        Shortcut? shortcut = null,
        AgentConfig? cfg = null);
}

/// <summary>
/// Production implementation of <see cref="IUserCommandGate"/> (<c>B9-1</c> / <c>m9-2</c> / <c>m10-2</c> / <c>m10-3</c>).
/// Uses <see cref="ActionConfirmations"/> from PR #3 as the sole challenge/lease mechanism and is the sole caller
/// of <see cref="UserCommandProcess"/> allowed by the architectural scan (<c>m8-4</c>).
/// </summary>
public sealed class UserCommandGate : IUserCommandGate
{
    private sealed record VerifiedTokenEntry(string LeaseTarget, string Device, long ExpiresAtMs);

    private static readonly AsyncLocal<IUserCommandGate?> AmbientTestGate = new();
    private readonly ConcurrentDictionary<string, VerifiedTokenEntry> _verifiedTokens = new(StringComparer.Ordinal);

    private static readonly HashSet<string> ShellAndScriptTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "sh", "bash", "zsh", "fish", "dash", "ksh", "csh", "tcsh",
        "pwsh", "powershell", "powershell.exe", "cmd", "cmd.exe", "osascript",
        "curl", "wget", "ssh", "scp", "sftp", "nc", "ncat", "socat", "telnet", "ftp",
        "python", "python3", "node", "perl", "ruby",
    };

    private static readonly string[] ScriptExtensions =
    [
        ".command", ".sh", ".bash", ".zsh", ".ksh", ".fish", ".tool", ".desktop",
        ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".msc", ".cpl", ".exe", ".com", ".scr", ".msi", ".msp", ".pif", ".hta", ".jar",
        ".py", ".pyw", ".rb", ".pl", ".php", ".lua", ".applescript", ".scpt", ".workflow",
        ".appimage", ".run", ".bin",
    ];

    public static UserCommandGate Shared { get; } = new(requireConfirmation: true);

    public static IUserCommandGate Current => AmbientTestGate.Value ?? Shared;

    private readonly bool _requireConfirmation;

    private UserCommandGate(bool requireConfirmation)
    {
        _requireConfirmation = requireConfirmation;
    }

    internal static IUserCommandGate CreateTestApprovedGate() => new UserCommandGate(requireConfirmation: false);

    internal static IDisposable WithTestApprovedGate()
    {
        var prev = AmbientTestGate.Value;
        AmbientTestGate.Value = new UserCommandGate(requireConfirmation: false);
        return new Scope(() => AmbientTestGate.Value = prev);
    }

    private sealed class Scope(Action onDispose) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                onDispose();
        }
    }

    /// <summary>
    /// Atomically consumes a single-use challenge from <see cref="ActionConfirmations"/> for <paramref name="leaseTarget"/>
    /// and <paramref name="device"/>, and registers a short-lived unforgeable one-time execution slot inside this gate
    /// for the immediate <see cref="ExecuteApproved"/> call (<c>m10-2</c>).
    /// </summary>
    public bool TryConsumeChallenge(
        string leaseTarget,
        string? leaseToken,
        string? device,
        out string failureReason,
        ActionConfirmations? confirmations = null)
    {
        if (!_requireConfirmation)
        {
            failureReason = "";
            return true;
        }

        var conf = confirmations ?? ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
        if (!conf.TryConsume(leaseToken, leaseTarget, device, out failureReason))
            return false;

        var trimmed = leaseToken!.Trim();
        var normTarget = (leaseTarget ?? "").Trim();
        var normDevice = ActionConfirmations.NormalizeDevice(device);
        var now = Environment.TickCount64;
        SweepVerifiedTokens(now);
        _verifiedTokens[trimmed] = new VerifiedTokenEntry(normTarget, normDevice, now + 10_000);
        return true;
    }

    private void SweepVerifiedTokens(long now)
    {
        foreach (var (k, v) in _verifiedTokens)
        {
            if (now > v.ExpiresAtMs)
                _verifiedTokens.TryRemove(k, out _);
        }
    }

    /// <summary>
    /// Classifier (<c>B9-1</c> + <c>m9-2</c> + <c>m10-3</c>):
    /// - Opening an application without arguments (or <c>open -a &lt;App&gt;</c> / <c>open -b &lt;bundleId&gt;</c> without file args /
    ///   <c>open ~</c> / <c>xdg-open ~</c> / folders / non-executable documents / single <c>.desktop</c> or <c>.app</c>
    ///   launcher from <c>AppCatalog</c> / safe protocol URI without extra args) does NOT require confirmation (<c>false</c> -> <c>200 OK</c>).
    /// - Terminal commands, scripts, executables, files with Unix execute bit (<c>chmod +x</c>), <c>open</c>/<c>xdg-open</c> on
    ///   script/executable paths, command widgets, tasks, workflows, or external executables with arguments require a single-use
    ///   server-issued confirmation challenge (<c>true</c> -> <c>428 Precondition Required</c> without valid lease).
    /// </summary>
    public bool ClassifyRequiresConfirmation(
        string source,
        ProcessStartInfo startInfo,
        Shortcut? shortcut = null,
        AgentConfig? cfg = null)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        if (source is "command-widget" or "terminal" or "workflow")
            return true;

        if (shortcut is not null)
            return Shortcuts.RequiresConfirmation(cfg, shortcut);

        if (source == "deck-task")
            return true;

        var file = (startInfo.FileName ?? "").Trim();
        if (string.IsNullOrEmpty(file))
            return true;

        var rawArgs = (startInfo.Arguments ?? "").Trim();
        var argList = startInfo.ArgumentList;

        // Any shell metacharacter in target or arguments requires confirmation
        if (ContainsShellMetacharacters(file) || ContainsShellMetacharacters(rawArgs))
            return true;
        foreach (var a in argList)
        {
            if (ContainsShellMetacharacters(a))
                return true;
        }

        // Safe URI / protocol address without arguments (e.g. https://..., steam://rungameid/..., ms-settings:, spotify:)
        if (ShortcutValues.IsAddress(file) && string.IsNullOrEmpty(rawArgs) && argList.Count == 0)
            return false;

        var exeName = Path.GetFileName(file.TrimEnd('/', '\\'));
        if (ShellAndScriptTools.Contains(exeName))
            return true;

        // macOS `open` launcher
        if (exeName.Equals("open", StringComparison.OrdinalIgnoreCase))
        {
            if (source == "app-catalog"
                && argList.Count == 1
                && argList[0].EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrEmpty(rawArgs))
            {
                return false;
            }
            return !IsSafeMacOpenInvocation(rawArgs, argList);
        }

        // Linux `xdg-open`, `gio launch <.desktop>`, `kioclient exec <.desktop>`, `flatpak run <id>`, `lutris <url>`
        if (exeName.Equals("xdg-open", StringComparison.OrdinalIgnoreCase))
            return !IsSafeSingleTargetOpen(rawArgs, argList);

        if (source == "app-catalog"
            && exeName.Equals("gio", StringComparison.OrdinalIgnoreCase)
            && argList.Count == 2
            && argList[0] == "launch"
            && argList[1].EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(rawArgs))
        {
            return false;
        }

        if (source == "app-catalog"
            && (exeName.Equals("kioclient", StringComparison.OrdinalIgnoreCase) || exeName.Equals("kioclient5", StringComparison.OrdinalIgnoreCase))
            && argList.Count == 2
            && argList[0] == "exec"
            && argList[1].EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(rawArgs))
        {
            return false;
        }

        if (exeName.Equals("flatpak", StringComparison.OrdinalIgnoreCase)
            && argList.Count == 3
            && argList[0] == "run"
            && (argList[1] == "com.heroicgameslauncher.hgl" || argList[1] == "net.lutris.Lutris")
            && IsSafeGameLauncherUrl(argList[2])
            && string.IsNullOrEmpty(rawArgs))
        {
            return false;
        }

        if (exeName.Equals("lutris", StringComparison.OrdinalIgnoreCase)
            && argList.Count == 1
            && IsSafeGameLauncherUrl(argList[0])
            && string.IsNullOrEmpty(rawArgs))
        {
            return false;
        }

        // Windows rundll32 url.dll,FileProtocolHandler <url> (FeedMonitor.BrowserStart)
        if (exeName.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase)
            && argList.Count == 2
            && argList[0] == "url.dll,FileProtocolHandler"
            && ShortcutValues.IsAddress(argList[1])
            && string.IsNullOrEmpty(rawArgs))
        {
            return false;
        }

        // Local Tray log viewer (notepad.exe / explorer.exe with single quoted path)
        if (source == "tray"
            && (exeName.Equals("notepad.exe", StringComparison.OrdinalIgnoreCase) || exeName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            && argList.Count == 0
            && rawArgs.StartsWith('"') && rawArgs.EndsWith('"') && !rawArgs[1..^1].Contains('"'))
        {
            return false;
        }

        if (source == "other-games" && string.IsNullOrEmpty(rawArgs) && argList.Count == 0)
            return false;

        if (Shortcuts.SafeLaunchersWithoutArgs.Contains(exeName) && string.IsNullOrEmpty(rawArgs) && argList.Count == 0)
            return false;

        // Non-executable document or folder opened directly without arguments
        if (string.IsNullOrEmpty(rawArgs) && argList.Count == 0)
        {
            if (file.EndsWith('/') || file.EndsWith('\\') || file.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!IsDangerousFileOrScriptTarget(file))
                return false;
        }

        // Any script/executable or executable with arguments requires a valid single-use confirmation challenge
        return true;
    }

    private static bool ContainsShellMetacharacters(string? s) =>
        !string.IsNullOrEmpty(s) && s.IndexOfAny([';', '|', '&', '$', '`', '>', '<', '\n', '\r']) >= 0;

    internal static bool HasScriptExtension(string name)
    {
        var clean = name.Trim().Trim('"', '\'');
        foreach (var ext in ScriptExtensions)
        {
            if (clean.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool IsScriptDirectoryPath(string path)
    {
        var clean = path.Trim().Trim('"', '\'');
        return clean.StartsWith("/usr/local/bin/", StringComparison.OrdinalIgnoreCase)
               || clean.StartsWith("/tmp/", StringComparison.OrdinalIgnoreCase)
               || clean.StartsWith("/var/tmp/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns <c>true</c> (<c>m10-3</c>) when <paramref name="rawTarget"/> names a script/executable file extension
    /// (<c>.command</c>, <c>.sh</c>, <c>.desktop</c>, <c>.bat</c>, <c>.ps1</c>, <c>.exe</c>, <c>.jar</c>, <c>.py</c>, etc.)
    /// or an existing regular file on disk with a Unix execute permission bit (<c>chmod +x</c>).
    /// Directories, <c>.app</c> bundles, and non-executable documents (<c>.txt</c>, <c>.pdf</c>, etc. without execute bit)
    /// return <c>false</c>.
    /// </summary>
    internal static bool IsDangerousFileOrScriptTarget(string? rawTarget)
    {
        if (string.IsNullOrWhiteSpace(rawTarget)) return false;
        var clean = rawTarget.Trim().Trim('"', '\'');
        if (clean.Length == 0 || clean == "~") return false;
        if (ShortcutValues.IsAddress(clean) || IsSafeGameLauncherUrl(clean)) return false;
        if (clean.EndsWith('/') || clean.EndsWith('\\') || clean.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            return false;

        var expanded = Shortcuts.Home(clean);
        if (Directory.Exists(expanded))
            return false;

        var fileName = Path.GetFileName(expanded);
        if (HasScriptExtension(fileName) || ShellAndScriptTools.Contains(fileName))
            return true;

        if (!OperatingSystem.IsWindows() && File.Exists(expanded))
        {
            try
            {
                var mode = File.GetUnixFileMode(expanded);
                if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                    return true;
            }
            catch { }
        }

        // If the target has no extension and is not an existing non-executable file or directory, treat unknown bare names/paths in script dirs as dangerous
        if (IsScriptDirectoryPath(expanded) && !File.Exists(expanded))
            return true;

        return false;
    }

    internal static bool IsSafeMacOpenInvocation(string rawArgs, IReadOnlyList<string> argList)
    {
        if (argList.Count > 0)
        {
            if (!string.IsNullOrEmpty(rawArgs)) return false;
            if (argList.Any(a => a.Equals("--args", StringComparison.OrdinalIgnoreCase))) return false;
            if (argList.Count == 1)
            {
                var target = argList[0].Trim();
                if (target.StartsWith('-')) return false;
                if (target == "~" || target.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || ShortcutValues.IsAddress(target) || IsSafeGameLauncherUrl(target))
                    return true;
                return !IsDangerousFileOrScriptTarget(target);
            }
            if (argList.Count == 2 && (argList[0] == "-a" || argList[0] == "-b") && !string.IsNullOrWhiteSpace(argList[1]) && !argList[1].StartsWith('-'))
                return true;
            return false;
        }

        if (string.IsNullOrEmpty(rawArgs) || rawArgs == "~")
            return true;

        if ((rawArgs.StartsWith("-a ", StringComparison.Ordinal) || rawArgs.StartsWith("-b ", StringComparison.Ordinal))
            && !rawArgs.Contains("--args", StringComparison.OrdinalIgnoreCase))
        {
            var rest = rawArgs[3..].Trim();
            if (rest.Length == 0) return false;
            // Only a single application name (quoted or unquoted, with NO trailing file/script argument) is allowed without confirmation
            if (rest.StartsWith('"') && rest.EndsWith('"') && rest.Length >= 2 && !rest[1..^1].Contains('"'))
                return true;
            if (!rest.Any(char.IsWhiteSpace) && !rest.StartsWith('-'))
                return true;
            return false;
        }

        if (rawArgs.StartsWith('-'))
            return false;

        // Single target path/URL passed to `open <target>`: reject if there are multiple unquoted tokens or if the target is a script/executable
        var trimmedTarget = rawArgs.Trim();
        if (trimmedTarget.StartsWith('"') && trimmedTarget.EndsWith('"') && trimmedTarget.Length >= 2)
        {
            var inner = trimmedTarget[1..^1];
            if (inner.Contains('"')) return false;
            return !IsDangerousFileOrScriptTarget(inner);
        }
        if (trimmedTarget.Any(char.IsWhiteSpace))
            return false;

        return !IsDangerousFileOrScriptTarget(trimmedTarget);
    }

    internal static bool IsSafeSingleTargetOpen(string rawArgs, IReadOnlyList<string> argList)
    {
        if (argList.Count == 1 && string.IsNullOrEmpty(rawArgs))
        {
            var t = argList[0].Trim();
            if (t.StartsWith('-')) return false;
            if (t == "~" || ShortcutValues.IsAddress(t) || IsSafeGameLauncherUrl(t))
                return true;
            return !IsDangerousFileOrScriptTarget(t);
        }
        if (argList.Count == 0)
        {
            if (string.IsNullOrEmpty(rawArgs) || rawArgs == "~")
                return true;
            if (rawArgs.StartsWith('-'))
                return false;
            var trimmed = rawArgs.Trim();
            if (trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length >= 2)
            {
                var inner = trimmed[1..^1];
                if (inner.Contains('"')) return false;
                return !IsDangerousFileOrScriptTarget(inner);
            }
            if (trimmed.Any(char.IsWhiteSpace))
                return false;
            return !IsDangerousFileOrScriptTarget(trimmed);
        }
        return false;
    }

    private static bool IsSafeGameLauncherUrl(string url) =>
        url.StartsWith("steam://rungameid/", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("heroic://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("lutris:", StringComparison.OrdinalIgnoreCase);

    public ProcessStartInfo CreateStartInfo(
        string? fileName = null,
        string? arguments = null,
        bool? useShellExecute = null,
        bool? createNoWindow = null,
        bool? redirectStandardOutput = null,
        bool? redirectStandardError = null,
        bool? redirectStandardInput = null,
        string? workingDirectory = null,
        IEnumerable<string>? argumentList = null) =>
        UserCommandProcess.CreateStartInfo(
            fileName,
            arguments,
            useShellExecute,
            createNoWindow,
            redirectStandardOutput,
            redirectStandardError,
            redirectStandardInput,
            workingDirectory,
            argumentList);

    public Process? ExecuteApproved(
        string source,
        string targetId,
        ProcessStartInfo startInfo,
        string? leaseToken = null,
        string? device = null,
        Shortcut? shortcut = null,
        AgentConfig? cfg = null)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        if (_requireConfirmation && ClassifyRequiresConfirmation(source, startInfo, shortcut, cfg))
        {
            var leaseTarget = FormatLeaseTarget(source, targetId);
            var normDevice = ActionConfirmations.NormalizeDevice(device);
            var now = Environment.TickCount64;
            SweepVerifiedTokens(now);

            var consumed = false;
            if (!string.IsNullOrWhiteSpace(leaseToken)
                && _verifiedTokens.TryRemove(leaseToken.Trim(), out var verified)
                && verified.ExpiresAtMs >= now
                && string.Equals(verified.LeaseTarget, leaseTarget, StringComparison.Ordinal)
                && string.Equals(verified.Device, normDevice, StringComparison.Ordinal))
            {
                consumed = true;
            }

            if (!consumed)
            {
                var confirmations = ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
                if (!confirmations.TryConsume(leaseToken, leaseTarget, device, out var failureReason))
                {
                    var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfg?.SecurityLogPath));
                    secLog.Record(targetId, failureReason, device: device, cfg: cfg, eventType: SecurityRejectionLog.CustomCommandRejected);
                    throw new UserCommandConfirmationRequiredException(failureReason);
                }
            }
        }

        return UserCommandProcess.Start(startInfo);
    }

    public static string FormatLeaseTarget(string source, string targetId) =>
        source switch
        {
            "shortcut" or "terminal" => targetId.StartsWith("shortcut:", StringComparison.Ordinal) ? targetId : $"shortcut:{targetId}",
            "deck-task" => targetId.StartsWith("task:", StringComparison.Ordinal) ? targetId : $"task:{targetId}",
            "command-widget" => targetId.StartsWith("widget:", StringComparison.Ordinal) ? targetId : $"widget:{targetId}",
            "workflow" => targetId.StartsWith("workflow:", StringComparison.Ordinal) ? targetId : $"workflow:{targetId}",
            "power" => targetId.StartsWith("power:", StringComparison.Ordinal) ? targetId : $"power:{targetId}",
            _ => $"{source}:{targetId}",
        };
}
