using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

public sealed partial class ControlDeck
{
    private readonly Lock _mixerGate = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _actionResults = new();
    private nint _mixerLibrary;
    private string? _mixerPath;
    private VmLogin? _vmLogout, _vmDirty;
    private VmGet? _vmGet;
    private VmSet? _vmSet;
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int VmLogin();
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] private delegate int VmGet([MarshalAs(UnmanagedType.LPStr)] string name, out float value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] private delegate int VmSet([MarshalAs(UnmanagedType.LPStr)] string name, float value);

    internal Func<ProcessStartInfo, TimeSpan, CancellationToken, Task<ToolProcess.Result>> RunSystemAudioRouteToolAsync { get; init; } =
        (psi, timeout, token) => ToolProcess.RunAsync(psi, timeout, token);

    internal static ProcessStartInfo CreateWindowsFixedRouteAudioStartInfo() =>
        ToolProcess.CreateLocalStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sndvol.exe"),
            argumentList: ["-f"]);

    private async Task<DeckResult> Workflow(DeckAction action, CancellationToken ct, string? op = null, string? lease = null, string? device = null, string? origin = null)
    {
        var cfgNow = _config.Get();
        if (!cfgNow.EnableOptionalInternetFeatures)
            return new(false, "Optional internet features are disabled for GitHub workflows");
        if (!Regex.IsMatch(action.Target, @"\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z")
            || !Regex.IsMatch(action.Argument ?? "", @"\A[A-Za-z0-9_.-]+\z")) return new(false, "Configure a repository and workflow filename");
        var gh = ToolProcess.Find("gh"); if (gh is null) return new(false, "Install and sign in to GitHub CLI on the computer");

        var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfgNow.SecurityLogPath));
        if (!string.Equals(origin ?? "phone", "phone", StringComparison.OrdinalIgnoreCase))
        {
            secLog.Record(action.Id, SecurityRejectionLog.AutomatedTriggerBlocked, "127.0.0.1", device ?? (origin ?? "automated"), cfgNow, SecurityRejectionLog.CustomCommandRejected);
            return new(false, Shortcuts.AutomatedTriggerBlockedMessage, Reason: SecurityRejectionLog.AutomatedTriggerBlocked);
        }

        var gate = UserCommandGate.Current;
        if (ReferenceEquals(gate, UserCommandGate.Shared))
        {
            var confirmations = ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
            var leaseTarget = $"workflow:{action.Id}";
            if (string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase))
                return new(true, Lease: confirmations.Arm(leaseTarget, device));
            if (!UserCommandGate.Shared.TryConsumeChallenge(leaseTarget, lease, device, out var failureReason, confirmations))
            {
                secLog.Record(action.Id, failureReason, device: device, cfg: cfgNow, eventType: SecurityRejectionLog.CustomCommandRejected);
                var challenge = failureReason == SecurityRejectionLog.MissingConfirmation
                    ? confirmations.Arm(leaseTarget, device)
                    : null;
                return new(false, Shortcuts.ConfirmationRequiredMessage, Lease: challenge, Reason: failureReason);
            }
        }

        var start = gate.CreateStartInfo(gh, useShellExecute: false, createNoWindow: true, redirectStandardOutput: true, redirectStandardError: true, workingDirectory: AppPaths.NeutralCwd);
        foreach (var arg in new[] { "workflow", "run", action.Argument!, "--repo", action.Target }) start.ArgumentList.Add(arg);
        if (!string.IsNullOrWhiteSpace(action.Device)) { start.ArgumentList.Add("--ref"); start.ArgumentList.Add(action.Device); }
        Process? proc;
        try
        {
            proc = gate.ExecuteApproved("workflow", action.Id, start, lease, device, cfg: cfgNow);
        }
        catch (UserCommandConfirmationRequiredException ex)
        {
            return new(false, Shortcuts.ConfirmationRequiredMessage, Reason: ex.ErrorCode);
        }
        using (proc)
        {
            if (proc is null) return new(false, "Dispatch failed");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            try { await proc.WaitForExitAsync(cts.Token); } catch { try { proc.Kill(true); } catch { } }
            var ok = proc.HasExited && proc.ExitCode == 0;
            _actionResults[action.Id] = ok ? "Workflow dispatched" : "Dispatch failed";
            return new(ok, ok ? null : "GitHub refused the workflow; check the computer's GitHub CLI account");
        }
    }

    private async Task<DeckResult> ServiceAction(DeckAction action, int? value, CancellationToken ct, string? op = null, string? lease = null, string? device = null, string? origin = null)
    {
        var cfgNow = _config.Get();
        var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfgNow.SecurityLogPath));
        if (!string.Equals(origin ?? "phone", "phone", StringComparison.OrdinalIgnoreCase))
        {
            secLog.Record(action.Id, SecurityRejectionLog.AutomatedTriggerBlocked, "127.0.0.1", device ?? (origin ?? "automated"), cfgNow, SecurityRejectionLog.QuickActionRejected);
            return new(false, Shortcuts.AutomatedTriggerBlockedMessage, Reason: SecurityRejectionLog.AutomatedTriggerBlocked);
        }
        if (!Regex.IsMatch(action.Target ?? "", @"\A[A-Za-z0-9_.-]{1,256}\z")
            || action.Argument is not ("start" or "stop" or "restart"))
        {
            return new(false, "Configure a service name and start, stop, or restart action");
        }
        var gate = UserCommandGate.Current;
        if (ReferenceEquals(gate, UserCommandGate.Shared))
        {
            var confirmations = ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
            var leaseTarget = $"service:{action.Id}";
            if (string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase))
                return new(true, Lease: confirmations.Arm(leaseTarget, device));
            if (!UserCommandGate.Shared.TryConsumeChallenge(leaseTarget, lease, device, out var failureReason, confirmations))
            {
                secLog.Record(action.Id, failureReason, device: device, cfg: cfgNow, eventType: SecurityRejectionLog.QuickActionRejected);
                var challenge = failureReason == SecurityRejectionLog.MissingConfirmation
                    ? confirmations.Arm(leaseTarget, device)
                    : null;
                return new(false, Shortcuts.ConfirmationRequiredMessage, Lease: challenge, Reason: failureReason);
            }
        }
        bool ok;
        using (EnterApprovedPlatformActionScope("service", action.Target!))
        {
            ok = await _native.PlatformAction("service", action.Target!, action.Argument, value ?? action.Value, ct);
        }
        return new(ok, ok ? null : "Integration is unavailable or requires setup on the computer");
    }

    internal async Task<DeckResult> RouteAudio(DeckAction action, CancellationToken ct, bool forceWindowsSystemHelper = false)
    {
        // Linux (pactl) moves the streams itself; Windows uses its fixed system helper via ToolProcess (zero config/phone args, no confirmation)
        var native = !forceWindowsSystemHelper && _native.CanRouteApplications;
        if (!native && !OperatingSystem.IsWindows() && !forceWindowsSystemHelper)
            return new(false, OperatingSystem.IsLinux() ? "Application routing needs pactl and a running sound server on the computer"
                : "Application routing is not available on this computer");
        if (string.IsNullOrWhiteSpace(action.Target) || action.Target.Length > 256 || action.Device is null
            || !Audio().Devices.Any(d => d.Id == action.Device && d.Direction == "output"))
            return new(false, "Choose an application and an active output device");
        if (native)
        {
            var moved = _native.RouteApplication(action.Target, action.Device, ct);
            Invalidate();
            _actionResults[action.Id] = moved switch { > 0 => "Routed", 0 => "Not playing", _ => "Routing request failed" };
            return moved switch
            {
                > 0 => new(true),
                0 => new(false, "The application is not playing any audio right now"),
                _ => new(false, "The application routing request failed"),
            };
        }
        var start = CreateWindowsFixedRouteAudioStartInfo();
        var result = await RunSystemAudioRouteToolAsync(start, TimeSpan.FromSeconds(10), ct);
        _actionResults[action.Id] = result.ExitCode == 0 ? "Routing requested" : "Routing request failed";
        return new(result.ExitCode == 0, result.ExitCode == 0 ? null : "The application routing request failed");
    }

    internal static bool MixerParameter(string name) => Regex.IsMatch(name,
        @"\A(?:Strip|Bus)\[(?:[0-9]|[1-5][0-9]|6[0-3])\]\.(?:Gain|Mute|Solo|Mono|A[1-5]|B[1-3])\z", RegexOptions.CultureInvariant);
    private bool ConnectMixer()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var path = _config.Get().Controls.MixerLibrary;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        if (_mixerLibrary != 0 && path == _mixerPath) return true;
        DisposeMixer();
        try
        {
            _mixerLibrary = NativeLibrary.Load(path); _mixerPath = path;
            T Load<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_mixerLibrary, name));
            var login = Load<VmLogin>("VBVMR_Login");
            _vmLogout = Load<VmLogin>("VBVMR_Logout"); _vmDirty = Load<VmLogin>("VBVMR_IsParametersDirty");
            _vmGet = Load<VmGet>("VBVMR_GetParameterFloat"); _vmSet = Load<VmSet>("VBVMR_SetParameterFloat");
            if (login() < 0) { DisposeMixer(); return false; }
            return true;
        }
        catch { DisposeMixer(); return false; }
    }
    private string? MixerValue(DeckAction action)
    {
        lock (_mixerGate)
        {
            if (!MixerParameter(action.Target) || !ConnectMixer() || _vmDirty!() < 0 || _vmGet!(action.Target, out var value) != 0 || !float.IsFinite(value)) return null;
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
    private DeckResult MixerAction(DeckAction action, int? value)
    {
        lock (_mixerGate)
        {
            if (!MixerParameter(action.Target) || !ConnectMixer() || _vmDirty!() < 0) return new(false, "Configure the installed Voicemeeter Remote DLL and start its audio engine");
            var level = action.Target.EndsWith(".Gain", StringComparison.Ordinal) ? Math.Clamp(value ?? action.Value, -60, 12) : Math.Clamp(value ?? action.Value, 0, 1);
            return _vmSet!(action.Target, level) == 0 ? new(true) : new(false, "Voicemeeter refused the parameter");
        }
    }
    private void DisposeMixer()
    {
        lock (_mixerGate)
        {
            if (_mixerLibrary == 0) return;
            try { _vmLogout?.Invoke(); } catch { }
            NativeLibrary.Free(_mixerLibrary); _mixerLibrary = 0; _mixerPath = null; _vmGet = null; _vmSet = null; _vmLogout = null; _vmDirty = null;
        }
    }
    private DeckItem Describe(DeckAction action)
    {
        var normKind = (action.Kind ?? "").Trim().ToLowerInvariant();
        var state = normKind is "task" or "server" ? _tasks.State(action.Id) : _actionResults.GetValueOrDefault(action.Id);
        var available = true;
        if (normKind is "power" or "power-arm") { available = false; state = "Use dedicated power controls"; }
        if (normKind == "service") { state = _native.ActionState(action) ?? "Service unavailable"; available = state != "Service unavailable"; }
        if (normKind is "sound" or "radio")
        {
            if (normKind == "radio")
            {
                if (_radioGate.TryEnter())
                {
                    try
                    {
                        state = _native.ActionState(action);
                        if (state is not null and not "Playing") OnNativeSoundStoppedCore(action.Id);
                    }
                    finally { _radioGate.Exit(); }
                }
                else state = IsRadioPlaying(action) ? "Playing" : "Stopped";
            }
            else state = _native.ActionState(action);
            // null: no player here (Linux / macOS without ffplay, mpv or vlc)
            available = OperatingSystem.IsWindows() || state is not null;
            state ??= OperatingSystem.IsWindows() ? "Playback unavailable" : "Install ffplay, mpv, or vlc";
        }
        if (normKind == "workflow" && ToolProcess.Find("gh") is null) { available = false; state = "Install GitHub CLI"; }
        if (normKind == "playlist" && string.IsNullOrWhiteSpace(_config.Get().Controls.SpotifyClientId) && string.IsNullOrWhiteSpace(_config.Get().Controls.SpotifyToken)) { available = false; state = "Connect Spotify in desktop settings"; }
        if (normKind == "plex-playlist" && (string.IsNullOrWhiteSpace(_config.Get().Controls.PlexUrl) || string.IsNullOrWhiteSpace(_config.Get().Controls.PlexToken))) { available = false; state = "Connect Plex in desktop settings"; }
        if (normKind == "midi" && (!int.TryParse(action.Device, out var midiPort) || !_midi.Any(p => p.Id == midiPort.ToString()))) { available = false; state = "MIDI port unavailable"; }
        if (normKind is "app" or "project" or "shortcut" or "focus")
        {
            var shortcut = _config.Get().Shortcuts.FirstOrDefault(s => s.Id == action.Target);
            available = shortcut is not null; state = shortcut is null ? "Shortcut is missing" : ShortcutRunning(shortcut) ? "Running" : "Ready";
        }
        if (normKind is "mixer" or "mixer-mute") { state = MixerValue(action); available = state is not null; state ??= "Mixer is not connected"; }
        if (normKind == "audio-route" && !_native.CanRouteApplications && !OperatingSystem.IsWindows())
        { available = false; state = OperatingSystem.IsLinux() ? "Needs pactl and a sound server" : "Unavailable"; }
        var cfgNow = _config.Get();
        var targetShortcut = cfgNow.Shortcuts.FirstOrDefault(s => s.Id == action.Target);
        var confirm = normKind is "task" or "server" or "workflow" or "service"
            || (targetShortcut is not null && Shortcuts.RequiresConfirmation(cfgNow, targetShortcut));
        var rev = normKind == "radio"
            ? RadioLogoCache.CacheKey(action, cfgNow.EnableOptionalInternetFeatures && cfgNow.Controls.AllowOnlineRadioLogos)[..12]
            : null;
        return new(action.Id, action.Label, normKind, state, available, rev, Confirm: confirm);
    }
}
