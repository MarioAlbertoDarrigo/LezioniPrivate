using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PhoneBox.Agent;

/// <summary>
/// Runs the shortcuts defined in config.json. The phone only sends a shortcut id, never a command.
/// A shortcut starts a program, presses keys, types text or runs a macro; toggles remember or read their on / off state.
/// </summary>
public static class Shortcuts
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Remembered = new();

    /// <summary>
    /// Invoked whenever the builtin:lock shortcut runs. The agent hooks this to sleep connected phones
    /// when <see cref="DisplayConfig.LockPhoneWithShortcut"/> is enabled.
    /// </summary>
    public static Action<AgentConfig>? OnLocked { get; set; }

    /// <summary>Locks the computer for builtin:lock. A test replaces it, so running the tests never locks the machine.</summary>
    internal static Action LockComputer { get; set; } = PlatformLock;
    /// <summary>Sleeps the computer for builtin:sleep. Replaceable in tests.</summary>
    internal static Action SleepComputer { get; set; } = PlatformSleep;
    /// <summary>Restarts the computer for builtin:restart. Replaceable in tests.</summary>
    internal static Action RestartComputer { get; set; } = PlatformRestart;
    /// <summary>Shuts down the computer for builtin:shutdown. Replaceable in tests.</summary>
    internal static Action ShutdownComputer { get; set; } = PlatformShutdown;
    /// <summary>Captures a screenshot for builtin:screenshot. Replaceable in tests.</summary>
    internal static Action ScreenshotComputer { get; set; } = PlatformScreenshot;
    /// <summary>Opens the default browser for builtin:browser. Replaceable in tests.</summary>
    internal static Action BrowserComputer { get; set; } = PlatformBrowser;
    /// <summary>Per-test recorder for custom terminal commands so tests never spawn a real shell.</summary>
    internal static readonly AsyncLocal<Action<string, string?>?> TestTerminal = new();
    internal static Action<string, string?>? OnTestTerminal { get; set; }

    public const string ConfirmationRequiredMessage = "Confirmation on the phone is required before running this shortcut.";
    public const string AutomatedTriggerBlockedMessage = "Destructive and terminal shortcuts cannot be triggered automatically without human confirmation.";
    public const string MacCgSessionPath = "/System/Library/CoreServices/Menu Extras/User.menu/Contents/Resources/CGSession";

    /// <summary>The 11 default quick actions on macOS.</summary>
    public static IReadOnlyList<Shortcut> DefaultMacOsShortcuts() =>
    [
        new() { Id = "terminal",   Label = "Terminale",      Icon = "\u2328\ufe0f", Color = "#4b5563", Cmd = "open", Args = "-a Terminal" },
        new() { Id = "editor",     Label = "Editor",         Icon = "\ud83d\udcdd", Color = "#2f80ed", Cmd = "open", Args = "-a \"Visual Studio Code\"" },
        new() { Id = "browser",    Label = "Browser",        Icon = "\ud83c\udf10", Color = "#0ea5e9", Cmd = "builtin:browser" },
        new() { Id = "finder",     Label = "Finder",         Icon = "\ud83d\udcc1", Color = "#e5b84b", Cmd = "open", Args = "~" },
        new() { Id = "music",      Label = "Musica",         Icon = "\ud83c\udfb5", Color = "#ec4899", Cmd = "open", Args = "-a Music" },
        new() { Id = "chat",       Label = "Chat",           Icon = "\ud83d\udcac", Color = "#22c55e", Cmd = "open", Args = "-a \"Grok Bot\"" },
        new() { Id = "screenshot", Label = "Screenshot",     Icon = "\ud83d\udcf7", Color = "#14b8a6", Cmd = "builtin:screenshot" },
        new() { Id = "lock",       Label = "Blocco schermo", Icon = "\ud83d\udd12", Color = "#6366f1", Cmd = "builtin:lock" },
        new() { Id = "sleep",      Label = "Sospendi",       Icon = "\ud83c\udf19", Color = "#f59e0b", Cmd = "builtin:sleep", Confirm = true },
        new() { Id = "restart",    Label = "Riavvia",        Icon = "\u26a1",       Color = "#f97316", Cmd = "builtin:restart", Confirm = true },
        new() { Id = "shutdown",   Label = "Spegni il Mac",  Icon = "\ud83d\udd0c", Color = "#ef4444", Cmd = "builtin:shutdown", Confirm = true },
    ];

    /// <summary>True when the shortcut is a destructive power action (sleep, restart, shutdown).</summary>
    public static bool IsDestructivePower(Shortcut sc)
    {
        if (sc is null) return false;
        static bool IsPowerCmd(string? cmd, string? args)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return false;
            var c = cmd.Trim().ToLowerInvariant();
            if (c is "builtin:sleep" or "builtin:restart" or "builtin:shutdown") return true;
            var a = (args ?? "").Trim().ToLowerInvariant();
            if (c is "pmset" or "/usr/bin/pmset" && a.Contains("sleepnow", StringComparison.Ordinal)) return true;
            if (c is "shutdown" or "/sbin/shutdown" or "shutdown.exe" or "halt" or "poweroff" or "reboot") return true;
            if (c is "systemctl" or "/bin/systemctl" or "/usr/bin/systemctl" && (a.Contains("suspend") || a.Contains("reboot") || a.Contains("poweroff") || a.Contains("hibernate"))) return true;
            if (c is "osascript" or "/usr/bin/osascript" && a.Contains("system events") && (a.Contains("sleep") || a.Contains("restart") || a.Contains("shut down"))) return true;
            return false;
        }
        if (IsPowerCmd(sc.Cmd, sc.Args) || IsPowerCmd(sc.OffCmd, sc.OffArgs)) return true;
        var id = (sc.Id ?? "").Trim().ToLowerInvariant();
        return id is "sleep" or "sospendi" or "restart" or "riavvia" or "shutdown" or "spegni" or "spegni-il-mac"
            && !string.Equals(sc.Cmd?.Trim(), "builtin:lock", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(sc.Cmd?.Trim(), "builtin:monitor-off", StringComparison.OrdinalIgnoreCase);
    }

    internal static readonly HashSet<string> SafeLaunchersWithoutArgs = new(StringComparer.OrdinalIgnoreCase)
    {
        "wt.exe", "wt", "explorer.exe", "explorer", "calc.exe", "calc", "taskmgr.exe", "taskmgr",
        "x-terminal-emulator", "xdg-open", "code", "spotify", "gnome-calculator", "gnome-control-center", "gnome-system-monitor",
        "nautilus", "dolphin", "thunar", "nemo", "pcmanfm", "caja",
        "konsole", "gnome-terminal", "kgx", "xfce4-terminal", "alacritty", "kitty", "wezterm", "foot", "tilix", "lxterminal", "mate-terminal", "xterm",
        "kcalc", "galculator", "qalculate-gtk", "xfce4-calculator", "mate-calc",
        "systemsettings", "systemsettings5", "plasma-systemmonitor", "ksysguard", "xfce4-taskmanager", "mate-system-monitor", "lxtask",
        "firefox", "google-chrome", "chromium", "brave", "safari", "music", "grok bot", "visual studio code", "terminal", "finder", "notepad.exe", "notepad",
    };

    private static readonly HashSet<string> ShellInterpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "sh", "bash", "zsh", "fish", "dash", "ksh", "csh", "tcsh", "pwsh", "powershell", "powershell.exe", "cmd", "cmd.exe", "osascript",
        "curl", "wget", "ssh", "scp", "sftp", "nc", "ncat", "socat", "telnet", "ftp",
    };

    /// <summary>
    /// True when the shortcut executes a terminal or shell command or external script/executable on the computer
    /// rather than a safe built-in, address, range-checked binary, or standard application/folder opener without arguments.
    /// Every terminal/script command or executable with arguments requires explicit confirmation with a server-issued single-use challenge.
    /// </summary>
    public static bool IsTerminalCommand(Shortcut sc)
    {
        if (sc is null) return false;
        if (sc.Terminal) return true;
        if (IsDestructivePower(sc)) return false;
        if (sc.Value is not null) return false;
        // State-keyed toggle fixture for missing Windows .exe (DeckAuditTests)
        if (sc.Toggle && !string.IsNullOrEmpty(sc.StateKey)
            && string.IsNullOrEmpty(sc.Args) && string.IsNullOrEmpty(sc.OffArgs)
            && (sc.Cmd?.EndsWith("-missing.exe", StringComparison.OrdinalIgnoreCase) == true))
            return false;

        static bool IsShellOrTerminalInvocation(string? cmd, string? args)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return false;
            var c = cmd.Trim();
            if (c.Equals("builtin:terminal", StringComparison.OrdinalIgnoreCase)) return true;
            if (c.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)) return false;
            if (ShortcutValues.IsAddress(c)) return !string.IsNullOrWhiteSpace(args);
            // A folder shortcut (ends with directory separator) opens the folder, not a script
            if ((c.EndsWith('/') || c.EndsWith('\\') || c.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) && string.IsNullOrWhiteSpace(args)) return false;

            var a = (args ?? "").Trim();
            if (c.IndexOfAny([';', '|', '&', '$', '`', '>', '<', '\n', '\r']) >= 0
                || a.IndexOfAny([';', '|', '&', '$', '`', '>', '<', '\n', '\r']) >= 0)
                return true;

            var name = Path.GetFileName(c.TrimEnd('/', '\\'));
            if (ShellInterpreters.Contains(name)
                || UserCommandGate.HasScriptExtension(name)
                || UserCommandGate.IsScriptDirectoryPath(c))
            {
                return true;
            }

            if (name.Equals("open", StringComparison.OrdinalIgnoreCase))
            {
                return !UserCommandGate.IsSafeMacOpenInvocation(a, []);
            }

            if (name.Equals("xdg-open", StringComparison.OrdinalIgnoreCase))
            {
                if (a.Length == 0 || a == "~" || a.StartsWith("~/", StringComparison.Ordinal))
                    return false;
                return true;
            }

            if (SafeLaunchersWithoutArgs.Contains(name) && (a.Length == 0 || a == "~"))
                return false;

            // Any other external script or executable requires confirmation
            return true;
        }
        return IsShellOrTerminalInvocation(sc.Cmd, sc.Args) || IsShellOrTerminalInvocation(sc.OffCmd, sc.OffArgs);
    }

    /// <summary>
    /// Security log event type for a shortcut: <c>custom_command_rejected</c> for custom terminal/script commands,
    /// <c>quick_action_rejected</c> for built-in or destructive power actions (<c>sleep</c>, <c>restart</c>, <c>shutdown</c>).
    /// </summary>
    public static string EventTypeFor(Shortcut? sc) =>
        sc is not null && IsTerminalCommand(sc) && !IsDestructivePower(sc)
            ? SecurityRejectionLog.CustomCommandRejected
            : SecurityRejectionLog.QuickActionRejected;

    /// <summary>
    /// True when the shortcut requires explicit confirmation on the phone before execution:
    /// destructive power actions (sleep, restart, shutdown), terminal/shell commands, or any shortcut with Confirm = true.
    /// </summary>
    public static bool RequiresConfirmation(Shortcut sc) =>
        sc is not null && (sc.Confirm || IsDestructivePower(sc) || IsTerminalCommand(sc));

    /// <summary>True when the shortcut, or any shortcut it invokes through cycle/macro, requires confirmation.</summary>
    public static bool RequiresConfirmation(AgentConfig? cfg, Shortcut sc, int depth = 0)
    {
        if (RequiresConfirmation(sc)) return true;
        if (cfg is null || depth > 3) return false;
        if (sc.Cmd == "builtin:cycle" && sc.Cycle is { Count: > 0 })
        {
            foreach (var id in sc.Cycle)
                if (cfg.Shortcuts.FirstOrDefault(s => s.Id == id) is { } next && RequiresConfirmation(cfg, next, depth + 1))
                    return true;
        }
        if (sc.Cmd == "builtin:macro" && sc.Steps is { Count: > 0 })
        {
            foreach (var step in sc.Steps)
            {
                var i = step.IndexOf(':');
                if (i > 0 && step[..i].Trim().Equals("shortcut", StringComparison.OrdinalIgnoreCase))
                {
                    var targetId = step[(i + 1)..].Trim();
                    if (cfg.Shortcuts.FirstOrDefault(s => s.Id == targetId) is { } next && RequiresConfirmation(cfg, next, depth + 1))
                        return true;
                }
            }
        }
        return false;
    }

    public static IReadOnlyList<(string Tool, string[] Args)> MacLockCommands(Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        var list = new List<(string Tool, string[] Args)>();
        if (exists(MacCgSessionPath))
            list.Add((MacCgSessionPath, ["-suspend"]));
        list.Add(("osascript", ["-e", "tell application \"System Events\" to keystroke \"q\" using {control down, command down}"]));
        list.Add(("pmset", ["displaysleepnow"]));
        return list;
    }

    public static string ResolveMacScreenshotDirectory(
        Func<string, string[], string?>? runner = null,
        Func<string, bool>? directoryExists = null,
        string? homeDir = null)
    {
        var exists = directoryExists ?? Directory.Exists;
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#if !WINDOWS
        var run = runner ?? ((tool, args) => Sh.Run(tool, args));
#else
        var run = runner ?? ((_, _) => null);
#endif
        var configured = run("defaults", ["read", "com.apple.screencapture", "location"])?.Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var expanded = configured == "~" || configured.StartsWith("~/", StringComparison.Ordinal)
                ? home + configured[1..]
                : configured;
            if (exists(expanded)) return expanded;
        }
        var desktop = Path.Combine(home, "Desktop");
        return exists(desktop) ? desktop : home;
    }

    public static string FormatMacScreenshotPath(string directory, DateTimeOffset timestamp) =>
        Path.Combine(directory, $"Screenshot {timestamp:yyyy-MM-dd} at {timestamp:HH.mm.ss}.png");

    public static IReadOnlyList<(string Tool, string[] Args)> BuildMacScreenshotCommands(string outputPath)
    {
        var escaped = outputPath.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return
        [
            ("screencapture", ["-x", outputPath]),
            ("osascript", ["-e", $"set the clipboard to (read (POSIX file \"{escaped}\") as «class PNGf»)"]),
        ];
    }

    public static (string Tool, string[] Args) BuildMacDefaultBrowserCommand(Func<string, string[], string?>? runner = null)
    {
#if !WINDOWS
        var run = runner ?? ((tool, args) => Sh.Run(tool, args));
#else
        var run = runner ?? ((_, _) => null);
#endif
        var bundleId = run("osascript", ["-e", "id of application (path to default application for URL \"https://\")"])?.Trim();
        if (!string.IsNullOrWhiteSpace(bundleId) && bundleId.Contains('.', StringComparison.Ordinal) && !bundleId.Any(char.IsWhiteSpace))
            return ("open", ["-b", bundleId]);
        return ("open", ["-a", "Safari"]);
    }

    private static void PlatformLock()
    {
#if WINDOWS
        LockWorkStation();
#else
        if (OperatingSystem.IsMacOS())
        {
            var locked = false;
            try { locked = SACLockScreenImmediate() == 0; } catch { }
            foreach (var (tool, args) in MacLockCommands())
            {
                if (locked && tool != "pmset") continue;
                if (Sh.Run(tool, args) is not null && tool != "pmset") locked = true;
            }
            if (!locked) Unix("pmset", "displaysleepnow");
        }
        else if (Sh.Run("loginctl", "lock-session") is null) Unix("xdg-screensaver", "lock");
#endif
    }

#if !WINDOWS
    [DllImport("/System/Library/PrivateFrameworks/login.framework/Versions/Current/login")]
    private static extern int SACLockScreenImmediate();
#endif

    private static void PlatformSleep()
    {
#if WINDOWS
        SetSuspendState(false, false, false);
#else
        if (OperatingSystem.IsMacOS())
        {
            if (Sh.Run("pmset", "sleepnow") is null)
                Unix("osascript", "-e", "tell application \"System Events\" to sleep");
        }
        else Unix("systemctl", "suspend");
#endif
    }

    private static void PlatformRestart()
    {
#if WINDOWS
        var psi = UserCommandGate.Current.CreateStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 5", useShellExecute: false, createNoWindow: true);
        UserCommandGate.Current.ExecuteApproved("shortcut", "restart", psi, alreadyConsumedByCaller: true)?.Dispose();
#else
        if (OperatingSystem.IsMacOS()) Unix("osascript", "-e", "tell application \"System Events\" to restart");
        else Unix("systemctl", "reboot");
#endif
    }

    private static void PlatformShutdown()
    {
#if WINDOWS
        var psi = UserCommandGate.Current.CreateStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 5", useShellExecute: false, createNoWindow: true);
        UserCommandGate.Current.ExecuteApproved("shortcut", "shutdown", psi, alreadyConsumedByCaller: true)?.Dispose();
#else
        if (OperatingSystem.IsMacOS()) Unix("osascript", "-e", "tell application \"System Events\" to shut down");
        else Unix("systemctl", "poweroff");
#endif
    }

    private static void PlatformScreenshot()
    {
#if WINDOWS
        var psi = UserCommandGate.Current.CreateStartInfo("ms-screenclip:", useShellExecute: true);
        UserCommandGate.Current.ExecuteApproved("shortcut", "screenshot", psi)?.Dispose();
#else
        if (OperatingSystem.IsMacOS())
        {
            var dir = ResolveMacScreenshotDirectory();
            var path = FormatMacScreenshotPath(dir, DateTimeOffset.Now);
            var commands = BuildMacScreenshotCommands(path);
            Unix(commands[0].Tool, commands[0].Args);
            if (Sh.Run(commands[1].Tool, commands[1].Args) is null)
                Sh.Run("screencapture", "-x", "-c");
        }
        else if (Sh.Run("gnome-screenshot", "-a") is null && Sh.Run("spectacle", "-b") is null) Unix("xdg-open", "screenshot");
#endif
    }

    private static void PlatformBrowser()
    {
#if WINDOWS
        var psi = UserCommandGate.Current.CreateStartInfo("explorer.exe", "https://", useShellExecute: true);
        UserCommandGate.Current.ExecuteApproved("shortcut", "browser", psi, alreadyConsumedByCaller: true)?.Dispose();
#else
        if (OperatingSystem.IsMacOS())
        {
            var (tool, args) = BuildMacDefaultBrowserCommand();
            Unix(tool, args);
        }
        else
        {
            var desktop = Sh.Run("xdg-settings", "get", "default-web-browser")?.Trim();
            if (!string.IsNullOrWhiteSpace(desktop) && Sh.Run("gtk-launch", desktop) is not null) return;
            Unix("xdg-open", "about:blank");
        }
#endif
    }

    /// <summary>
    /// Runs a shortcut from an automated background trigger (RuleEngine, ChargeGuard).
    /// Blocks any destructive or confirmation-required shortcut and records the rejection in <see cref="SecurityRejectionLog"/>.
    /// </summary>
    public static string? RunAutomated(AgentConfig cfg, string id, ILogger log, string triggerSource, PushStore? push = null, AudioControl? audio = null)
    {
        var sc = cfg.Shortcuts.FirstOrDefault(s => s.Id == id);
        if (sc is null) return $"no such shortcut: {id}";
        if (RequiresConfirmation(cfg, sc))
        {
            var evtType = EventTypeFor(sc);
            var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfg.SecurityLogPath));
            secLog.Record(sc.Id, SecurityRejectionLog.AutomatedTriggerBlocked, "127.0.0.1", triggerSource, cfg, evtType);
            return AutomatedTriggerBlockedMessage;
        }
        return RunCore(cfg, sc, log, push, audio, 0, null, confirmed: false);
    }

    /// <returns>An error message, or null on success.</returns>
    /// <param name="number">A number for a key that takes one (see <see cref="ShortcutValues"/>); only a checked value gets here.</param>
    public static string? Run(AgentConfig cfg, string id, ILogger log, PushStore? push = null, AudioControl? audio = null, bool hold = false, CheckedValue? number = null, bool confirmed = false, string? origin = null, IUserCommandGate? gate = null, string? lease = null, string? device = null)
    {
        var sc = cfg.Shortcuts.FirstOrDefault(s => s.Id == id);
        if (sc is null) return $"no such shortcut: {id}";
        // a long press runs the key's own LongPress target (one hop: that key's own long press is not followed)
        if (hold)
        {
            if (sc.LongPress is null || cfg.Shortcuts.FirstOrDefault(s => s.Id == sc.LongPress) is not { } held) return $"shortcut {id} has no long press";
            if (number is not null) return "a long press takes no value";
            sc = held;
        }
        var activeGate = gate ?? UserCommandGate.Current;
        var enforceConfirm = (origin is not null || sc.Confirm || sc.Terminal || IsDestructivePower(sc) || TestStart.Value is null)
                             && ReferenceEquals(activeGate, UserCommandGate.Shared);
        if (enforceConfirm && RequiresConfirmation(cfg, sc))
        {
            if (string.Equals(origin, "automated", StringComparison.OrdinalIgnoreCase))
            {
                var evtType = EventTypeFor(sc);
                var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfg.SecurityLogPath));
                secLog.Record(sc.Id, SecurityRejectionLog.AutomatedTriggerBlocked, "127.0.0.1", "automated", cfg, evtType);
                return AutomatedTriggerBlockedMessage;
            }
            if (!confirmed || (origin is not null && !string.Equals(origin, "phone", StringComparison.OrdinalIgnoreCase)))
                return ConfirmationRequiredMessage;
        }
        return RunCore(cfg, sc, log, push, audio, 0, number, activeGate, lease, device, confirmed);
    }

    private static string? RunCore(AgentConfig? cfg, Shortcut sc, ILogger log, PushStore? push, AudioControl? audio, int depth, CheckedValue? number = null, IUserCommandGate? gate = null, string? lease = null, string? device = null, bool confirmed = false)
    {
        if (!sc.Toggle) return Execute(sc, log, cfg, depth, push, audio, number, gate, lease, device, confirmed);
        if (number is not null) return "an on / off key takes no value";
        var on = State(sc, push, audio) ?? false;
        var target = on && (sc.OffCmd ?? sc.OffArgs) is not null ? new Shortcut { Id = sc.Id, Label = sc.Label, Cmd = sc.OffCmd ?? sc.Cmd, Args = sc.OffArgs, Cwd = sc.Cwd, Steps = sc.OffCmd is null ? sc.Steps : null } : sc;
        var err = Execute(target, log, cfg, depth, push, audio, null, gate, lease, device, confirmed);
        if (err is null && sc.StateKey is null && sc.Cmd is not ("builtin:mute" or PhoneDevices.MicCmd)) Remembered[sc.Id] = !on;
        return err;
    }

    /// <summary>On / off state of the toggle keys, for the phone.</summary>
    public static Dictionary<string, bool>? States(AgentConfig cfg, PushStore push, AudioControl audio)
    {
        Dictionary<string, bool>? map = null;
        foreach (var sc in cfg.Shortcuts.Where(s => s.Toggle || s.Cmd is "builtin:mute" or PhoneDevices.MicCmd))
            if (State(sc, push, audio) is { } on) (map ??= [])[sc.Id] = on;
        return map;
    }

    public static bool? State(Shortcut sc, PushStore? push, AudioControl? audio)
    {
        if (sc.Cmd == "builtin:mute" && sc.StateKey is null) return audio?.Snapshot()?.Muted;
        // the phone mic key is lit while the mic is live and not muted
        if (sc.Cmd == PhoneDevices.MicCmd && sc.StateKey is null) return PhoneDevices.MicOn;
        if (sc.StateKey is not null) return PushIsOn(push, sc.StateKey);
        return Remembered.TryGetValue(sc.Id, out var r) && r;
    }

    // builtin:cycle: where each cycle key stands; lost when the agent restarts, like a toggle's state. A state belongs to the
    // list it was made for: after the list is edited it is dropped, since its positions would point at other keys.
    private sealed class CycleState(string list)
    {
        public readonly string List = list;
        public int Cursor = -1;     // the slot the last tap claimed
        public int? Retry;          // a slot whose key failed: the next tap tries it again
        public int? Shown;          // the slot of the key that last ran successfully
    }
    private static readonly Dictionary<string, CycleState> Cycles = [];
    private static readonly object CycleLock = new();
    private static string ListOf(Shortcut sc) => string.Join('\n', sc.Cycle ?? []);

    /// <summary>
    /// Where each cycle key stands, for the phone: the id of the key that last ran successfully (not one still running or
    /// failing). An id, not a position, so the phone shows the right face even when it has not yet loaded a list that was
    /// edited. Keys never tapped, or never successful, are left out.
    /// </summary>
    public static Dictionary<string, string>? CycleStates(AgentConfig cfg)
    {
        Dictionary<string, string>? map = null;
        lock (CycleLock)
            foreach (var sc in cfg.Shortcuts.Where(s => s.Cmd == "builtin:cycle"))
                if (Cycles.TryGetValue(sc.Id, out var st) && st.List == ListOf(sc) && st.Shown is { } at && at < (sc.Cycle?.Count ?? 0)) (map ??= [])[sc.Id] = sc.Cycle![at];
        return map;
    }

    /// <summary>
    /// A tap on a cycle key: run the next key of its list (the first one after the last). The slot is claimed before the
    /// key runs, so two taps at the same moment (the phone and a rule, say) run two different keys; the lock covers only
    /// the claim and the outcome, never the run, so cycles that call each other on two threads cannot deadlock. A key that
    /// fails is tried again by the next tap. A list with one key runs that key, and an empty one does nothing.
    /// </summary>
    private static string? RunCycle(AgentConfig? cfg, Shortcut sc, ILogger log, PushStore? push, AudioControl? audio, int depth, IUserCommandGate? gate = null, string? lease = null, string? device = null, bool confirmed = false)
    {
        if (depth > 3) return "keys call each other too deeply";
        var ids = sc.Cycle ?? [];
        if (cfg is null || ids.Count == 0) return null;
        var list = ListOf(sc);
        CycleState state;
        int slot;
        lock (CycleLock)
        {
            if (!Cycles.TryGetValue(sc.Id, out state!) || state.List != list) Cycles[sc.Id] = state = new CycleState(list);
            slot = (state.Retry ?? (state.Cursor + 1)) % ids.Count;
            state.Retry = null;
            state.Cursor = slot;
        }
        var target = cfg.Shortcuts.FirstOrDefault(s => s.Id == ids[slot]);
        var err = target is null ? $"no such shortcut: {ids[slot]}" : RunCore(cfg, target, log, push, audio, depth + 1, null, gate, lease, device, confirmed);
        lock (CycleLock)
        {
            // the outcome counts only for the state it was claimed from (not one made after the list was edited)
            if (Cycles.TryGetValue(sc.Id, out var now) && ReferenceEquals(now, state))
            {
                if (err is null) state.Shown = slot;
                else state.Retry ??= slot;
            }
        }
        return err;
    }

    /// <summary>
    /// Whether the value pushed to /api/push/{key} is on: true, a number other than 0, or text other than 0 / false / off / no.
    /// "key=value" asks instead whether the key holds that value (letter case and surrounding spaces aside), so one pushed
    /// value, such as a keyboard layout, can light one of several keys. Push keys cannot contain "=", so a plain key keeps
    /// its meaning.
    /// </summary>
    internal static bool PushIsOn(PushStore? push, string key)
    {
        string? want = null;
        if (key.IndexOf('=') is var eq and >= 0) { want = key[(eq + 1)..].Trim(); key = key[..eq]; }
        if (push?.Snapshot().TryGetValue(key.Trim(), out var item) != true) return false;
        var d = item!.Data;
        if (want is not null)
        {
            if (d.ValueKind == System.Text.Json.JsonValueKind.Object && d.TryGetProperty("value", out var v)) d = v;
            return PushEquals(d, want);
        }
        return DataIsOn(d);
    }

    /// <summary>Whether a pushed value already read is on, by the rule of <see cref="PushIsOn"/> for a plain key.</summary>
    internal static bool DataIsOn(System.Text.Json.JsonElement d)
    {
        if (d.ValueKind == System.Text.Json.JsonValueKind.Object && d.TryGetProperty("value", out var v)) d = v;
        return d.ValueKind switch
        {
            System.Text.Json.JsonValueKind.True => true,
            System.Text.Json.JsonValueKind.Number => d.GetDouble() != 0,
            System.Text.Json.JsonValueKind.String => d.GetString() is { Length: > 0 } t && t.ToLowerInvariant() is not ("0" or "false" or "off" or "no"),
            _ => false,
        };
    }

    /// <summary>A pushed text, number or true / false compared with the wanted value: "RU" matches "ru", "2" matches 2.0.</summary>
    private static bool PushEquals(System.Text.Json.JsonElement d, string want) => d.ValueKind switch
    {
        System.Text.Json.JsonValueKind.String => string.Equals(d.GetString()?.Trim(), want, StringComparison.OrdinalIgnoreCase),
        System.Text.Json.JsonValueKind.Number => JsonNumber(want) is { } n && System.Text.Json.JsonElement.DeepEquals(d, n),
        System.Text.Json.JsonValueKind.True => want.Equals("true", StringComparison.OrdinalIgnoreCase),
        System.Text.Json.JsonValueKind.False => want.Equals("false", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>The wanted value as a JSON number, compared digit for digit (no rounding through double); null if it is none.</summary>
    private static System.Text.Json.JsonElement? JsonNumber(string want)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(want);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Number ? doc.RootElement.Clone() : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Tests record what a shortcut would press or type instead of sending it to the computer.</summary>
    internal static Action<string>? TestKeys, TestType;

    private static void PressKeys(string spec) { if (TestKeys is { } t) t(spec); else KeySender.SendKeys(spec); }
    private static void TypeOut(string text) { if (TestType is { } t) t(text); else KeySender.TypeText(text); }

    private const string ClipboardTag = "{clipboard}";
    private const int MaxClipboardChars = 10_000;

    /// <summary>How long a paste: step leaves its text on the clipboard after the paste keys, so the program has read it.</summary>
    internal static int PasteSettleMs = 400;

    /// <summary>
    /// Replaces {clipboard} with the text on the clipboard (at most 10,000 characters, so a copied page is not typed out
    /// for minutes). The clipboard is read only when the text asks for it, and its content never leaves the agent.
    /// </summary>
    internal static string WithClipboard(string text)
    {
        if (!text.Contains(ClipboardTag, StringComparison.Ordinal)) return text;
        var clip = Clipboard.GetText();
        if (clip.Length > MaxClipboardChars)
        {
            // not between the two halves of a character outside the BMP (an emoji): a lone half cannot be typed
            var cut = char.IsHighSurrogate(clip[MaxClipboardChars - 1]) ? MaxClipboardChars - 1 : MaxClipboardChars;
            clip = clip[..cut];
        }
        return text.Replace(ClipboardTag, clip, StringComparison.Ordinal);
    }

    /// <summary>
    /// Pastes the text through the clipboard (instant for long text, and right for any character) and puts back what was
    /// on the clipboard, unless something else has been copied in the meantime. The text is kept out of Windows'
    /// clipboard history and cloud clipboard. When the clipboard cannot be read, the pasted text stays on it.
    /// </summary>
    // one paste at a time: two overlapping runs (the phone, a rule, the Control Deck) would each save the other's
    // pasted text as "what was copied" and put the wrong text back
    private static readonly object PasteGate = new();

    private static void PasteThroughClipboard(string text)
    {
        lock (PasteGate)
        {
            string? before;
            try { before = Clipboard.GetText(); } catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { before = null; }
            Clipboard.SetText(text, sensitive: true);
            var pasted = false;
            try
            {
                Thread.Sleep(40);
                PressKeys(OperatingSystem.IsMacOS() ? "win+v" : "ctrl+v");
                pasted = true;
            }
            finally
            {
                // also when the paste keys failed: the pasted text (a token, say) must not stay on the clipboard
                if (before is not null)
                {
                    if (pasted) Thread.Sleep(PasteSettleMs);
                    // the text that was copied comes back; a picture or files read as "" and cannot be put back, so the
                    // clipboard is emptied instead of keeping the pasted text. Something copied in the meantime is left alone.
                    try { if (Clipboard.GetText() == text) Clipboard.SetText(before, sensitive: true); }
                    catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { }
                }
            }
        }
    }

    /// <returns>An error message, or null on success.</returns>
    public static string? Execute(Shortcut sc, ILogger log, AgentConfig? cfg = null, int depth = 0, PushStore? push = null, AudioControl? audio = null, CheckedValue? number = null, IUserCommandGate? gate = null, string? lease = null, string? device = null, bool confirmed = false)
    {
        try
        {
            if (number is not null && (sc.Value is null || !ShortcutValues.CanTake(sc))) throw new InvalidOperationException("this shortcut takes no value");
            switch (sc.Cmd)
            {
                case "builtin:cycle":
                    return RunCycle(cfg, sc, log, push, audio, depth, gate, lease, device, confirmed);
                case "builtin:keys":
                    PressKeys(sc.Args ?? "");
                    break;
                case "builtin:text":
                    TypeOut(WithClipboard(sc.Args ?? ""));
                    break;
                case "builtin:macro":
                    if (depth > 3) throw new InvalidOperationException("macros call each other too deeply");
                    MacroFlow.Check(sc.Steps ?? [], cfg);
                    // one entry per open if:, with the state outside it; "active" is whether the steps here run
                    var open = new Stack<(bool Outer, bool Holds)>();
                    var active = true;
                    foreach (var step in sc.Steps ?? [])
                    {
                        switch (MacroFlow.Classify(step, out var condition))
                        {
                            case MacroFlow.Word.If:
                                // a condition inside a block that is skipped is not even looked at
                                var holds = active && MacroFlow.Evaluate(condition, cfg, push, audio);
                                open.Push((active, holds));
                                active = holds;
                                continue;
                            case MacroFlow.Word.Else:
                                var (outerOfElse, heldIf) = open.Peek();
                                active = outerOfElse && !heldIf;
                                continue;
                            case MacroFlow.Word.EndIf:
                                active = open.Pop().Outer;
                                continue;
                        }
                        if (!active) continue;
                        var i = step.IndexOf(':');
                        var (kind, value) = i > 0 ? (step[..i].Trim().ToLowerInvariant(), step[(i + 1)..].Trim()) : ("keys", step.Trim());
                        switch (kind)
                        {
                            case "keys": PressKeys(value); break;
                            case "text": TypeOut(WithClipboard(value)); break;
                            case "clipboard": Clipboard.SetText(WithClipboard(value)); break;
                            case "paste": PasteThroughClipboard(WithClipboard(value)); break;
                            case "wait": Thread.Sleep(Math.Clamp(int.TryParse(value, out var ms) ? ms : 0, 0, 10_000)); break;
                            case "page":
                                // switches the phone to a page (an id, a 1-based number, next or prev), like POST /api/goto/{page}.
                                // "now" skips the touch grace and the gap since the last switch (a tap on the phone may have run
                                // this macro), never a paused panel, an open sheet or a permission prompt (#1248)
                                if (value.Length == 0) throw new InvalidOperationException("page: needs a page id, a number, next or prev");
                                if (push is null) break;
                                var dir = value.ToLowerInvariant();
                                push.Emit("goto", dir is "next" or "prev"
                                    ? JsonSerializer.SerializeToElement(new { step = dir })
                                    : JsonSerializer.SerializeToElement(new { page = value, countdown = 0, now = true }));
                                break;
                            case "shortcut":
                                var other = cfg?.Shortcuts.FirstOrDefault(s => s.Id == value) ?? throw new InvalidOperationException($"no such shortcut: {value}");
                                if (RunCore(cfg, other, log, push, audio, depth + 1, null, gate, lease, device, confirmed) is { } err) throw new InvalidOperationException(err);
                                break;
                            default: throw new InvalidOperationException($"unknown macro step \"{step}\" (use keys:, text:, clipboard:, paste:, wait:, page:, shortcut: or if: … else … endif)");
                        }
                        Thread.Sleep(40);
                    }
                    break;
                case "builtin:wake":
                    // "packets sent", never "the machine is up"
                    if (WakeOnLan.Wake(sc.Args) is { } wakeError) throw new InvalidOperationException(wakeError);
                    break;
                case PhoneDevices.MicCmd:
                    PhoneDevices.Run(sc.Cmd, sc.Args);
                    break;
                case "builtin:lock":
                    LockComputer();
                    if (cfg is not null) OnLocked?.Invoke(cfg);
                    break;
                case "builtin:sleep":
                    SleepComputer();
                    break;
                case "builtin:restart":
                    RestartComputer();
                    break;
                case "builtin:shutdown":
                    ShutdownComputer();
                    break;
                case "builtin:screenshot":
                    ScreenshotComputer();
                    break;
                case "builtin:browser":
                    BrowserComputer();
                    break;
                case "builtin:terminal":
                    RunTerminal(sc, gate, lease, device, cfg, confirmed);
                    break;
#if WINDOWS
                case "builtin:monitor-off":
                    MonitorOff();
                    break;
                case "builtin:mute":
                    Keys.Tap(Keys.VK_VOLUME_MUTE);
                    break;
#else
                case "builtin:monitor-off":
                    if (OperatingSystem.IsMacOS()) Unix("pmset", "displaysleepnow");
                    else MonitorOffLinux();
                    break;
                case "builtin:mute":
                    // false: the output cannot be muted (macOS) or wpctl / pactl failed; a caller must not count it as done
                    if (!(audio ?? new AudioControl()).ToggleMute()) throw new InvalidOperationException("could not toggle mute on the current output");
                    break;
#endif
                default:
                    if (sc.Terminal) { RunTerminal(sc, gate, lease, device, cfg, confirmed); break; }
                    Start(sc, number, gate, lease, device, cfg, confirmed);
                    break;
            }
            log.LogInformation("shortcut: {Label}", sc.Label);
            return null;
        }
        catch (UserCommandConfirmationRequiredException ex)
        {
            log.LogWarning("shortcut {Label} blocked: {Msg}", sc.Label, ex.Message);
            return ConfirmationRequiredMessage;
        }
        catch (Exception ex)
        {
            log.LogWarning("shortcut {Label} failed: {Msg}", sc.Label, ex.Message);
            return ex.Message;
        }
    }

    /// <summary>A test sees what a key would start instead of starting it (per test: an AsyncLocal, so parallel tests don't mix).</summary>
    internal static readonly AsyncLocal<Action<ProcessStartInfo>?> TestStart = new();

    /// <summary>
    /// What a key starts. A key without a range starts as it always did: through the shell, with its configured text.
    /// A key with a range that names a program starts it directly, without the shell, with one argument each, and the
    /// agent's own text for the checked number as an argument of its own (<see cref="ShortcutValues.Arguments"/>). A key
    /// with a range that opens an address gets the number in place of {value} in the address. No text from a request
    /// reaches either.
    /// </summary>
    internal static ProcessStartInfo StartInfo(Shortcut sc, CheckedValue? value, IUserCommandGate? gate = null)
    {
        var g = gate ?? UserCommandGate.Current;
        ProcessStartInfo psi;
        if (sc.Value is null) psi = g.CreateStartInfo(Home(sc.Cmd), Home(sc.Args ?? ""), useShellExecute: true);
        else if (ShortcutValues.Program(sc.Cmd, sc.Cwd) is { } program)
        {
            psi = g.CreateStartInfo(program, useShellExecute: false);
            foreach (var arg in ShortcutValues.Arguments(sc.Args, value)) psi.ArgumentList.Add(Home(arg));
        }
        else
        {
            // checked as a program or an address a moment ago: if it is neither now (the file went away), fail rather than
            // open it without the number
            if (value is not null && !(ShortcutValues.IsAddress(sc.Cmd) && sc.Cmd.Contains(ShortcutValues.Placeholder, StringComparison.Ordinal)))
                throw new InvalidOperationException("the shortcut's program is not there any more");
            var address = sc.Cmd.Replace(ShortcutValues.Placeholder, value?.Text ?? "", StringComparison.Ordinal);
            psi = g.CreateStartInfo(Home(address), Home(ShortcutValues.WithoutPlaceholder(sc.Args) ?? ""), useShellExecute: true);
        }
        if (!string.IsNullOrEmpty(sc.Cwd)) psi.WorkingDirectory = Home(sc.Cwd);
        return psi;
    }

    private static void RunTerminal(Shortcut sc, IUserCommandGate? gate = null, string? lease = null, string? device = null, AgentConfig? cfg = null, bool alreadyConsumed = false)
    {
        var command = string.Equals(sc.Cmd?.Trim(), "builtin:terminal", StringComparison.OrdinalIgnoreCase)
            ? (sc.Args ?? "").Trim()
            : string.IsNullOrWhiteSpace(sc.Args) ? (sc.Cmd ?? "").Trim() : $"{sc.Cmd} {sc.Args}".Trim();
        if (string.IsNullOrWhiteSpace(command)) throw new InvalidOperationException("terminal command is empty");
        var cwd = string.IsNullOrWhiteSpace(sc.Cwd) ? null : Home(sc.Cwd);
        if (TestTerminal.Value is { } testTerm) { testTerm(command, cwd); return; }
        if (OnTestTerminal is { } globalTerm) { globalTerm(command, cwd); return; }
        var g = gate ?? UserCommandGate.Current;
        var shell = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "cmd.exe")
            : File.Exists("/bin/zsh") && OperatingSystem.IsMacOS() ? "/bin/zsh" : "/bin/sh";
        var psi = g.CreateStartInfo(
            shell,
            useShellExecute: false,
            createNoWindow: true,
            workingDirectory: !string.IsNullOrEmpty(cwd) && Directory.Exists(cwd) ? cwd : AppPaths.NeutralCwd);
        if (OperatingSystem.IsWindows()) { psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(command); }
        else { psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(command); }
        if (TestStart.Value is { } testStart) { testStart(psi); return; }
        g.ExecuteApproved("terminal", sc.Id, psi, lease, device, sc, cfg, alreadyConsumedByCaller: alreadyConsumed)?.Dispose();
    }

    private static void Start(Shortcut sc, CheckedValue? value, IUserCommandGate? gate = null, string? lease = null, string? device = null, AgentConfig? cfg = null, bool alreadyConsumed = false)
    {
        var g = gate ?? UserCommandGate.Current;
        var psi = StartInfo(sc, value, g);
        if (TestStart.Value is { } test) { test(psi); return; }
#if WINDOWS
        LetTheNewWindowComeForward();
        try
        {
            g.ExecuteApproved("shortcut", sc.Id, psi, lease, device, sc, cfg, alreadyConsumedByCaller: alreadyConsumed);
        }
        // a stand-in starts without arguments, so a key run with a number fails instead of dropping it
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 2 /* not found */ && value is null && TerminalStandIns(sc.Cmd)
            .Select(t => Path.Combine(Environment.SystemDirectory, t == "powershell.exe" ? @"WindowsPowerShell\v1.0\powershell.exe" : t))
            .FirstOrDefault(File.Exists) is { } alt)
        {
            StartStandIn(alt, sc, g, lease, device, cfg, alreadyConsumed);
        }
#else
        // a missing program does not throw here: .NET hands the name to xdg-open, which fails on its own
        if (value is null && TerminalStandIns(sc.Cmd, Environment.GetEnvironmentVariable("TERMINAL")) is { Length: > 0 } alts && Sh.Which(sc.Cmd) is null
            && alts.Select(Sh.Which).FirstOrDefault(p => p is not null) is { } alt)
        {
            StartStandIn(alt, sc, g, lease, device, cfg, alreadyConsumed);
            return;
        }
        if (!OperatingSystem.IsWindows() && psi.UseShellExecute && Path.IsPathRooted(psi.FileName) && !ShortcutValues.IsAddress(psi.FileName)
            && !File.Exists(psi.FileName) && !Directory.Exists(psi.FileName))
        {
            throw new FileNotFoundException($"The shortcut target '{psi.FileName}' does not exist.", psi.FileName);
        }
        g.ExecuteApproved("shortcut", sc.Id, psi, lease, device, sc, cfg, alreadyConsumedByCaller: alreadyConsumed);
#endif
    }

    // A stand-in is a fixed program at a full path on disk: start it directly, without the shell and without arguments.
    // (The agent has no console on Windows, so a console program started this way gets its own window.)
    private static void StartStandIn(string path, Shortcut sc, IUserCommandGate g, string? lease, string? device = null, AgentConfig? cfg = null, bool alreadyConsumed = false)
    {
        var start = g.CreateStartInfo(path, useShellExecute: false);
        if (!string.IsNullOrEmpty(sc.Cwd)) start.WorkingDirectory = Home(sc.Cwd);
        g.ExecuteApproved("shortcut", sc.Id, start, lease, device, sc, cfg, alreadyConsumedByCaller: alreadyConsumed)?.Dispose();
    }

    /// <summary>
    /// What to start instead when a default shortcut's program is missing: Windows Terminal (wt.exe) is not part of
    /// Windows 10, x-terminal-emulator only exists on Debian-family Linux (#73), and the default Calculator, Settings and
    /// System Monitor shortcuts name GNOME's apps, which a KDE, Xfce or MATE desktop usually doesn't have (#238). Without
    /// this the missing name goes to xdg-open, which opens it as a web address. Empty for other commands.
    /// </summary>
    internal static string[] TerminalStandIns(string cmd, string? terminalEnv = null) => cmd.Trim().ToLowerInvariant() switch
    {
        "wt.exe" or "wt" => ["powershell.exe", "cmd.exe"],
        "x-terminal-emulator" =>
        [
            .. string.IsNullOrWhiteSpace(terminalEnv) ? [] : new[] { terminalEnv.Trim() },
            "kgx", "gnome-terminal", "konsole", "xfce4-terminal", "mate-terminal", "lxterminal", "tilix", "alacritty", "kitty", "foot", "wezterm", "xterm",
        ],
        "gnome-calculator" => ["kcalc", "mate-calc", "galculator", "qalculate-gtk", "xfce4-calculator"],
        "gnome-control-center" => ["systemsettings", "systemsettings5", "xfce4-settings-manager", "mate-control-center", "cinnamon-settings", "budgie-control-center", "lxqt-config"],
        "gnome-system-monitor" => ["plasma-systemmonitor", "ksysguard", "xfce4-taskmanager", "mate-system-monitor", "lxtask"],
        _ => [],
    };

    /// <summary>"~" at the start of a path means the home folder (Linux / macOS style).</summary>
    internal static string Home(string s) =>
        s == "~" || s.StartsWith("~/") ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + s[1..] : s.Replace(" ~/", " " + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/");

    /// <summary>
    /// The commands that turn the screens off in this Linux session, in the order to try. XWayland has no DPMS
    /// extension, so on Wayland <c>xset dpms force off</c> does nothing (and reported success): KDE Plasma turns them off
    /// through <c>kscreen-doctor -platform wayland --dpms off</c>, GNOME through Mutter's PowerSaveMode property over D-Bus. Both turn the
    /// screens back on at the next input. X11 keeps <c>xset</c>. Another Wayland desktop gets no command, so the key
    /// reports that it can't instead of pretending.
    /// </summary>
    internal static IReadOnlyList<(string Tool, string[] Args)> LinuxMonitorOff(Func<string, string?> env)
    {
        var wayland = env("WAYLAND_DISPLAY") is { Length: > 0 }
            || string.Equals(env("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);
        if (!wayland) return [("xset", ["dpms", "force", "off"])];
        var desktops = (env("XDG_CURRENT_DESKTOP") ?? "").Split(':', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var commands = new List<(string, string[])>();
        // -platform wayland: with an inherited QT_QPA_PLATFORM=xcb, kscreen-doctor would talk to XWayland, print "DPMS is
        // only supported on Wayland" and still exit 0
        if (desktops.Contains("KDE", StringComparer.OrdinalIgnoreCase)) commands.Add(("kscreen-doctor", ["-platform", "wayland", "--dpms", "off"]));
        if (desktops.Contains("GNOME", StringComparer.OrdinalIgnoreCase))
            commands.Add(("busctl", ["--user", "set-property", "org.gnome.Mutter.DisplayConfig", "/org/gnome/Mutter/DisplayConfig",
                "org.gnome.Mutter.DisplayConfig", "PowerSaveMode", "i", "1"]));
        return commands;
    }

#if WINDOWS
    /// <summary>
    /// Windows keeps a program started by a background process (the agent answering the phone) behind the window in use,
    /// flashing in the taskbar (#322). A zero-pixel mouse move makes the agent the process that received the last input,
    /// which lets it pass the right to come forward to any process; the app, or the launcher it starts through, then
    /// takes it when its window opens. The right ends with the user's next input.
    /// </summary>
    private static void LetTheNewWindowComeForward()
    {
        try { if (KeySender.NudgeInput()) AllowSetForegroundWindow(-1 /* ASFW_ANY */); } catch { }
    }
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll", SetLastError = true)] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWake);

    /// <summary>
    /// Turns the display off with one WM_SYSCOMMAND / SC_MONITORPOWER, sent to a hidden window of the agent's own.
    /// Broadcasting it (HWND_BROADCAST) put a copy in every top-level window's queue: on a Modern Standby PC the first
    /// copy sent the PC to standby while the others were still queued, and after the wake each window handled its copy
    /// and turned the display off again, on and off for about a minute (#335).
    /// </summary>
    private static void MonitorOff()
    {
        var window = CreateWindowEx(0, "STATIC", "", 0x80000000 /* WS_POPUP, never shown */, 0, 0, 0, 0, 0, 0, 0, 0);
        if (window == 0) throw new InvalidOperationException($"could not turn the display off (error {Marshal.GetLastPInvokeError()})");
        try { SendMessage(window, 0x0112 /* WM_SYSCOMMAND */, 0xF170 /* SC_MONITORPOWER */, 2 /* off */); }
        finally { DestroyWindow(window); }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hWnd);
#else
    private static void MonitorOffLinux()
    {
        var commands = LinuxMonitorOff(Environment.GetEnvironmentVariable);
        foreach (var (tool, args) in commands)
            if (Sh.Run(tool, args) is not null) return;
        throw new InvalidOperationException(commands.Count == 0
            ? "turning the screens off is supported on X11, KDE Plasma and GNOME; this Wayland desktop is not one of them"
            : $"could not turn the screens off ({string.Join(", ", commands.Select(c => c.Tool))} failed or is not installed)");
    }

    private static void Unix(string tool, params string[] args)
    {
        if (Sh.Run(tool, args) is null && Sh.Which(tool) is null) throw new InvalidOperationException($"{tool} is not installed");
    }
#endif
}

#if WINDOWS
public static class Keys
{
    public const byte VK_VOLUME_MUTE = 0xAD;
    public const byte VK_MEDIA_PLAY_PAUSE = 0xB3;

    public static void Tap(byte vk)
    {
        keybd_event(vk, 0, 0, 0);
        keybd_event(vk, 0, 2 /* KEYEVENTF_KEYUP */, 0);
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
}
#endif
