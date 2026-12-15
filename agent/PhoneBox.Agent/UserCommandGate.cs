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
/// Single mandatory classifier and gate (<c>B8-1</c>, <c>B9-1</c>, <c>m8-4</c>, <c>m9-1</c>, <c>m9-2</c>, <c>m9-4</c>)
/// through which every user-defined command and desktop process launch (<c>POST /api/run/{id}</c>, <see cref="Shortcuts"/>,
/// <see cref="CommandRunner"/>, <see cref="ControlTasks"/>, <see cref="ControlDeck"/>, <see cref="AppCatalog"/>,
/// <see cref="SteamLibrary"/>, <see cref="OtherGames"/>, <see cref="FeedMonitor"/>, <see cref="Tray"/>,
/// <see cref="MacMenuBar"/>, and <see cref="Program"/>) must pass.
/// Unifies confirmation checks with <see cref="ActionConfirmations"/> (single-use server-issued challenge bound to
/// target action and device with 30 s TTL) and <see cref="SecurityRejectionLog"/>.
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
        AgentConfig? cfg = null,
        bool alreadyConsumedByCaller = false);
}

/// <summary>
/// Production implementation of <see cref="IUserCommandGate"/> (<c>B9-1</c> / <c>m9-2</c> / <c>m9-4</c>).
/// Uses <see cref="ActionConfirmations"/> from PR #3 as the sole challenge/lease mechanism and is the sole caller
/// of <see cref="UserCommandProcess"/> allowed by the architectural scan (<c>m8-4</c>).
/// </summary>
public sealed class UserCommandGate : IUserCommandGate
{
    private static readonly AsyncLocal<IUserCommandGate?> AmbientTestGate = new();

    private static readonly HashSet<string> ShellAndScriptTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "sh", "bash", "zsh", "fish", "dash", "ksh", "csh", "tcsh",
        "pwsh", "powershell", "powershell.exe", "cmd", "cmd.exe", "osascript",
        "curl", "wget", "ssh", "scp", "sftp", "nc", "ncat", "socat", "telnet", "ftp",
        "python", "python3", "node", "perl", "ruby",
    };

    private static readonly string[] ScriptExtensions =
    [
        ".sh", ".bash", ".zsh", ".command", ".py", ".pl", ".rb", ".bat", ".cmd", ".ps1", ".vbs",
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
    /// Classifier (<c>B9-1</c> + <c>m9-2</c>):
    /// - Opening an application without arguments (or <c>open -a &lt;App&gt;</c> / <c>open -b &lt;bundleId&gt;</c> / <c>open ~</c> /
    ///   <c>xdg-open ~</c> / single <c>.desktop</c> or <c>.app</c> launcher / safe protocol URI without extra args)
    ///   does NOT require confirmation (<c>false</c> -> <c>200 OK</c>).
    /// - Terminal commands, scripts, command widgets, tasks, or external executables with arguments require a single-use
    ///   server-issued confirmation challenge (<c>true</c> -> <c>428 Precondition Required</c> without valid lease).
    /// </summary>
    public bool ClassifyRequiresConfirmation(
        string source,
        ProcessStartInfo startInfo,
        Shortcut? shortcut = null,
        AgentConfig? cfg = null)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        if (source is "command-widget" or "terminal" or "workflow" or "audio-route")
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
        if (ShellAndScriptTools.Contains(exeName) || HasScriptExtension(exeName) || IsScriptDirectoryPath(file))
            return true;

        // macOS `open` launcher
        if (exeName.Equals("open", StringComparison.OrdinalIgnoreCase))
            return !IsSafeMacOpenInvocation(rawArgs, argList);

        // Linux `xdg-open`, `gio launch <.desktop>`, `kioclient exec <.desktop>`, `flatpak run <id>`, `lutris <url>`
        if (exeName.Equals("xdg-open", StringComparison.OrdinalIgnoreCase))
            return !IsSafeSingleTargetOpen(rawArgs, argList);

        if (exeName.Equals("gio", StringComparison.OrdinalIgnoreCase)
            && argList.Count == 2
            && argList[0] == "launch"
            && argList[1].EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(rawArgs))
        {
            return false;
        }

        if ((exeName.Equals("kioclient", StringComparison.OrdinalIgnoreCase) || exeName.Equals("kioclient5", StringComparison.OrdinalIgnoreCase))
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

        // Opening an application executable without any arguments -> allowed without confirmation (200 OK)
        if (string.IsNullOrEmpty(rawArgs) && argList.Count == 0)
            return false;

        // Any executable with arguments requires a valid single-use confirmation challenge
        return true;
    }

    private static bool ContainsShellMetacharacters(string? s) =>
        !string.IsNullOrEmpty(s) && s.IndexOfAny([';', '|', '&', '$', '`', '>', '<', '\n', '\r']) >= 0;

    internal static bool HasScriptExtension(string name)
    {
        foreach (var ext in ScriptExtensions)
        {
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool IsScriptDirectoryPath(string path) =>
        path.StartsWith("/usr/local/bin/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/tmp/", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/var/tmp/", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSafeMacOpenInvocation(string rawArgs, IReadOnlyList<string> argList)
    {
        if (argList.Count > 0)
        {
            if (!string.IsNullOrEmpty(rawArgs)) return false;
            if (argList.Any(a => a.Equals("--args", StringComparison.OrdinalIgnoreCase))) return false;
            if (argList.Count == 1)
            {
                var target = argList[0];
                return target == "~"
                       || target.StartsWith("~/", StringComparison.Ordinal)
                       || target.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                       || ShortcutValues.IsAddress(target)
                       || IsSafeGameLauncherUrl(target)
                       || Path.IsPathRooted(target);
            }
            if (argList.Count == 2 && (argList[0] == "-a" || argList[0] == "-b") && !string.IsNullOrWhiteSpace(argList[1]) && !argList[1].StartsWith('-'))
                return true;
            return false;
        }

        if (string.IsNullOrEmpty(rawArgs) || rawArgs == "~" || rawArgs.StartsWith("~/", StringComparison.Ordinal))
            return true;

        if ((rawArgs.StartsWith("-a ", StringComparison.Ordinal) || rawArgs.StartsWith("-b ", StringComparison.Ordinal))
            && !rawArgs.Contains("--args", StringComparison.OrdinalIgnoreCase))
        {
            var rest = rawArgs[3..].Trim();
            if (rest.Length == 0) return false;
            if (rest.StartsWith('"') && rest.EndsWith('"') && rest.Length >= 2 && !rest[1..^1].Contains('"'))
                return true;
            if (!rest.Any(char.IsWhiteSpace) && !rest.StartsWith('-'))
                return true;
        }

        return false;
    }

    private static bool IsSafeSingleTargetOpen(string rawArgs, IReadOnlyList<string> argList)
    {
        if (argList.Count == 1 && string.IsNullOrEmpty(rawArgs))
        {
            var t = argList[0];
            return t == "~" || t.StartsWith("~/", StringComparison.Ordinal) || ShortcutValues.IsAddress(t) || IsSafeGameLauncherUrl(t);
        }
        if (argList.Count == 0)
        {
            return string.IsNullOrEmpty(rawArgs) || rawArgs == "~" || rawArgs.StartsWith("~/", StringComparison.Ordinal);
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
        AgentConfig? cfg = null,
        bool alreadyConsumedByCaller = false)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        if (_requireConfirmation && ClassifyRequiresConfirmation(source, startInfo, shortcut, cfg))
        {
            if (!alreadyConsumedByCaller)
            {
                var confirmations = ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
                var leaseTarget = FormatLeaseTarget(source, targetId);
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
            _ => $"{source}:{targetId}",
        };
}
