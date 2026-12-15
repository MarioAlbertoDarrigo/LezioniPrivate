using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using PhoneBox.Agent;

// absolute from here on: a bare file name ("--config profile.json") has no folder, and the files kept next to the
// config (the Spotify login, backups) need one
var configPath = Path.GetFullPath(args.SkipWhile(a => a != "--config").Skip(1).FirstOrDefault() ?? AppPaths.ConfigPath);
var configDir = Path.GetDirectoryName(configPath) ?? AppPaths.ConfigDir;
// the saved port (#682); --port wins over it
var endpoint = AgentEndpoint.FromArgs(args, () => AgentEndpoint.SavedPort(configPath));
var Port = endpoint.Port;
string[] SameOrigins = [$"http://127.0.0.1:{Port}", $"http://localhost:{Port}"];

// Older installers expect one line. The paired flag lets new installers ask even an old agent without starting it.
if (args.Contains("--print-install-dir"))
{
    var ignoreAt = Array.IndexOf(args, "--write-ignored-usb");
    if (ignoreAt >= 0 && (ignoreAt + 1 >= args.Length || !AppPaths.TryWriteIgnoredUsb(args[ignoreAt + 1])))
    {
        Environment.ExitCode = 1;
        return;
    }
    // the local port for setup (#682): --write-port and --save-port (see InstallerPort.cs)
    if (InstallerPort.Run(args, configPath, defaultConfig: !args.Contains("--config")) is { } portError)
    {
        Console.Error.WriteLine(portError);
        Environment.ExitCode = 1;
        return;
    }
    Console.WriteLine(AppPaths.InstallDir);
    return;
}

// Single instance: a second launch opens the running instance's settings page and exits.
// After a restart the previous instance may still be shutting down, so wait for it briefly.
var single = new Mutex(false, endpoint.MutexName);
var waitMs = args.Contains("--restart") ? 15_000 : 0;
bool firstInstance;
try { firstInstance = single.WaitOne(waitMs); }
catch (AbandonedMutexException) { firstInstance = true; }
if (!firstInstance)
{
    // the installed agent listens on the port it started on: a port saved since then waits for its restart (#682)
    var running = endpoint.FromArgument ? endpoint
        : endpoint with { Port = AgentEndpoint.ReadRunningPort(Path.Combine(configDir, AgentEndpoint.RunningPortFile)) ?? endpoint.Port };
    try { UserCommandGate.Current.ExecuteApproved("program-startup", running.SettingsUrl, UserCommandGate.Current.CreateStartInfo(running.SettingsUrl, useShellExecute: true)); } catch { }
    return;
}

// #1030: started without a terminal (launchd, systemd, PhoneBox.app), the agent leads a process group no terminal
// owns. A tree kill can leave a stopped child in it, and the kernel then sends SIGHUP to the whole group.
using var hangupGuard = OperatingSystem.IsWindows() ? null : HangupGuard.Install(HangupGuard.HasTerminal());

if (!args.Contains("--config")) AppPaths.EnsureConfig();
AppPaths.RestrictConfig(configPath);
var configStore = new ConfigStore(configPath, ConfigStore.DefaultStatInterval);
configStore.PersistGenerated(); // keep the Wi-Fi token stable across restarts
var lanCfg = configStore.Get().Lan;
// a port Windows reserves or another program holds would stop the whole agent when it starts listening: Wi-Fi stays off
// instead, and Settings says why (/api/lan "portProblem")
var lanPortProblem = lanCfg.Enabled && lanCfg.Port != Port ? Lan.PortProblem(lanCfg.Port) : null;
var lanCert = lanCfg.Enabled && lanCfg.Port != Port && lanPortProblem is null ? Lan.Certificate(configDir) : null;
var activeLanPort = lanCert is not null ? lanCfg.Port : (int?)null;
// USB uses the same certificate as Wi-Fi; the agent hands its fingerprint to the app over adb (see UsbLink.cs)
var usbCert = lanCert ?? Lan.Certificate(configDir);
var usbPort = UsbLink.FreeLoopbackPort();
// a saved port in the system's ephemeral range could come back here once in a long while (it is not bound yet)
while (usbPort == Port) usbPort = UsbLink.FreeLoopbackPort();
var usb = new UsbLink(usbPort, Lan.Fingerprint(usbCert));
// which phone each USB serial belongs to, so Disconnect finds a phone's serial after a restart too
usb.UseDevicesFile(Path.Combine(configDir, "usb-phones.json"));
// USB serials of disconnected phones stay refused across restarts (Allow in Settings clears them)
usb.UseBlockedFile(Path.Combine(configDir, "blocked-usb.json"), id => configStore.Get().IsPhoneBlocked(id));

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.WebHost.ConfigureKestrel(k =>
{
    // a dictation travels in the query (the phone's transport sends no request bodies): 1000 characters of any script,
    // percent-encoded, fit in 16 KB
    k.Limits.MaxRequestLineSize = 16 * 1024;
    k.Listen(IPAddress.Loopback, Port);
    // USB: the end of the phone's adb reverse tunnel, on a port of its own, over TLS the app pins, with the app's key
    k.Listen(IPAddress.Loopback, usb.Port, l => l.UseHttps(usbCert));
    // Wi-Fi / Tailscale: HTTPS with a pinned self-signed certificate, token required (see Lan.cs).
    if (lanCert is not null) k.Listen(IPAddress.Any, lanCfg.Port, l => l.UseHttps(lanCert));
});
builder.Logging.ClearProviders();
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Logging.AddProvider(new FileLoggerProvider());
builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

builder.Services.AddSingleton(configStore);
builder.Services.AddSingleton(endpoint);
builder.Services.AddSingleton(usb);
builder.Services.AddSingleton<AudioControl>();
builder.Services.AddSingleton<AppCatalog>();
builder.Services.AddSingleton(_ => new ShortcutIconUploads(Path.Combine(configDir, "icons")));
builder.Services.AddSingleton(_ => new SoundUploads(Path.Combine(configDir, "sounds")));
builder.Services.AddSingleton(_ => new WallpaperStore(configDir));
builder.Services.AddSingleton(_ => new FontStore(configDir));
// installed plugins (#40, stage 1): <config dir>/plugins, approvals in config.json; a bad folder never stops the agent
builder.Services.AddSingleton(sp => new PluginStore(configDir, sp.GetRequiredService<ConfigStore>(), sp.GetRequiredService<ILogger<PluginStore>>()));
builder.Services.AddSingleton(_ => new PagePictures(Path.Combine(configDir, "page-pictures")));
builder.Services.AddSingleton<PairingCodes>();
// The iOS app's cable link: usbmuxd reaches the app's loopback relay, and each authenticated pipe carries the
// panel's TLS to the Wi-Fi listener above (see IosUsbBridge). It starts on its own and is quiet without an iPhone.
builder.Services.AddSingleton(sp => new IosUsbBridge(
    sp.GetRequiredService<ConfigStore>(),
    activeLanPort,
    sp.GetRequiredService<ILogger<IosUsbBridge>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<IosUsbBridge>());
builder.Services.AddSingleton<SpotifyControl>();
builder.Services.AddSingleton<PlexControl>();
builder.Services.AddSingleton<JellyfinMonitor>();
builder.Services.AddSingleton<ControlDeck>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ControlDeck>());
builder.Services.AddSingleton<PushStore>();
builder.Services.AddSingleton(sp => new StockService(sp.GetRequiredService<ConfigStore>(), sp.GetRequiredService<ILogger<StockService>>()) { RequireOptionalInternetSwitch = true });
// Phone bridge (macOS only): clipboard sharing with the paired phone. Every switch is off until Settings turns it on.
builder.Services.AddSingleton<BridgeStream>();
#if !WINDOWS
if (OperatingSystem.IsMacOS())
{
    // created on first use: a Mac whose pasteboard cannot be reached (no window server) must still start the agent, and a
    // switch that is off never touches the pasteboard at all
    builder.Services.AddSingleton<ITextPasteboard>(sp => new LazyPasteboard(() => new MacPasteboard(), sp.GetRequiredService<ILogger<LazyPasteboard>>()));
    // internal constructor, so the container cannot pick it: build it here
    builder.Services.AddSingleton(sp => new ClipboardBridge(sp.GetRequiredService<ITextPasteboard>(), sp.GetRequiredService<ConfigStore>(),
        sp.GetRequiredService<BridgeStream>(), sp.GetRequiredService<ILogger<ClipboardBridge>>()));
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ClipboardBridge>());
    // the PhoneBox icon and the phone app's icon when the small notifier program can be built here, osascript's plain one otherwise
    builder.Services.AddSingleton<IMacNotifier>(sp => new FallbackNotifier(
        MacAppNotifier.Create(Path.Combine(configDir, "notifier"), sp.GetRequiredService<ILoggerFactory>().CreateLogger("PhoneBox.Agent.MacAppNotifier")),
        new OsaScriptNotifier()));
    builder.Services.AddSingleton(sp => new NotificationBridge(sp.GetRequiredService<IMacNotifier>(), sp.GetRequiredService<ConfigStore>(),
        sp.GetService<ClipboardBridge>(), () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), sp.GetRequiredService<ILogger<NotificationBridge>>()));
    builder.Services.AddHostedService(sp => sp.GetRequiredService<NotificationBridge>());
}
#endif
#if !WINDOWS
// Linux: the session's display variables, for an agent the user manager started before the desktop session was up
if (OperatingSystem.IsLinux()) builder.Services.AddHostedService<SessionEnvironment>();
// Linux: D-Bus notifications listener (forward system notifications to the panel)
if (OperatingSystem.IsLinux())
{
    // DesktopNotifications is created by ComputerNotifications to avoid circular dependency
    builder.Services.AddSingleton<ComputerNotifications>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ComputerNotifications>());
}
#endif
builder.Services.AddSingleton<CommandRunner>();
builder.Services.AddSingleton<ApprovalStore>();
builder.Services.AddSingleton<HomeAssistant>();
builder.Services.AddSingleton<AppConsole>();
builder.Services.AddSingleton<Dictation>();
builder.Services.AddSingleton<SpectrumAnalyzer>();
AddMonitor<SystemMonitor>(builder.Services);
AddMonitor<MediaMonitor>(builder.Services);
AddMonitor<LlamaSwapMonitor>(builder.Services);
AddMonitor<ProcessMonitor>(builder.Services);
AddMonitor<FeedMonitor>(builder.Services);
builder.Services.AddSingleton<PhotoFrame>();
builder.Services.AddSingleton<CameraFeeds>();
AddMonitor<GitHubMonitor>(builder.Services);
AddMonitor<PingMonitor>(builder.Services);
AddMonitor<ClipboardHistory>(builder.Services);
builder.Services.AddSingleton<AdbAutoConnect>();
AddMonitor<AdbReverse>(builder.Services);
AddMonitor<SessionLockMonitor>(builder.Services);
AddMonitor<UpdateService>(builder.Services);
AddMonitor<PrivacyMonitor>(builder.Services);
AddMonitor<CalendarMonitor>(builder.Services);
AddMonitor<DockerMonitor>(builder.Services);
AddMonitor<ObsMonitor>(builder.Services);
AddMonitor<DiscordMonitor>(builder.Services);
AddMonitor<SteamMonitor>(builder.Services);
AddMonitor<SlackMonitor>(builder.Services);
AddMonitor<MqttConnection>(builder.Services);
AddMonitor<KlipperMonitor>(builder.Services);
AddMonitor<GitHubStars>(builder.Services);
AddMonitor<BambuMonitor>(builder.Services);
builder.Services.AddSingleton<BambuCamera>();
AddMonitor<OctoPrintMonitor>(builder.Services);
AddMonitor<WebsiteMonitor>(builder.Services);
AddMonitor<TrelloMonitor>(builder.Services);
AddMonitor<GiteaMonitor>(builder.Services);
AddMonitor<MailMonitor>(builder.Services);
AddMonitor<ComputerTime>(builder.Services);
builder.Services.AddSingleton<SteamLibrary>();
// covers from the Steam store for the games found outside Steam: asked only while a widget's option is on (checked per request)
builder.Services.AddSingleton(sp => new GameCovers(sp.GetRequiredService<ILogger<GameCovers>>(),
    wanted: () => GameCovers.WantedBy(sp.GetRequiredService<ConfigStore>().Get())));
builder.Services.AddSingleton<OtherGames>();
builder.Services.AddSingleton(sp => new LyricsService(sp.GetRequiredService<ConfigStore>(), sp.GetRequiredService<ILogger<LyricsService>>()) { RequireOptionalInternetSwitch = true });
AddMonitor<BatteryMonitor>(builder.Services);
AddMonitor<RuleEngine>(builder.Services);
AddMonitor<ChargeGuard>(builder.Services);
// the phone's microphone into a virtual cable (off by default)
AddMonitor<PhoneMic>(builder.Services);
builder.Services.AddHostedService<Tray>();
// #1008: names a background service that failed and stopped the host, for the exit code below
builder.Services.AddSingleton(sp => new HostFailure(() => sp.GetServices<IHostedService>(), sp.GetRequiredService<ILogger<HostFailure>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<HostFailure>());

var app = builder.Build();

// Spectrum bars in Now playing mode follow the shown player's own sound (ControlDeck maps it to its processes or, on Linux, its streams)
{
    var spectrumDeck = app.Services.GetRequiredService<ControlDeck>();
    var spectrumMedia = app.Services.GetRequiredService<MediaMonitor>();
    var spectrum = app.Services.GetRequiredService<SpectrumAnalyzer>();
    spectrum.PlayerPids = () => spectrumDeck.ShownPlayerPids(spectrumMedia.Peek());
    // Linux reads the player's own stream (its sink input) instead of a process. Snapshot, not Peek: on a page with only
    // the bars nothing else asks for /api/media, and the Linux reader would stay at its idle interval and miss a start
    spectrum.PlayerStreams = () => spectrumDeck.ShownPlayerStreams(spectrumMedia.Snapshot());
}
// #710: a local port another program holds, or one Windows reserves, stopped the agent as it started, silently, and the
// background services' cancellations buried the reason in the log. Checked before anything starts, so the reason is the only line.
var portProblem = Lan.PortProblem(Port, IPAddress.Loopback);
if (portProblem is "in-use" or "reserved")
{
    var program = ListeningPorts.ProgramOn(IPAddress.Loopback, Port);
    // access denied with no listener: a range Windows keeps for itself (with one: a program holding the port exclusively)
    var reserved = portProblem == "reserved" && program is null;
    if (reserved)
        app.Logger.LogCritical("PhoneBox can't start: port {Port} is reserved by the system{Hint}", Port, OperatingSystem.IsWindows()
            ? "; `netsh interface ipv4 show excludedportrange protocol=tcp` lists the ports Windows reserves, and restarting the computer usually frees it" : "");
    else
        app.Logger.LogCritical("PhoneBox can't start: port {Port} is used by {Program}. Close that program and start PhoneBox again",
            Port, program ?? "another program");
    Tray.ShowPortProblem(configStore, Port, program, reserved);
    // Started by hand: the message says it, and the agent stops. Under systemd or launchd it is meant to come up by itself
    // once the port is free (a program that holds it for a while at boot): it waits here, checking every five seconds,
    // instead of exiting into a restart loop that would show the message again each time (or, with a clean exit, of
    // staying down for good).
    if (!Lan.RunsUnderSupervisor()) return;
    while (Lan.PortProblem(Port, IPAddress.Loopback) is "in-use" or "reserved") Thread.Sleep(5000);
    app.Logger.LogInformation("port {Port} is free again: starting", Port);
}
{
    // the phone acts on it through a shortcut command and reads it in /api/state (see PhoneDevices)
    PhoneDevices.Mic = app.Services.GetRequiredService<PhoneMic>();
}

var adbReverse = app.Services.GetRequiredService<AdbReverse>();
Shortcuts.OnLocked = cfgNow =>
{
    if (cfgNow.Display.LockPhoneWithShortcut)
    {
        _ = Task.Run(() => adbReverse.SleepPhonesAsync());
    }
};

ControlDeck.MapState(app);
ControlDeck.MapLevels(app);
app.Services.GetRequiredService<ControlDeck>().RestoreEqualizer();
app.MapPost("/api/controls/command/{kind}", async (string kind, string? id, string? op, bool? arm, int? value, bool? muted,
    string? lease, HttpContext ctx, ConfigStore cfg, ControlDeck deck, CancellationToken ct) =>
{
    var normKind = (kind ?? "").Trim().ToLowerInvariant();
    var (ip, device, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
    if (mismatch)
    {
        var currentCfg = cfg.Get();
        var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
        var evtType = normKind is "power" or "power-arm" ? SecurityRejectionLog.QuickActionRejected : SecurityRejectionLog.CustomCommandRejected;
        secLog.Record(id ?? normKind, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, device, currentCfg, evtType);
        string? newChallenge = null;
        if (normKind == "power" && currentCfg.Controls.AllowPower && id is "sleep" or "restart" or "shutdown" or "hibernate")
        {
            var conf = ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
            newChallenge = conf.Arm(UserCommandGate.FormatLeaseTarget("power", id), device);
        }
        return Results.Json(new DeckResult(
            Ok: false,
            Error: Shortcuts.ConfirmationRequiredMessage,
            Lease: newChallenge,
            Reason: SecurityRejectionLog.InvalidOrExpiredConfirmation,
            ConfirmationRequired: true,
            ConfirmRequired: true,
            Challenge: newChallenge,
            ActionId: id,
            TargetId: id,
            TtlMs: ActionConfirmations.DefaultTtlMs,
            ExpiresInSeconds: (int)(ActionConfirmations.DefaultTtlMs / 1000)), statusCode: StatusCodes.Status428PreconditionRequired);
    }
    var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
    var effectiveOp = arm == true ? "arm" : op;
    var res = await deck.Act(normKind, id, effectiveOp, value, muted, leaseToken, ct, device, origin: "phone");
    if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
        return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
    if (!res.Ok && res.Reason is SecurityRejectionLog.AutomatedTriggerBlocked or SecurityRejectionLog.UnauthorizedCustomCommand)
        return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
    if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
        || res.Error == Shortcuts.ConfirmationRequiredMessage))
        return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
    return Results.Json(res);
});
app.MapPost("/api/controls/task/{id}", async (string id, string? op, bool? arm, string? lease, HttpContext ctx, ConfigStore cfg, ControlDeck deck, CancellationToken ct) =>
{
    var (ip, device, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
    var currentCfg = cfg.Get();
    if (mismatch)
    {
        var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
        secLog.Record(id, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, device, currentCfg, SecurityRejectionLog.CustomCommandRejected);
        return Results.Json(new DeckResult(false, Shortcuts.ConfirmationRequiredMessage, Reason: SecurityRejectionLog.InvalidOrExpiredConfirmation), statusCode: StatusCodes.Status428PreconditionRequired);
    }
    var matchedTask = currentCfg.Controls.Actions.FirstOrDefault(a => a.Id == id);
    var matchedKind = (matchedTask?.Kind ?? "").Trim().ToLowerInvariant();
    if (matchedTask is null || matchedKind is not ("task" or "server"))
    {
        var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
        var isPowerKind = matchedKind is "power" or "power-arm";
        var reason = isPowerKind ? SecurityRejectionLog.UnauthorizedCustomCommand : SecurityRejectionLog.UnknownAction;
        var evtType = isPowerKind ? SecurityRejectionLog.QuickActionRejected : SecurityRejectionLog.CustomCommandRejected;
        var errorMsg = isPowerKind
            ? "Power controls are only available through the dedicated power control endpoints"
            : "Choose a configured control in desktop settings";
        secLog.Record(id, reason, ip, device, currentCfg, evtType);
        return Results.Json(new DeckResult(false, errorMsg, Reason: reason),
            statusCode: isPowerKind ? StatusCodes.Status403Forbidden : StatusCodes.Status404NotFound);
    }
    var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
    var effectiveOp = arm == true ? "arm" : op;
    var res = await deck.Act("action", id, effectiveOp, null, null, leaseToken, ct, device, origin: "phone");
    if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
        return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
    if (!res.Ok && res.Reason is SecurityRejectionLog.AutomatedTriggerBlocked or SecurityRejectionLog.UnauthorizedCustomCommand)
        return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
    if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
        || res.Error == Shortcuts.ConfirmationRequiredMessage))
        return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
    return Results.Json(res);
});
app.MapGet("/api/controls/listen", async (HttpRequest req, HttpResponse response, string? widget, ControlDeck deck, CancellationToken ct) =>
    await deck.Listen(req.Headers["X-PhoneBox-Device"].ToString(), widget, response, ct));
app.MapPost("/api/controls/capture", (ControlDeck deck) => Results.Json(deck.CaptureProfile()));
app.MapGet("/api/controls/task-output/{id}", (string id, ConfigStore cfg, ControlDeck deck) =>
    cfg.Get().Controls.Actions.Any(a => a.Id == id && a.Kind is "task" or "server")
        ? Results.Text(deck.TaskOutput(id), "text/plain")
        : Results.NotFound(new { error = "Task not found", reason = SecurityRejectionLog.UnknownAction }));
app.MapGet("/api/controls/radio-logo", async (string? id, ControlDeck deck, HttpContext ctx, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(id)) return Results.NotFound();
    var logo = await deck.RadioLogoAsync(id, ct);
    if (logo is null) return Results.NotFound();
    ctx.Response.Headers.CacheControl = logo.Value.IsFallback ? "no-store" : "public, max-age=3600";
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'";
    return Results.Bytes(logo.Value.Bytes, logo.Value.Mime);
});
app.MapGet("/api/controls/spotify/state", async (SpotifyControl spotify, CancellationToken ct) => Results.Json(await spotify.Snapshot(ct)));
app.MapGet("/api/controls/spotify/library", async (string? view, string? id, int? page, SpotifyControl spotify, CancellationToken ct) =>
    Results.Json(await spotify.Library(view, id, page ?? 0, ct)));
app.MapPost("/api/controls/spotify/action/{action}", async (string action, string? id, string? playlist, SpotifyControl spotify, ControlDeck deck, CancellationToken ct) =>
{
    var focus = action is "play-queued" or "playlist" or "play-playlist" or "play-track" or "play" or "next" or "prev";
    // pause waits behind a play that's still running, so the last tap wins; it doesn't stop the radios
    var res = focus || action == "pause"
        ? await deck.RunWithMediaFocusAsync(async token =>
        {
            var result = await spotify.Act(action, id, token, playlist);
            if (result.Ok && focus) deck.StopAllRadios();
            return result;
        }, ct)
        : await spotify.Act(action, id, ct);
    return Results.Json(res);
});
app.MapGet("/api/controls/plex/state", async (PlexControl plex, CancellationToken ct) => Results.Json(await plex.Snapshot(ct)));
app.MapPost("/api/controls/plex/action/{action}", async (string action, string? id, PlexControl plex, ControlDeck deck, CancellationToken ct) =>
{
    var res = action is "play-queued" or "playlist"
        ? await deck.RunWithMediaFocusAsync(async token =>
        {
            var result = await plex.Act(action, id, token);
            if (result.Ok) deck.StopAllRadios();
            return result;
        }, ct)
        : await plex.Act(action, id, ct);
    return Results.Json(res);
});
// settings page only (not in Lan.AllowedOverLan, not gated): Check connection and the playlist picker
app.MapGet("/api/controls/plex/check", async (PlexControl plex, CancellationToken ct) => Results.Json(await plex.Check(ct)));
app.MapGet("/api/controls/plex/playlists", async (PlexControl plex, CancellationToken ct) => Results.Json(await plex.Playlists(ct)));
app.MapGet("/api/controls/spotify/connect", (SpotifyControl spotify) =>
{ try { return Results.Json(new { url = spotify.Begin(), redirectUri = spotify.RedirectUri }); } catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); } });
app.MapPost("/api/controls/spotify/disconnect", async (SpotifyControl spotify, CancellationToken ct) => { await spotify.Disconnect(ct); return Results.Ok(); });
app.MapGet("/api/controls/spotify/callback", async (string? state, string? code, SpotifyControl spotify, CancellationToken ct) =>
{
    try { return state is not null && code is not null && await spotify.Complete(state, code, ct)
        ? Results.Text("Spotify connected. Return to PhoneBox settings; this tab can be closed.", "text/plain")
        : Results.BadRequest("Spotify sign-in expired or was refused. Start again from desktop settings."); }
    catch { return Results.BadRequest("Spotify sign-in failed. Start again from desktop settings."); }
});
app.MapGet("/api/controls/obs", async (ObsMonitor obs, CancellationToken ct) => Results.Json(await obs.DeckSnapshot(ct)));
app.MapPost("/api/controls/obs/{action}", async (string action, string? id, int? value, bool? enabled, ObsMonitor obs, CancellationToken ct) =>
    Results.Json(await obs.DeckAct(action, id, value, enabled, ct)));
app.MapGet("/api/controls/radio-directory/countries", async (ConfigStore cfg, CancellationToken ct) =>
{
    try { return Results.Json(new { countries = await RadioBrowserDirectory.GetCountriesIfAllowedAsync(cfg.Get(), ct) }); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception ex) { return Results.Json(new { ok = false, error = ex is RadioDirectoryUnavailableException ? ex.Message : "Radio directory is temporarily unavailable." }, statusCode: StatusCodes.Status502BadGateway); }
});
app.MapGet("/api/controls/radio-directory/stations", async (string? country, int? limit, ConfigStore cfg, CancellationToken ct) =>
{
    try { return Results.Json(new { stations = await RadioBrowserDirectory.GetStationsByCountryIfAllowedAsync(cfg.Get(), country ?? "", limit ?? 40, ct) }); }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
    catch (Exception ex) { return Results.Json(new { ok = false, error = ex is RadioDirectoryUnavailableException ? ex.Message : "Radio directory is temporarily unavailable." }, statusCode: StatusCodes.Status502BadGateway); }
});
app.MapPost("/api/controls/radio-directory/check", async (HttpRequest req, ConfigStore cfg, CancellationToken ct) =>
{
    var body = await req.ReadFromJsonAsync<RadioCheckRequest>(new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
    var results = await RadioBrowserDirectory.CheckStreamsIfAllowedAsync(cfg.Get(), body?.Stations ?? [], ct);
    return Results.Json(new { results });
});

// The panel in a desktop browser (the layout editor's live preview, /panel/) calls the API as /agent/api/..., the same
// path the phone uses; on the local port that is simply /api/... Routing runs after this, so it sees the new path.
// The browser panel (#41) runs the same panel on the Wi-Fi port, so there too while it is on; the gate then checks the
// rewritten path against the browser's own list (BrowserPanel.AllowedForBrowser).
app.Use((ctx, next) =>
{
    var browserPort = activeLanPort is { } wifi && ctx.Connection.LocalPort == wifi && configStore.Get().Lan.BrowserPanel;
    if ((ctx.Connection.LocalPort == Port || browserPort) && ctx.Request.Path.StartsWithSegments("/agent/api", out var rest))
        ctx.Request.Path = "/api" + rest;
    return next(ctx);
});

// How long each kind of request takes (GET /api/latency, local only), and a log line for the slow ones: tells a slow
// control action (osascript on a busy computer...) from a slow phone or network. The live stream is long by design.
var timings = new RequestTimings();
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/api/stream") || ctx.Request.Path == "/api/bridge/stream") { await next(ctx); return; }
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    try { await next(ctx); }
    finally
    {
        var ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // only a request that matched an endpoint (routing has run by now), so unknown paths cannot add rows
        if (RequestTimings.RouteOf(ctx.GetEndpoint(), ctx.Request.Method) is { } route)
        {
            timings.Add(route, ms);
            if (ms >= RequestTimings.SlowMs && ctx.Request.Method != "GET") app.Logger.LogInformation("slow request: {Route} took {Ms} ms", route, ms);
        }
    }
});
app.MapGet("/api/latency", () => Results.Json(timings.Summary()));

// Security: who may reach what, by the port a request came in on (local, the phone's USB tunnel, the optional Wi-Fi
// port). See RequestGate.
// The browser panel's paired browsers (browsers.json, see BrowserPanel.cs) and the names a browser may use for this
// computer, read again every 30 seconds (listing the network adapters on every request would be slow).
var browserSessions = new BrowserSessions(Path.Combine(configDir, "browsers.json"), app.Logger);
var browserCodes = PairingCodes.ForBrowsers();
Tuple<long, IReadOnlySet<string>, LanConfig>? browserHosts = null;
IReadOnlySet<string> BrowserOwnHosts()
{
    var lan = configStore.Get().Lan;
    var cached = Volatile.Read(ref browserHosts);
    var now = Environment.TickCount64;
    if (cached is not null && cached.Item3 == lan && now - cached.Item1 < 30_000) return cached.Item2;
    var hosts = BrowserPanel.OwnHosts(lan, Lan.Addresses(lan.ExtraHosts));
    Volatile.Write(ref browserHosts, Tuple.Create(now, (IReadOnlySet<string>)hosts, lan));
    return hosts;
}
var gate = new RequestGate(Port, SameOrigins, usb, activeLanPort, configStore,
    ctx => ctx.Request.Method == "GET" && ctx.Request.Path == "/api/controls/spotify/callback"
        && app.Services.GetRequiredService<SpotifyControl>().HasPendingState(ctx.Request.Query["state"]),
    app.Logger, browserSessions, BrowserOwnHosts);
app.UseWebSockets();
app.UseRouting();
app.Use(gate.InvokeAsync);
app.Use(async (ctx, next) =>
{
    var rawTarget = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()?.RawTarget ?? ctx.Request.Path.Value ?? "";
    if (ctx.Request.Path.StartsWithSegments("/api/run", out var runRest))
    {
        var rawId = runRest.Value is { Length: > 1 } ? runRest.Value[1..] : "";
        if (rawTarget.Contains("%00", StringComparison.OrdinalIgnoreCase) || IsInvalidActionId(rawId))
        {
            var (ip, device) = SecurityRejectionLog.CallerOf(ctx);
            var currentCfg = configStore.Get();
            var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
            secLog.Record(rawId, SecurityRejectionLog.InvalidActionId, ip, device, currentCfg, SecurityRejectionLog.QuickActionRejected);
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ctx.Response.WriteAsJsonAsync(new { error = "Invalid shortcut identifier.", reason = SecurityRejectionLog.InvalidActionId });
            return;
        }
    }
    else if (ctx.Request.Path.StartsWithSegments("/api/procs/kill") || ctx.Request.Path.StartsWithSegments("/api/kill"))
    {
        if (rawTarget.Contains("%00", StringComparison.OrdinalIgnoreCase))
        {
            var (ip, device) = SecurityRejectionLog.CallerOf(ctx);
            var currentCfg = configStore.Get();
            var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
            secLog.Record("proc:invalid", SecurityRejectionLog.InvalidActionId, ip, device, currentCfg, SecurityRejectionLog.ProcessKillRejected);
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ctx.Response.WriteAsJsonAsync(new { error = "Invalid process identifier.", reason = SecurityRejectionLog.InvalidActionId });
            return;
        }
    }
    await next();
});

app.Map("/api/trackpad", (HttpContext ctx, IHostApplicationLifetime life) =>
{
    var (port, https, method, path, origin, auth, deviceId) = (
        ctx.Connection.LocalPort, ctx.Request.IsHttps, ctx.Request.Method, ctx.Request.Path,
        ctx.Request.Headers.Origin.ToString(), ctx.Request.Headers.Authorization.ToString(),
        ctx.Request.Headers["X-PhoneBox-Device"].ToString());
    bool StillAuthorized() => port == Port || gate.PhoneAllowed(port, https, method, path, origin, auth, deviceId);
    return TrackpadHandler.HandleEndpoint(ctx, StillAuthorized, life.ApplicationStopping);
});

// ---------------------------------------------------------------- Wi-Fi pairing (local / USB only)
// The phone calls this through the USB tunnel and stores everything it needs to connect over Wi-Fi.
app.MapGet("/api/pair", (HttpRequest req, ConfigStore cfg) => PairData(req, cfg, gate, usb.Port, lanCert, lanCfg.Port));

// The MAC addresses of this computer's LAN adapters: the phone keeps them to wake this PC while the agent is not running.
app.MapGet("/api/wake/macs", () => Results.Json(new { macs = WakeOnLan.LocalMacs() }));

// Pairing without USB (see PairingCodes). Start and cancel are local only (settings page); the phone claims over Wi-Fi.
app.MapPost("/api/pair/start", (ConfigStore cfg, PairingCodes codes) =>
{
    var lan = cfg.Get().Lan;
    if (!lan.Enabled || lanCert is null)
        return Results.Json(new { enabled = false, configured = lan.Enabled });
    var (code, expiresAt, attempt) = codes.Start(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    var manualCode = codes.ManualCode ?? "";
    var hosts = Lan.Addresses(lan.ExtraHosts);
    var fingerprint = Lan.Fingerprint(lanCert);
    var link = PairingCodes.Link(Environment.MachineName, fingerprint, lanCfg.Port, hosts, code);
    var apk = PairingCodes.ReleasesUrl;
    return Results.Json(new
    {
        enabled = true,
        pc = Environment.MachineName,
        hosts,
        port = lanCfg.Port,
        expiresAt,
        claims = codes.Claims,
        attempt,
        manualCode,
        displayManualCode = PairingCodes.FormatManualCode(manualCode),
        check = PairingCodes.Check(fingerprint),
        link,
        qr = PairingCodes.Svg(link),
        app = apk,
        appQr = PairingCodes.Svg(apk),
        apkNote = "No public releases are published yet; download the test APK from the GitHub Actions CI artifacts.",
    });
});
app.MapPost("/api/pair/cancel", (long attempt, PairingCodes codes) => { codes.Cancel(attempt); return Results.Ok(); });
app.MapGet("/api/pair/status", (ConfigStore cfg, PairingCodes codes) =>
{
    var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    var lan = cfg.Get().Lan;
    var manualCode = codes.ManualCode;
    return Results.Json(new
    {
        claims = codes.Claims,
        qrClaims = codes.QrClaims,
        manualClaims = codes.ManualClaims,
        lastClaimMethod = codes.LastClaimMethod,
        manualCode,
        displayManualCode = PairingCodes.FormatManualCode(manualCode),
        sasCode = codes.PendingSasCode,
        fingerprint = lanCert is null ? null : Lan.Fingerprint(lanCert),
        expiresAt = codes.ExpiresAt,
        lockedOut = codes.IsLockedOut(nowMs),
        hosts = Lan.Addresses(lan.ExtraHosts),
        port = lanCfg.Port,
    });
});
app.MapPost("/api/pair/claim", (HttpRequest req, ConfigStore cfg, PairingCodes codes) =>
    ClaimPairingAsync(req, cfg, codes, lanCert, lanCfg.Port, app.Logger, mode: "qr"));
app.MapPost("/api/pair/exchange", (HttpRequest req, ConfigStore cfg, PairingCodes codes) =>
    ClaimPairingAsync(req, cfg, codes, lanCert, lanCfg.Port, app.Logger, mode: "exchange"));
app.MapPost("/api/pair/manual", (HttpRequest req, ConfigStore cfg, PairingCodes codes) =>
    ClaimPairingAsync(req, cfg, codes, lanCert, lanCfg.Port, app.Logger, mode: "exchange"));
app.MapPost("/api/pair/confirm", (HttpRequest req, ConfigStore cfg, PairingCodes codes) =>
    ClaimPairingAsync(req, cfg, codes, lanCert, lanCfg.Port, app.Logger, mode: "confirm"));

// ---------------------------------------------------------------- browser panel (#41, see BrowserPanel.cs)
// Settings › Wi-Fi & Tailscale › Add a browser: a short one-time code and the addresses to open (local only: not on any
// phone list). The browser trades the code for its own key in a cookie at POST /api/pair/browser on the Wi-Fi port.
app.MapPost("/api/browsers/start", (ConfigStore cfg) =>
{
    var lan = cfg.Get().Lan;
    if (!lan.Enabled || lanCert is null || !lan.BrowserPanel)
        return Results.Json(new { enabled = false, wifi = lan.Enabled && lanCert is not null, panel = lan.BrowserPanel });
    var (code, expiresAt, attempt) = browserCodes.Start(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    var urls = BrowserPanel.Urls(BrowserPanel.NormalizeHosts(lan.BrowserHosts).Concat(Lan.Addresses(lan.ExtraHosts)).Distinct(), lanCfg.Port);
    return Results.Json(new
    {
        enabled = true,
        code = BrowserPanel.DisplayCode(code),
        expiresAt,
        attempt,
        claims = browserCodes.Claims,
        urls,
        qr = urls.Count > 0 ? PairingCodes.Svg(urls[0]) : null,
        check = PairingCodes.Check(Lan.Fingerprint(lanCert)),
    });
});
app.MapPost("/api/browsers/cancel", (long attempt) => { browserCodes.Cancel(attempt); return Results.Ok(); });
app.MapGet("/api/browsers", () => Results.Json(new { claims = browserCodes.Claims, browsers = browserSessions.List() }));
app.MapPost("/api/browsers/{id}/revoke", (string id) =>
{
    if (!browserSessions.Revoke(id)) return Results.NotFound();
    app.Logger.LogInformation("browser panel: browser {Id} unpaired", id);
    return Results.Ok();
});
// The browser's claim (Wi-Fi port, no key: the gate let it through for this path only, same origin, 1 KB body).
app.MapPost(BrowserPanel.ClaimPath, (HttpRequest req, HttpResponse res, ConfigStore cfg) =>
    BrowserPanel.ClaimAsync(req, res, cfg, browserCodes, browserSessions, activeLanPort, app.Logger));
// The panel asks this first: 401 (from the gate) shows its pairing screen. On the local port (the live preview) it is
// simply there.
app.MapGet(BrowserPanel.SessionPath, () => Results.Json(new { ok = true }));

app.MapGet("/api/lan", (ConfigStore cfg) => Results.Json(new
{
    configured = cfg.Get().Lan.Enabled,
    active = lanCert is not null,
    port = lanCfg.Port,
    // with a port that could not be opened, only a new port (or turning Wi-Fi on again later) needs a restart
    restartNeeded = lanPortProblem is not null
        ? cfg.Get().Lan.Enabled && cfg.Get().Lan.Port != lanCfg.Port
        : cfg.Get().Lan.Enabled != (lanCert is not null) || (lanCert is not null && cfg.Get().Lan.Port != lanCfg.Port),
    portProblem = lanPortProblem,
    hosts = Lan.Addresses(cfg.Get().Lan.ExtraHosts),
    fingerprint = lanCert is null ? null : Lan.Fingerprint(lanCert),
    // a new saved local port applies at the next start too (the page then waits for it there); a development agent
    // keeps its --port
    localPortRestart = endpoint.FromArgument || cfg.Get().Port == Port ? (int?)null : cfg.Get().Port,
}));

app.MapGet("/api/update", (UpdateService upd, ConfigStore cfg, HttpRequest req) =>
    Results.Json(new { status = upd.Status(!RequestGate.IsIosApp(req.Headers)), auto = cfg.Get().Updates.Auto, installed = UpdateService.CanUpdateAgent }));
// Settings › General: install the phone app on a phone that does not have it yet (local only).
app.MapPost("/api/phone/install", async (UpdateService upd) =>
    await upd.InstallAppAsync() is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));
// Settings › Phone connection › Wi-Fi ADB: pair with Wireless debugging and connect adb to it (local only, like the routes
// around it: not on the phone's allow-lists)
WifiAdb.Map(app);
app.MapPost("/api/update/check", async (UpdateService upd) => { await upd.CheckAsync(); return Results.Json(upd.Status()); });
// Settings › Updates › See changelog (local only, like the other update routes: not on the phone's allow-lists)
app.MapGet("/api/update/changelog", async (UpdateService upd, HttpRequest req, CancellationToken ct) =>
    await upd.ChangelogAsync(!RequestGate.IsIosApp(req.Headers), ct) is { } changelog
        ? Results.Json(changelog)
        : Results.Json(new { error = "Could not read the release notes from GitHub." }, statusCode: StatusCodes.Status502BadGateway));
app.MapPost("/api/update/apply", (UpdateService upd) => { _ = Task.Run(() => upd.ApplyAsync()); return Results.Accepted(); });
// The phone app updating itself over the paired link (#1274); see UpdateService.PhoneApkResult.
app.MapGet("/api/app/apk", (HttpRequest req, UpdateService upd) => UpdateService.PhoneApkResult(req, upd));

app.MapPost("/api/restart", (IHostApplicationLifetime life) =>
{
    AppRestart.Requested = true;
    life.StopApplication();
    return Results.Ok();
});

// ---------------------------------------------------------------- settings UI (browser)
app.MapGet("/", () =>
{
    using var s = AppPaths.Resource("settings.html")!;
    using var r = new StreamReader(s);
    return Results.Content(r.ReadToEnd(), "text/html; charset=utf-8");
});
// The phone's panel (embedded at build time) for the live preview in the layout editor, and for the browser panel on the
// Wi-Fi port while it is on (#41; the gate serves these files there without a session, see BrowserPanel).
app.MapGet("/panel/{*file}", (string? file, HttpRequest req) =>
{
    if (string.IsNullOrEmpty(file) && !req.Path.Value!.EndsWith('/')) return Results.Redirect("/panel/" + req.QueryString);
    file = string.IsNullOrEmpty(file) ? "index.html" : file;
    // index.html, main.js, style.css…, the widget modules in widgets/ and the font files in fonts/ (PanelFiles)
    if (PanelFiles.ContentType(file) is not { } type) return Results.NotFound();
    return AppPaths.Resource("www/" + file) is { } s ? Results.Stream(s, type) : Results.NotFound();
});
// The page that shares a browser tab with a Camera widget (Settings › General › Cameras › Share a tab); local port only
app.MapGet("/cast", (HttpRequest req) =>
{
    if (req.HttpContext.Connection.LocalPort != Port) return Results.NotFound();
    using var s = AppPaths.Resource("cast.html")!;
    using var r = new StreamReader(s);
    return Results.Content(r.ReadToEnd(), "text/html; charset=utf-8");
});
app.MapGet("/favicon.ico", () => AppPaths.Resource("phonebox.ico") is { } s ? Results.Stream(s, "image/x-icon") : Results.NotFound());

// The version lets the settings page save only over what it loaded (X-Config-Version, see ConfigStore.Save).
app.MapGet("/api/settings", (HttpRequest req, ConfigStore cfg, HttpResponse res) =>
{
    var (config, version) = cfg.GetLive();
    var settings = JsonSerializer.SerializeToNode(config, ConfigStore.WriteOpts)!.AsObject();
    // Only a same-origin browser fetch from the desktop settings page gets the keys and tokens (see SettingsSecrets).
    if (!SettingsSecrets.IsSettingsPage(req.HttpContext.Connection.LocalPort == Port, req.Headers)) SettingsSecrets.Redact(settings);
    // the MQTT password is write-only for everyone, the desktop settings page included: it gets "passwordSet" instead
    MqttConfig.Redact(settings);
    SlackConfig.Redact(settings); // the Slack token too: "tokenSet" instead
    KlipperConfig.Redact(settings); // and each Klipper printer's API key: "apiKeySet" instead
    BambuConfig.Redact(settings); // and each Bambu printer's access code: "accessCodeSet" instead
    OctoPrintConfig.Redact(settings); // and each OctoPrint printer's API key: "apiKeySet" instead
    TrelloConfig.Redact(settings); // and the Trello key and token: "keySet" and "tokenSet" instead
    GiteaConfig.Redact(settings); // and the Gitea access token: "tokenSet" instead
    MailConfig.Redact(settings); // and each mail account's password: "passwordSet" instead
    JellyfinConfig.Redact(settings); // and the Jellyfin API key: "apiKeySet" instead
    res.Headers["X-Config-Version"] = version.ToString(CultureInfo.InvariantCulture);
    return Results.Text(settings.ToJsonString(ConfigStore.WriteOpts), "application/json; charset=utf-8");
});

app.MapPut("/api/settings", async (HttpRequest req, ConfigStore cfg, ControlDeck deck, PhotoFrame photos, CameraFeeds cameras, ShortcutIconUploads icons, PagePictures pagePictures, ILogger<Program> log, CancellationToken ct) =>
{
    if (req.ContentType?.StartsWith("application/json") != true) return Results.StatusCode(415);
    using var r = new StreamReader(req.Body);
    long? expected = long.TryParse(req.Headers["X-Config-Version"], out var v) ? v : null; // scripts may leave it out
    var body = await r.ReadToEndAsync();
    AgentConfig? proposed = null;
    try { proposed = JsonSerializer.Deserialize<AgentConfig>(body, ConfigStore.ReadOpts); }
    catch (JsonException) { }
    var current = cfg.GetLive().Config;
    // a bad port would otherwise turn into 8765 without a word, a taken one would stop the agent at its restart, and one
    // equal to the Wi-Fi port would leave Wi-Fi off. The agent's own listeners are not checked: the Wi-Fi port, which the
    // same save may move, is checked against the new local port below
    List<int> ours = [Port, current.Port, usb.Port];
    if (activeLanPort is { } lanPort) ours.Add(lanPort);
    if (AgentEndpoint.SaveError(body, ours, p => Lan.PortProblem(p, IPAddress.Loopback),
            p => ListeningPorts.ProgramOn(IPAddress.Loopback, p)) is { } portError)
        return Results.BadRequest(new { error = portError });
    // both apply at the next start: a save that moves the local port may give its old one to Wi-Fi
    var nextLocalPort = endpoint.PortAfterRestart(body);
    if (LanPortCollidesWithLocal(body, nextLocalPort))
        return Results.BadRequest(new { error = $"Wi-Fi port cannot be the same as the local port ({nextLocalPort})" });
    // /api/settings redacts the keys and tokens for callers that are not the same-origin desktop page.
    // Keep the configured ones if that redacted (or older) client sends them back as missing/null.
    if (SettingsSecrets.Keep(proposed, current, body))
        body = JsonSerializer.Serialize(proposed, ConfigStore.WriteOpts);
    // after the stored keys are back in: a webhook key equal to a Wi-Fi key that was left out counts too
    if (LanKeysShared(body))
        return Results.BadRequest(new { error = "The Wi-Fi key and the webhook key must be different: make a new key for one of them" });
    // the page never has the MQTT password, the Slack token, the Ollama or Jellyfin key or the printers' keys and codes: a save without one keeps it
    // (a printer's or Jellyfin's only for the address it was saved for), an empty one removes it
    if (ConfigStore.KeepWriteOnly(proposed, current))
        body = JsonSerializer.Serialize(proposed, ConfigStore.WriteOpts);
    // a typed site that cannot be used must not be dropped on save: report it while the user can still fix it
    if (WebsiteConfig.Invalid(proposed?.Websites) is { } siteError)
        return Results.BadRequest(new { error = siteError });
    if (JellyfinConfig.Invalid(proposed?.Jellyfin, current.Jellyfin) is { } jellyfinError)
        return Results.BadRequest(new { error = jellyfinError });
    if (proposed?.MediaArtworkOrigin is { } artOrigin && !string.IsNullOrWhiteSpace(artOrigin)
        && ConfigStore.NormalizeMediaArtworkOrigin(artOrigin) is null)
        return Results.BadRequest(new { error = "Enter an HTTP(S) artwork server origin with only a scheme, host and optional port." });
    if (ComputerTimeConfig.Invalid(proposed?.ComputerTime) is { } timeError)
        return Results.BadRequest(new { error = timeError });
    if (proposed?.Steam is { } steam)
    {
        steam.SteamId = string.IsNullOrWhiteSpace(steam.SteamId) ? null : steam.SteamId.Trim();
        if (steam.SteamId is { } profile && (profile.Length != 17 || !profile.All(char.IsAsciiDigit)))
        {
            if (!steam.Enabled || !SteamMonitor.WidgetWanted(proposed))
                return Results.BadRequest(new { error = "Add a Steam widget to an enabled page and enable Steam before saving a profile URL" });
            if (string.IsNullOrWhiteSpace(steam.ApiKey))
                return Results.BadRequest(new { error = "Enter your Steam Web API key before saving a profile URL" });
            try
            {
                steam.SteamId = await SteamMonitor.ResolveAccountId(profile, steam.ApiKey, ct);
                body = JsonSerializer.Serialize(proposed, ConfigStore.WriteOpts);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return Results.BadRequest(new { error = SteamMonitor.Redact(SteamMonitor.UserError(ex), steam.ApiKey) }); }
        }
    }
    string? err;
    long savedVersion;
    lock (IconCommit)
    {
        var pagesBefore = cfg.Get().Pages.Select(p => p.Id).ToList();
        err = cfg.Save(body, expected, out savedVersion);
        // a removed page's picture goes with it, even when a new page in the same save is given its freed id
        if (err is null)
            pagePictures.SettingsSaved(pagesBefore,
                (proposed?.Pages ?? []).Where(p => p is not null).Select(p => ConfigStore.ExplicitPageId(p.Id)).Where(id => id != ""),
                () => cfg.Get().Pages.Select(p => p.Id));
    }
    if (err == ConfigStore.Conflict) return Results.Json(new { error = err }, statusCode: StatusCodes.Status409Conflict);
    if (err is not null) return Results.BadRequest(new { error = err });
    deck.StopDisabledControls();
    photos.SettingsSaved();
    cameras.SettingsSaved();
    deck.ReconcileRadios(waitForGate: true);
    icons.Cleanup(() => cfg.Get().Shortcuts.Select(s => s.Id)); // drop uploads for shortcuts that got deleted
    ShortcutIcons.ClearHasIconCache();
    log.LogInformation("settings saved");
    return Results.Ok(new { version = savedVersion.ToString(CultureInfo.InvariantCulture) });
});

// Narrow write paths for the phone. This one changes only the text of a Note widget (NoteEdit); the two below change
// only a Discord widget's favourites and a Checklist widget's items.
// The text travels in the query string: the Android proxy forwards no request body.
app.MapPost("/api/widget/{pageId}/{widgetId}/note", (string pageId, string widgetId, string? text, string? version, ConfigStore cfg) =>
{
    long? expected = long.TryParse(version, out var v) ? v : null;
    // the same lock as the settings save and the icon commits, so an icon upload can't report a version that
    // already holds a Note edit it never checked
    NoteEdit.Result r;
    lock (IconCommit) r = NoteEdit.Apply(cfg, pageId, widgetId, text, expected);
    return r.Status switch
    {
        200 => Results.Ok(new { version = r.Version }),
        404 => Results.NotFound(new { error = r.Error }),
        409 => Results.Json(new { error = r.Error }, statusCode: StatusCodes.Status409Conflict),
        _ => Results.BadRequest(new { error = r.Error }),
    };
});

// Another narrow write: a Discord widget's favourite servers and voice channels. Only an id the agent itself
// reported, only into that widget's two lists (DiscordFavorites). Query string only, like the note above.
app.MapPost("/api/widget/{pageId}/{widgetId}/discord-favorite", (string pageId, string widgetId, string? kind, string? id, bool? on, string? version, ConfigStore cfg, DiscordMonitor dc) =>
{
    // always over the settings the phone has loaded, never over whatever is current
    if (!long.TryParse(version, out var expected)) return Results.BadRequest(new { error = "version is missing" });
    DiscordFavorites.Result r;
    lock (IconCommit) r = DiscordFavorites.Apply(cfg, pageId, widgetId, kind, id, on ?? true, dc.Knows, expected);
    return r.Status switch
    {
        200 => Results.Ok(new { version = r.Version }),
        404 => Results.NotFound(new { error = r.Error }),
        409 => Results.Json(new { error = r.Error }, statusCode: StatusCodes.Status409Conflict),
        _ => Results.BadRequest(new { error = r.Error }),
    };
});

// The last narrow write: one item of a Checklist widget added, renamed or removed (ChecklistEdit), only into that
// widget's items. Query string only, like the note above; a rename or remove names the item by its index and its text.
app.MapPost("/api/widget/{pageId}/{widgetId}/checklist", (string pageId, string widgetId, string? op, string? index, string? text, string? expect, string? version, ConfigStore cfg) =>
{
    // always over the settings the phone has loaded, never over whatever is current: no version is refused (ChecklistEdit)
    long? expected = long.TryParse(version, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    ChecklistEdit.Result r;
    lock (IconCommit) r = ChecklistEdit.Apply(cfg, pageId, widgetId, op, index, text, expect, expected);
    return r.Status switch
    {
        200 => Results.Ok(new { version = r.Version, items = r.Items }),
        404 => Results.NotFound(new { error = r.Error }),
        409 => Results.Json(new { error = r.Error }, statusCode: StatusCodes.Status409Conflict),
        _ => Results.BadRequest(new { error = r.Error }),
    };
});

app.MapPost("/api/shortcuts/test", async (HttpRequest req, ConfigStore cfg, PushStore push, AudioControl audio, ILogger<Program> log) =>
{
    if (req.ContentType?.StartsWith("application/json") != true) return Results.StatusCode(415);
    var sc = await req.ReadFromJsonAsync<PhoneBox.Agent.Shortcut>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
    if (sc is null || string.IsNullOrWhiteSpace(sc.Cmd)) return Results.BadRequest(new { error = "command is empty" });
    // the same pushed values and audio state as a phone run, so a macro's nested toggles pick the same command
    var err = Shortcuts.Execute(sc, log, cfg.Get(), push: push, audio: audio);
    return err is null ? Results.Ok() : Results.BadRequest(new { error = err });
});

app.MapGet("/api/info", (AdbReverse adb, ConfigStore cfg, SystemMonitor monitor, AdbAutoConnect wifiAdb) => Results.Json(new
{
    version = AppPaths.Version,
    os = AppPaths.Os,
    sensors = new { lhm = monitor.LhmStatus },
    configPath = cfg.Path,
    logPath = AppPaths.LogPath,
    adb = AdbReverse.FindAdb(cfg.Get().AdbPath),
    // USB (adb) or a live stream from the phone in the last few seconds, which covers Wi-Fi / Tailscale too
    connected = ApprovalStore.LinkVia(adb.Connected) is not null,
    via = ApprovalStore.LinkVia(adb.Connected),
    devices = adb.AllDevices,
    unauthorized = adb.Unauthorized,
    // the phones remembered for Wi-Fi ADB, each with how its automatic reconnect is doing
    wifiAdb = wifiAdb.Snapshot(),
    appMissing = adb.MissingApp,
    usbProblem = adb.UsbProblem,
    webviewProblem = WebViewDoctor.DiagnoseRecent(PhoneRegistry.All(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
    // the clipboard bridge is on but macOS gives the agent no text (its paste privacy setting): the card says so
    bridgeRefused = app.Services.GetService<ClipboardBridge>()?.Refused ?? false,
}));

app.MapGet("/api/licenses", () => Results.Json(new
{
    license = AppPaths.ReadLicenseText(),
    notice = AppPaths.ReadNoticeText(),
    thirdParty = AppPaths.ReadThirdPartyNoticesText(),
}));

// Quotes for the Stocks widget: the watchlist comes from Config.Stocks.
app.MapGet("/api/stocks", (StockService stocks, ConfigStore cfg) =>
{
    var current = cfg.Get();
    if (!current.EnableOptionalInternetFeatures || !current.Widgets(enabledPagesOnly: true).Any(w => w.Type == "stocks")) return Results.NotFound();
    var (quotes, updated, error) = stocks.Snapshot();
    return Results.Json(new { quotes, updated, error });
});
// Intraday minute prices for one symbol (the Stocks widget's chart mode).
app.MapGet("/api/stocks/minutes", async (StockService stocks, ConfigStore cfg, string? code) =>
{
    var current = cfg.Get();
    if (!current.EnableOptionalInternetFeatures || !current.Widgets(enabledPagesOnly: true).Any(w => w.Type == "stocks" && w.Str("mode") == "chart")) return Results.NotFound();
    var (points, prev, date, updated, error) = await stocks.MinutesAsync(code ?? "");
    return points is null
        ? Results.Json(new { error = error ?? "no data" }, statusCode: 404)
        : Results.Json(new { points, prevClose = prev, date, updated, error });
});

// Guba (East Money stock forum) latest posts for one stock code, e.g. "002317".
app.MapGet("/api/guba", async (ConfigStore cfg, string? code, int? count) =>
{
    var current = cfg.Get();
    if (!current.EnableOptionalInternetFeatures || code is null || !current.Widgets(enabledPagesOnly: true).Any(w => w.Type == "guba"
        && (w.Str("code") ?? "002317").Trim() == code)) return Results.NotFound();
    var (posts, updated, error) = await GubaFeed.LatestAsync(code, current, count ?? 10);
    return posts is null
        ? Results.Json(new { error = error ?? "no data" }, statusCode: 404)
        : Results.Json(new { posts, updated, error });
});

// Phone mic status for the settings page and scripts (local port only: not a phone path, see Lan.AllowedOverLan).
app.MapGet("/api/phone-mic", (PhoneMic mic) => Results.Json(new { mic = mic.Snapshot() }));
app.MapPost("/api/phone-mic/mute", (bool? muted, PhoneMic mic) =>
{
    if (muted is null) mic.Toggle(); else mic.SetMuted(muted.Value);
    return Results.Json(new { muted = mic.Muted });
});
// Set up: the only way the mic starts (the user presses it in the settings page; local port only).
app.MapPost("/api/phone-mic/setup", async (ConfigStore cfg, CancellationToken ct) =>
{
    if (!OperatingSystem.IsWindows()) return Results.Json(new PhoneDeviceSetup.Result(false, "The phone mic needs Windows."));
    using var http = NetworkGuard.CreateHttpClient(() => NetworkGuard.IsInternetAllowed(cfg.Get()), timeout: TimeSpan.FromMinutes(1));
    var r = await PhoneDeviceSetup.SetupMicAsync(cfg, PhoneDeviceSetup.PlaybackDevices,
        (url, t) => cfg.Get().EnableOptionalInternetFeatures
            ? PhoneDeviceSetup.DownloadAsync(http, url, t)
            : Task.FromException<byte[]>(new InvalidOperationException("Optional internet features are disabled.")),
        ct);
    return Results.Json(r);
});
app.MapPost("/api/phone/open", async (AdbReverse adb) => { await adb.OpenPanelAsync(); return Results.Ok(); });

// Widget types and page templates for the settings page's layout editor.
// Plugins (#40, stage 1; docs/PLUGINS-DESIGN.md): managed from the settings page only. None of these is in
// Lan.AllowedOverLan or the USB link's list, and the filter answers 404 on any other port as well. The bundle route is
// local-only too until the panel uses it.
PluginApi.Map(app, Port);
// read the plugin folders at start, so a plugin changed while the agent was stopped is switched off now
_ = app.Services.GetRequiredService<PluginStore>();

app.MapGet("/api/catalog", () => Results.Text($"{{\"cols\":{Catalog.Cols},\"rows\":{Catalog.Rows},\"maxRows\":{Catalog.MaxRows},\"widgets\":{Catalog.WidgetsJson},\"templates\":{Catalog.TemplatesJson}}}",
    "application/json; charset=utf-8"));

// ---------------------------------------------------------------- webhook API: push data and events into the panel
// POST /api/push/{key}       body: JSON or plain text (or ?value=); optional ?ttl=seconds. Shown by "push" widgets.
// DELETE /api/push/{key}     removes a value; GET /api/push lists them.
// POST /api/notify           {"title","text","level":"info|ok|warn|error","vibrate":true,"sound":true,"page":"<page id>","seconds":5} or plain text
// POST /api/goto/{page}      switches the phone to a page (id, or 1-based number)
// POST /api/goto/next|prev   switches the phone to the next or previous page; the phone resolves it (#616)
// POST /api/refresh          refreshes quotas/GitHub now and makes the phone reload its settings and data; ?reload=1 reloads the whole panel
app.MapGet("/api/push", (PushStore push) => Results.Json(new { version = push.Version, items = push.Snapshot() }));
app.MapGet("/api/push/{key}", (string key, PushStore push) => push.Get(key) is { } item ? Results.Json(item) : Results.NotFound());
app.MapMethods("/api/push/{key}", ["POST", "PUT"], async (string key, int? ttl, HttpRequest req, PushStore push) =>
{
    var (data, error) = await PushStore.ReadBody(req);
    if (error is not null) return Results.BadRequest(new { error });
    error = push.Set(key, data!.Value, ttl);
    return error is null ? Results.Json(new { ok = true, key, version = push.Version }) : Results.BadRequest(new { error });
});
app.MapDelete("/api/push/{key}", (string key, PushStore push) => push.Remove(key) ? Results.Ok() : Results.NotFound());
app.MapDelete("/api/push", (PushStore push) => { push.Clear(); return Results.Ok(); });

app.MapPost("/api/notify", async (HttpRequest req, PushStore push) =>
{
    var (data, error) = await PushStore.ReadBody(req);
    if (error is not null) return Results.BadRequest(new { error });
    var d = data!.Value;
    var payload = d.ValueKind == JsonValueKind.Object ? d : JsonSerializer.SerializeToElement(new { text = d.ToString() });
    if (!payload.TryGetProperty("text", out _) && !payload.TryGetProperty("title", out _)) return Results.BadRequest(new { error = "give a text or a title" });
    // Remove source property to prevent spoofing - source is set by the agent for computer notifications
    payload = PushStore.ScrubSource(payload);
    return Results.Json(push.Emit("notify", payload));
});

// ?countdown=0 switches at once; otherwise the phone counts down like for a rule. ?device=<id>, once per phone, switches
// only those phones (Open on phone in the settings, #1320); without it every phone switches.
app.MapPost("/api/goto/{page}", (string page, int? countdown, HttpRequest req, PushStore push) =>
{
    var count = countdown is { } c ? Math.Clamp(c, 0, 30) : (int?)null;
    var devices = PanelEvent.DeviceIds(req.Query["device"]);
    return Results.Json(push.Emit("goto", devices is null
        ? JsonSerializer.SerializeToElement(new { page, countdown = count })
        : JsonSerializer.SerializeToElement(new { page, countdown = count, devices })));
});

// "next" and "prev" are relative: only the phone knows which page it shows, and it clamps at the edges (#616).
// The payload carries a "step" field, not a "page": a page id called "next" must keep meaning that page.
app.MapPost("/api/goto/next", (PushStore push) => Results.Json(push.Emit("goto", JsonSerializer.SerializeToElement(new { step = "next" }))));
app.MapPost("/api/goto/prev", (PushStore push) => Results.Json(push.Emit("goto", JsonSerializer.SerializeToElement(new { step = "prev" }))));

app.MapPost("/api/refresh", (bool? reload, PushStore push) =>
{
    Wake.Now();
    return Results.Json(push.Emit(reload == true ? "reload" : "refresh"));
});

// ---------------------------------------------------------------- phone panel API
object State(IServiceProvider sp, long? ev, bool includeAndroid = true, string? device = null)
{
    var upd = sp.GetRequiredService<UpdateService>();
    var push = sp.GetRequiredService<PushStore>();
    return new
    {
        update = upd.Status(includeAndroid) is { } u && (u.AppUpdate || u.AgentUpdate) ? new { latest = u.Latest, app = u.AppUpdate, agent = u.AgentUpdate, wifiApk = includeAndroid && upd.WifiApk } : null,
        ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        host = Environment.MachineName,
        os = AppPaths.Os, // the Trackpad's gesture vibration is only for the computers that act on a gesture (macOS)
        cfgVersion = sp.GetRequiredService<ConfigStore>().CachedVersion.ToString(), // from the stat cache: no stat per frame (#1620)
        pushVersion = push.Version,
        evSeq = push.Seq,
        events = ev is { } since ? push.Since(since).Where(e => e.Reaches(device)).ToList() : [],
        pc = sp.GetRequiredService<SystemMonitor>().Read(), // a panel reads it: GPU data is wanted (#1474)
        // the last reading only: a widget that shows the media asks for fresh ones through GET /api/media (#523)
        media = sp.GetRequiredService<ControlDeck>().EffectiveMedia(sp.GetRequiredService<MediaMonitor>().Peek()),
        audio = sp.GetRequiredService<AudioControl>().Snapshot(),
        // the playing app's own volume for Now Playing (null: no mixer session of its own, the row shows `audio`)
        mediaAudio = sp.GetRequiredService<ControlDeck>().MediaAppAudio(sp.GetRequiredService<ControlDeck>().EffectiveMedia(sp.GetRequiredService<MediaMonitor>().Peek())),
        ping = sp.GetRequiredService<PingMonitor>().Snapshot(),
        rules = sp.GetRequiredService<RuleEngine>().Active(),
        rulesPaused = sp.GetRequiredService<RuleEngine>().PausedUntil(),
        privacy = sp.GetRequiredService<PrivacyMonitor>().Snapshot(),
        obs = sp.GetRequiredService<ObsMonitor>().Snapshot() is { Connected: true } o ? new { o.Streaming, o.Recording, o.RecordPaused } : null,
        toggles = Shortcuts.States(sp.GetRequiredService<ConfigStore>().Get(), push, sp.GetRequiredService<AudioControl>()),
        cycles = Shortcuts.CycleStates(sp.GetRequiredService<ConfigStore>().Get()),
        phoneMic = sp.GetRequiredService<PhoneMic>().PhoneState(),
        // Windows "follow the computer lock": while the session is locked, a panel with Standby on lets go of its screen hold
        sessionLocked = WindowsSessionState.Locked,
    };
}

// Upcoming calendar events (Agenda widget); the feed URLs stay here.
app.MapGet("/api/calendar", (CalendarMonitor cal) => Results.Json(cal.Snapshot()));

// Headlines for the Feeds widget; the feed and article addresses stay here, the phone opens an article by its id.
app.MapGet("/api/feeds", (FeedMonitor feeds) =>
{
    var s = feeds.Snapshot();
    return Results.Json(new { s.Items, s.Updated, s.Errors, canOpen = feeds.OpenAllowed() });
});
// Photo frame: ids of the photos in the chosen folder, then one (scaled-down) photo at a time by id.
app.MapGet("/api/photos", (PhotoFrame photos) =>
{
    var (ids, error, scanning) = photos.List();
    return Results.Json(new { ids, error, scanning });
});
app.MapGet("/api/photos/{id}", async (string id, PhotoFrame photos, HttpResponse res, CancellationToken ct) =>
{
    var (bytes, type, error) = await photos.Get(id, ct);
    if (bytes is null) return Results.Json(new { error }, statusCode: 404);
    res.Headers.CacheControl = "private, max-age=86400";
    return Results.File(bytes, type!);
});
// The caption of one photo for the asking widget ("widget=pageId/widgetId"): its file name without folder or extension,
// only while that widget is on an enabled page this phone shows with "Show the file name" on (off by default); null otherwise.
app.MapGet("/api/photos/{id}/name", (string id, string? widget, HttpRequest req, HttpResponse res, PhotoFrame photos) =>
{
    res.Headers.CacheControl = "no-store";
    return Results.Json(new { name = photos.NameOf(id, req.Headers["X-PhoneBox-Device"].ToString(), widget) });
});
// Camera widget: the latest picture of the camera a widget shows, as a JPEG. Pulling a camera starts with these requests
// and stops a few seconds after the last one; without a fresh picture the answer is a state, never an older picture.
// "fresh" is read as text, not bound as a bool: a value the bool binder can't parse ("1") would answer 400 instead
app.MapGet("/api/camera", (string? widget, string? fresh, string? screen, HttpRequest req, HttpResponse res, CameraFeeds cameras) =>
{
    // the screen goes over Wi-Fi only when allowed (#1131): the port says the route, and on the adb tunnel the phone's own
    // key says whether it is on a cable or on Wireless debugging. An iPhone's USB link arrives on the Wi-Fi port
    // (IosUsbBridge), so it counts as Wi-Fi here, the stricter side
    var port = req.HttpContext.Connection.LocalPort;
    var route = CameraFeeds.RouteOf(port, usb.Port, Port, port == usb.Port ? usb.SerialsOf(req.Headers.Authorization) : []);
    // "screen=1": the panel shows the Screen sign over this camera's pictures, so it may be sent the screen (and only then)
    var (status, jpeg, state) = cameras.Frame(req.Headers["X-PhoneBox-Device"].ToString(), widget, fresh is "true" or "1", route, screenSign: screen is "1");
    res.Headers.CacheControl = "no-store";
    res.Headers["X-Content-Type-Options"] = "nosniff";
    if (status == 204) return Results.NoContent(); // no newer picture than the one this widget has
    return jpeg is null ? Results.Json(new { state }, statusCode: status) : Results.Bytes(jpeg, "image/jpeg");
});
// A browser tab shared as a camera: the /cast page on this computer sends its pictures here (a JPEG body), or an empty
// body to ask whether a Camera widget wants that tab now. Local port only (not in Lan.AllowedOverLan): the pictures
// come from this computer's own browser, where the user picked the tab in the browser's own sharing prompt
app.MapPost("/api/camera/tab", async (string? id, HttpRequest req, CameraFeeds cameras, CancellationToken ct) =>
{
    if (req.HttpContext.Connection.LocalPort != Port) return Results.NotFound();
    if (req.ContentLength > CameraFeeds.MaxTabFrame) return Results.StatusCode(413);
    byte[]? jpeg = null;
    if (req.ContentLength is null or > 0)
    {
        using var buf = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int n;
        while ((n = await req.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buf.Length + n > CameraFeeds.MaxTabFrame) return Results.StatusCode(413);
            buf.Write(chunk, 0, n);
        }
        if (buf.Length > 0) jpeg = buf.ToArray();
    }
    var (status, wanted) = cameras.PushTab(id, jpeg);
    return Results.Json(new { wanted }, statusCode: status);
});
// The browser-tab cameras, for a browser extension the user listed in the camera settings (local port only, like the pictures)
app.MapGet("/api/camera/tabs", (HttpRequest req, CameraFeeds cameras) =>
    req.HttpContext.Connection.LocalPort != Port ? Results.NotFound() : Results.Json(cameras.TabSources()));
app.MapPost("/api/feeds/open", (string? id, FeedMonitor feeds) =>
    feeds.Open(id) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));

// Docker / Podman containers (Docker widget); start / stop / restart only if a widget allows it.
app.MapGet("/api/docker", async (DockerMonitor docker, CancellationToken ct) =>
    Results.Json(new { snapshot = await docker.SnapshotAsync(ct), control = docker.ControlAllowed() }));
app.MapPost("/api/docker/{id}/{action}", async (string id, string action, DockerMonitor docker) =>
    await docker.ActAsync(id, action) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));

// Home Assistant (widget): states of the entities the widgets list, and switching those a widget allows.
app.MapGet("/api/ha/states", async (string? ids, HomeAssistant ha) =>
    Results.Json(await ha.StatesAsync((ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))));
app.MapPost("/api/ha/toggle/{id}", async (string id, HomeAssistant ha) =>
    await ha.ToggleAsync(id) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));
// Settings › General › Ping & network: the connected adapters to pick from (local only, not on the Wi-Fi list)
app.MapGet("/api/network/adapters", (ConfigStore cfg) => Results.Json(SystemMonitor.Adapters(cfg.Get().Ping.Adapters)));

// Settings › widget › Home Assistant entities: the picker's list (local only, not on the Wi-Fi allow-list)
app.MapGet("/api/ha/entities", async (HomeAssistant ha) => Results.Json(await ha.ListEntitiesAsync()));
// Settings › widget › Home Assistant dashboard: the dashboards and views to pick from (local only, like the entities)
app.MapGet("/api/ha/dashboards", async (HomeAssistant ha) => Results.Json(await ha.ListDashboardsAsync()));
// Settings › General › Home Assistant › Test (local only)
app.MapPost("/api/ha/test", async (HomeAssistantConfig body, ConfigStore cfg, CancellationToken ct) =>
    !await NetworkGuard.CanConnectAsync(cfg.Get(), body.Url, ct)
        ? Results.Json(new { result = "Optional internet features are disabled for non-local Home Assistant hosts" })
        : Results.Json(new { result = await HomeAssistant.TestAsync(body.Url ?? "", body.Token ?? "") }));

// MQTT (Settings › General › MQTT): the connection's state, and a one-off test with the settings on the page. Both are
// local only (not on the Wi-Fi allow-list in Lan.cs): no phone widget reads the state yet. Neither answers with the broker's
// address, the user name, the password or an error's text, only a fixed kind of error.
app.MapGet("/api/mqtt/status", (MqttConnection mqtt) => Results.Json(mqtt.Status));
// An MQTT widget's action: the id, and for a slider a number; the message itself is set in the settings (MqttActions)
app.MapPost("/api/mqtt/action/{id}", async (string id, string? widget, string? value, HttpRequest req, ConfigStore cfg, PushStore push, MqttConnection mqtt, CancellationToken ct) =>
    await MqttActions.RunAsync(cfg.Get(), req.Headers["X-PhoneBox-Device"].ToString(), widget, id, value, push, mqtt.PublishAsync, ValueRateGate.Shared, ct) is { } refused
        ? Results.Json(new { error = refused.Error, code = refused.Code }, statusCode: refused.Status)
        : Results.Json(new { ok = true }));
// Klipper printers: each printer's name, the connection's state and its last state, for the Klipper printer widget (never
// the address or the API key). The test, which asks the address typed in Settings, stays local.
app.MapGet("/api/klipper", (KlipperMonitor klipper, ConfigStore cfg) =>
{
    var k = cfg.Get().Klipper; // one read: the switch and the printers come from the same save
    return Results.Json(new { enabled = k.Enabled, printers = klipper.Snapshot(k) });
});
// GitHub stars widget: each listed repository's star count and its changes, read from api.github.com only while a widget
// on an enabled page lists it
app.MapGet("/api/github-stars", (GitHubStars stars, ConfigStore cfg) =>
    Results.Json(new { repos = stars.Snapshot(cfg.Get()), at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }));
app.MapPost("/api/klipper/test", async (KlipperPrinter body, ConfigStore cfg, CancellationToken ct) =>
    Results.Json(await KlipperMonitor.TestTypedAsync(body, cfg.Get().Klipper, ct)));
// Bambu Lab printers: each printer's name, the connection's state and its last report, for the Bambu printer widget (never
// the address, the serial number or the access code). The test, which reads the printer's certificate to pin it, stays local.
app.MapGet("/api/bambu", (BambuMonitor bambu, ConfigStore cfg) =>
    Results.Json(new { enabled = cfg.Get().Bambu.Enabled, printers = bambu.Snapshot() }));
app.MapPost("/api/bambu/test", async (BambuPrinter body, ConfigStore cfg, CancellationToken ct) =>
    Results.Json(await BambuMonitor.TestAsync(BambuConfig.ForTest(body, cfg.Get().Bambu), ct)));
// A printer's camera: the latest picture ffmpeg pulls from the printer's own stream on the local network, for the Bambu
// printer widget with its camera option on. Pulling a camera starts with these requests and stops a few seconds after the
// last one; without a fresh picture the answer is a state, never an older picture. The address and the access code stay on
// this computer.
app.MapGet("/api/bambu/camera", (string? widget, string? printer, string? fresh, HttpRequest req, HttpResponse res, BambuCamera cameras) =>
{
    var (status, jpeg, state) = cameras.Frame(req.Headers["X-PhoneBox-Device"].ToString(), widget, printer, fresh is "true" or "1");
    res.Headers.CacheControl = "no-store";
    res.Headers["X-Content-Type-Options"] = "nosniff";
    if (status == 204) return Results.NoContent();
    return jpeg is null ? Results.Json(new { state }, statusCode: status) : Results.Bytes(jpeg, "image/jpeg");
});
// OctoPrint printers: each printer's name, the connection's state and its last state, for the OctoPrint printer widget
// (never the address or the API key). The test, which asks the address typed in Settings, stays local.
app.MapGet("/api/octoprint", (OctoPrintMonitor octo, ConfigStore cfg) =>
{
    var o = cfg.Get().OctoPrint; // one read: the switch and the printers come from the same save
    return Results.Json(new { enabled = o.Enabled, printers = octo.Snapshot(o) });
});
app.MapPost("/api/octoprint/test", async (OctoPrintPrinter body, ConfigStore cfg, CancellationToken ct) =>
    Results.Json(await OctoPrintMonitor.TestTypedAsync(body, cfg.Get().OctoPrint, ct)));
// Website status: each site's id, name and last result, for the Website status widget (never the address, which can carry
// a token). The test, which checks the address typed in Settings, stays local.
app.MapGet("/api/websites", (WebsiteMonitor sites, ConfigStore cfg) =>
{
    var w = cfg.Get().Websites; // one read: the switch and the sites come from the same save
    return Results.Json(new { enabled = w.Enabled, sites = sites.Snapshot(w) });
});
// Task board: the cached Trello cards only (a phone request never calls Trello). The key and token stay on the computer.
app.MapGet("/api/trello", (TrelloMonitor trello, ConfigStore cfg, HttpResponse res) =>
{
    res.Headers.CacheControl = "no-store";
    var current = cfg.Get();
    return Results.Json(new { enabled = current.Trello.Enabled, canOpen = TrelloMonitor.OpenAllowed(current), snapshot = trello.Snapshot() });
});
// Gitea: the cached pull requests only (a phone request never calls Gitea). The address and the token stay on the computer.
app.MapGet("/api/gitea", (GiteaMonitor gitea, ConfigStore cfg, HttpResponse res) =>
{
    res.Headers.CacheControl = "no-store";
    var current = cfg.Get();
    return Results.Json(new { enabled = current.Gitea.Enabled, snapshot = gitea.Snapshot() });
});
// Opens a card on this computer by its id, with the link the agent read for it (only with the asking widget's own option on).
app.MapPost("/api/trello/open", (string? id, string? page, string? widget, TrelloMonitor trello) =>
    trello.Open(id, page, widget) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));
// Mail: each account's name and unread counts, for the Mail widget (never the server, the user name or the password). The
// test, which signs in with the account typed in Settings (or its stored password), stays local.
app.MapGet("/api/mail", (MailMonitor mail, ConfigStore cfg, HttpResponse res) =>
{
    res.Headers.CacheControl = "no-store";
    var m = cfg.Get().Mail; // one read: the switch and the accounts come from the same save
    return Results.Json(new { enabled = m.Enabled, accounts = mail.Snapshot(m) });
});
app.MapPost("/api/mail/test", async (MailAccount body, ConfigStore cfg, CancellationToken ct) =>
{
    var all = cfg.Get();
    var acct = MailConfig.ForTest(body, all.Mail);
    if (acct is not null && !await NetworkGuard.CanConnectAsync(all, acct.Host, ct))
        return Results.Json(new MailTestResult(false, "disabled", []));
    return Results.Json(await MailMonitor.TestAsync(acct, ct));
});
app.MapPost("/api/websites/test", async (WebsiteSite body, ConfigStore cfg, CancellationToken ct) =>
{
    var all = cfg.Get();
    if (!await NetworkGuard.CanConnectAsync(all, body.Url, ct))
        return Results.Json(new WebsiteTestResult(false, null, null, "disabled", null));
    return Results.Json(await WebsiteMonitor.TestAsync(body, ct, all));
});
// Jellyfin widget: titles, progress, who is playing on what, and poster ids; never the address, the key or a user's id.
// The server is asked only while an enabled page shows the widget (JellyfinMonitor). The test, which asks the server typed
// in Settings for its users, stays local.
app.MapGet("/api/jellyfin", async (JellyfinMonitor jellyfin, HttpResponse res, CancellationToken ct) =>
{
    res.Headers.CacheControl = "no-store";
    return Results.Json(await jellyfin.Snapshot(ct));
});
// A poster of an item in the answer above, by its id; any other id is not found, so the phone can't fetch anything else
app.MapGet("/api/jellyfin/poster", async (string? id, JellyfinMonitor jellyfin, HttpResponse res, CancellationToken ct) =>
{
    res.Headers.CacheControl = "no-store";
    return await jellyfin.Poster(id, ct) is { } img ? Results.File(img.Data, img.Type) : Results.NotFound();
});
app.MapPost("/api/jellyfin/test", async (JellyfinConfig body, JellyfinMonitor jellyfin, CancellationToken ct) =>
    Results.Json(await jellyfin.Test(body, ct)));
// Computer time: the totals and top apps one widget shows. The whole list of recorded apps and Clear are for Settings and stay local.
app.MapGet("/api/computer-time", (string? widget, HttpRequest req, ComputerTime time) =>
{
    var (status, body) = time.State(req.Headers["X-PhoneBox-Device"].ToString(), widget);
    return Results.Json(body, statusCode: status);
});
app.MapGet("/api/computer-time/apps", (ComputerTime time) => time.Recorded() is { } apps
    ? Results.Json(new { apps })
    : Results.Json(new { error = "The recorded times can't be read yet" }, statusCode: 503));
app.MapPost("/api/computer-time/clear", (ComputerTime time) => time.Clear()
    ? Results.Json(new { ok = true })
    : Results.Json(new { error = "The recorded times could not be deleted from the disk yet; it tries again" }, statusCode: 503));
app.MapPost("/api/mqtt/test", async (MqttConfig body, ConfigStore cfg, CancellationToken ct) =>
{
    var all = cfg.Get();
    var m = MqttConfig.ForTest(body, all.Mqtt);
    if (MqttConfig.CleanHost(m.Host) is { } cleanHost && !await NetworkGuard.CanConnectAsync(all, cleanHost, ct))
        return Results.Json(new MqttTestResult(false, "disabled"));
    return Results.Json(await MqttConnection.TestAsync(m, ct, all));
});

// Settings › General › Photo frame › Immich › Load albums (local only: not on the Wi-Fi allow-list). The key in the body
// is used for this request only; the saved one stands in when the address is unchanged and the field was left empty.
app.MapPost("/api/immich/albums", async (ImmichAlbumsRequest body, PhotoFrame photos, CancellationToken ct) =>
{
    var (albums, error) = await photos.ImmichAlbums(body.Url, body.Key, ct);
    return albums is null ? Results.Json(new { error }) : Results.Json(new { albums });
});

// Dictation (widget): text the phone recognized, typed into the app in front (only if that widget allows it).
// The text is in the query: the phone's WebView sees no request bodies, so its transport (USB and Wi-Fi) sends POSTs
// without one, like every other panel request. Kestrel's request line (16 KB) bounds it; request URLs aren't logged.
// With key= (and mods=) instead of text=, it presses one key of the widget's key row (Dictation.Keys, Dictation.Mods).
app.MapPost("/api/dictate", async (string? widget, string? text, string? key, string? mods, HttpRequest req, Dictation dictation, CancellationToken ct) =>
{
    var device = req.Headers["X-PhoneBox-Device"].ToString();
    var (status, error) = key is null
        ? await dictation.TypeAsync(device, widget, text, ct)
        : await dictation.PressAsync(device, widget, key, mods, ct);
    return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: status);
});

// Home Assistant voice conversation (widget): the phone sends recognized text, and the Agent forwards it to this user's
// Home Assistant conversation API while keeping the HA URL and token here. Only bounded spoken reply text is returned.
app.MapPost("/api/conversation/process", async (string? widget, HttpRequest req, HomeAssistant ha, CancellationToken ct) =>
{
    var read = await Program.ReadHomeAssistantVoiceRequestAsync(req, ct);
    if (read.Status == 415) return Results.StatusCode(415);
    if (read.Status == 400) return Results.Json(new { error = "invalid request", errorCode = "invalidRequest" }, statusCode: 400);
    var body = read.Body;
    var device = req.Headers["X-PhoneBox-Device"].ToString();
    var result = await ha.ProcessVoiceAsync(device, widget, body?.Text, ct);
    return result.Error is null
        ? Results.Ok(new { ok = true, reply = result.Reply })
        : Results.Json(new { error = result.Error, errorCode = result.ErrorCode, status = result.Status }, statusCode: result.Status);
});

// App console (widget): the focused app's profile (labels only) and its keys, by profile id and slot.
app.MapGet("/api/console", (string? widget, HttpRequest req, AppConsole console) =>
{
    var (status, body) = console.State(req.Headers["X-PhoneBox-Device"].ToString(), widget);
    return Results.Json(body, statusCode: status);
});
app.MapPost("/api/console/{profile}/{slot}", async (string profile, string slot, string? widget, int? times, HttpRequest req, AppConsole console, CancellationToken ct) =>
{
    var (status, error) = await console.Act(req.Headers["X-PhoneBox-Device"].ToString(), widget, profile, slot, times ?? 1, ct);
    return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: status);
});

// OBS Studio (widget): state, scenes and the widget's buttons (only if a widget allows control).
app.MapGet("/api/obs", (ObsMonitor obs, ConfigStore cfg) => Results.Json(new
{
    enabled = cfg.Get().Obs.Enabled,
    snapshot = obs.Snapshot(),
    control = cfg.Get().Widgets(enabledPagesOnly: true).Any(w => (w.Type == "obs" || w.Type.StartsWith("obs-")) && w.Bool("control") == true),
}));
app.MapPost("/api/obs/{action}", async (string action, string? scene, ObsMonitor obs) =>
    await obs.ActAsync(action, scene) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));
// Settings › General › OBS › Test (local only: deliberately not under /api/obs, which the phone may reach over Wi-Fi)
app.MapPost("/api/obs-test", async (ObsConfig body, ConfigStore cfg, CancellationToken ct) =>
    !await NetworkGuard.CanConnectAsync(cfg.Get(), string.IsNullOrWhiteSpace(body.Url) ? "ws://127.0.0.1:4455" : body.Url, ct)
        ? Results.Json(new { result = "Optional internet features are disabled for non-local OBS hosts" })
        : Results.Json(new { result = await ObsMonitor.TestAsync(body.Url, body.Password, cfg.Get(), ct) }));

// Discord (widget): voice channel, mute / deafen, joinable voice channels, notifications; buttons only if a widget allows control.
app.MapGet("/api/discord", (DiscordMonitor dc, ConfigStore cfg) => Results.Json(new
{
    enabled = cfg.Get().Discord.Enabled,
    snapshot = dc.Snapshot(),
    control = DiscordMonitor.ControlAllowed(cfg.Get()),
    share = DiscordMonitor.ShareWanted(cfg.Get()),
    // the current-channel bar: whether you share (its Live badge and Stop), and whether join and the input mode are
    // allowed beyond its own Control option (mute, deafen and leave only)
    shareState = DiscordMonitor.ShareStateWanted(cfg.Get()),
    joinControl = DiscordMonitor.ControlAllowed(cfg.Get(), "join"),
    widgetControl = DiscordMonitor.WidgetControl(cfg.Get()),
    chatControl = DiscordMonitor.ChatOpenControl(cfg.Get()),
    chat = DiscordMonitor.ChatWanted(cfg.Get()),
    chatTab = DiscordMonitor.ChatTabWanted(cfg.Get()),
    chatUnread = dc.ChatUnread(),
}));
// Screen share (its own switch, off by default): the state, and the running apps (names only) while
// the phone's share view is open. It needs a widget's control (the global switch is not enough). code: what went wrong, for the panel to say in its language.
app.MapGet("/api/discord/share", (bool? apps, DiscordMonitor dc) => Results.Json(dc.Share(apps == true)));
app.MapPost("/api/discord/share/{action}", async (string action, int? pid, DiscordMonitor dc) =>
    await dc.ShareActAsync(action, pid) is { } e ? Results.BadRequest(new { error = e.Error, code = e.Code }) : Results.Ok(new { ok = true }));
// Chat (read-only, Settings › General › Discord › chat, off by default): the chosen channel's last messages, the servers
// or, for the phone's channel picker (?picker=true), no messages but the text channels of ?guild=. Only while the setting
// is on and a Discord widget is on an enabled page; message text comes from memory only.
app.MapGet("/api/discord/chat", async (string? guild, bool? picker, bool? peek, DiscordMonitor dc, CancellationToken ct) =>
    Results.Json(await dc.ChatAsync(guild, picker == true, ct, peek == true)));
app.MapPost("/api/discord/chat/choose", (string? channel, DiscordMonitor dc) =>
    dc.ChatChoose(channel) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));
app.MapPost("/api/discord/chat/open", async (DiscordMonitor dc) =>
    await dc.ChatOpenAsync() is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));
// Soundboard (the Side by side layout's tab): the sounds you can play, read only while you are in a voice channel; a
// sound plays only from that list and with the same Control as mute and deafen. code: why not, for the panel's language.
app.MapGet("/api/discord/sounds", async (DiscordMonitor dc, CancellationToken ct) => Results.Json(await dc.SoundsAsync(ct)));
app.MapPost("/api/discord/sound", async (string? id, string? guild, DiscordMonitor dc) =>
    await dc.PlaySoundAsync(id, guild) is { } e ? Results.BadRequest(new { error = e.Error, code = e.Code }) : Results.Ok(new { ok = true }));
// Ids go in the query string: the Android app lets image requests through by exact path (READ_ONLY_IMAGES).
app.MapGet("/api/discord/img", async (string kind, string id, string hash, DiscordMonitor dc, CancellationToken ct) =>
    await dc.ImageAsync(kind, id, hash, ct) is { } img
        ? Results.File(img.Data, img.Type, lastModified: null, entityTag: null, enableRangeProcessing: false) : Results.NotFound());
// The servers a phone has open in a Discord widget (comma-separated ids the agent listed), renewed while they stay open:
// how many are in their voice channels is read too. Ids only, checked and capped before anything else; read-only and
// bounded, so no Control option; ignored unless a widget on an enabled page shows channels.
app.MapPost("/api/discord/watch", (string? guilds, DiscordMonitor dc) =>
    Results.Json(new { watched = dc.Watch(DiscordFavorites.WatchIds(guilds, DiscordMonitor.MaxWatched)) }));
app.MapPost("/api/discord/{action}", async (string action, string? channel, DiscordMonitor dc) =>
    await dc.ActAsync(action, channel) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));

// Steam friends presence; the API key stays on the computer and only the public presence snapshot reaches the phone.
app.MapGet("/api/steam", (SteamMonitor steam, ConfigStore cfg) =>
{
    var current = cfg.Get();
    var widgets = current.Widgets(enabledPagesOnly: true).ToArray();
    var includeFriends = widgets.Any(w => w.Type == "steam");
    var includeOffline = widgets.Any(w => w.Type == "steam" && w.Bool("offline") == true);
    var includeActivity = widgets.Any(w => w.Type == "steam-activity");
    return Results.Json(new
    {
        enabled = current.Steam.Enabled,
        snapshot = steam.Snapshot(includeFriends, includeOffline, includeActivity),
    });
});
app.MapGet("/api/steam/avatar", async (string id, SteamMonitor steam, CancellationToken ct) =>
    await steam.AvatarAsync(id, ct) is { } img
        ? Results.File(img.Data, img.Type, lastModified: null, entityTag: null, enableRangeProcessing: false) : Results.NotFound());

// Slack unread mentions and direct messages: the cached snapshot only (a phone request never calls Slack). The token
// stays on the computer; the message text goes out only while an enabled Slack widget has "Show message text" on.
app.MapGet("/api/slack", (SlackMonitor slack, ConfigStore cfg, HttpResponse res) =>
{
    res.Headers.CacheControl = "no-store";
    var current = cfg.Get();
    return Results.Json(new { enabled = current.Slack.Enabled, snapshot = slack.Snapshot(SlackMonitor.TextWanted(current)) });
});
// The token's scopes outside the manifest, for the settings page's warning: not allowed over the LAN, so never on the phone.
app.MapGet("/api/slack/scopes", (SlackMonitor slack, HttpResponse res) =>
{
    res.Headers.CacheControl = "no-store";
    return Results.Json(new { extraScopes = slack.ExtraScopes() });
});
// The widget's refresh button: see SlackMonitor.Refresh.
app.MapPost("/api/slack/refresh", (SlackMonitor slack, HttpResponse res) =>
{
    res.Headers.CacheControl = "no-store";
    var (accepted, retryIn, @checked) = slack.Refresh();
    return Results.Json(new { accepted, retryIn, @checked });
});

// Steam library from Steam's own files on this computer (no API key, no account): installed games, covers, the game
// being played. Nothing is read while no Steam library widget is on an enabled page.
// "others": the games found on this computer outside Steam (OtherGames).
app.MapGet("/api/steam/library", (SteamLibrary library, OtherGames others) =>
{
    var v = library.View();
    return Results.Json(new { v.Enabled, v.Found, v.Error, v.Running, v.Games, Others = others.List() });
});
// The installed games (id and name) for the widget's favorites picker in settings. Not in Lan.cs: the computer only.
app.MapGet("/api/steam/games", (SteamLibrary library, OtherGames others) =>
    Results.Json(library.Installed().Concat(others.List().Select(g => new SteamPick(g.Id, g.Name)))));
// A cover from Steam's appcache/librarycache, for an installed app id only (SteamLibrary.FindCover checks the path).
// The id goes in the query string: the Android app lets image requests through by exact path (READ_ONLY_IMAGES).
app.MapGet("/api/steam/cover", (string? id, SteamLibrary library, OtherGames others, HttpResponse res) =>
{
    // a game found outside Steam ("x:…"): its store art, or its program's own icon
    if (id?.StartsWith("x:", StringComparison.Ordinal) == true)
    {
        if (others.Cover(id) is not { } pic) return Results.NotFound();
        // short: the store art replaces the icon once it is fetched
        res.Headers.CacheControl = pic.Type == "image/png" ? "private, max-age=300" : "private, max-age=86400";
        return Results.File(pic.Bytes, pic.Type);
    }
    if (library.CoverPath(id) is not { } path) return Results.NotFound();
    byte[] bytes;
    try { bytes = File.ReadAllBytes(path); } catch { return Results.NotFound(); }
    if (bytes.Length > SteamLibrary.MaxCoverBytes) return Results.NotFound();
    res.Headers.CacheControl = "private, max-age=86400";
    return Results.File(bytes, path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg");
});
// Starts an installed game through Steam (steam://rungameid/<id>) for the asking widget ("widget=pageId/widgetId"),
// only with that widget's "Let the phone start games" on (off by default), like the App console and Dictation.
// A game found outside Steam ("x:…") starts by its launcher or its program, only with that widget's own "Let the phone
// start the games found outside Steam" on as well (off by default, on top of the Steam option); OtherGames.Launch checks both.
app.MapPost("/api/steam/launch", (string? id, string? widget, HttpRequest req, SteamLibrary library, OtherGames others) =>
    (id?.StartsWith("x:", StringComparison.Ordinal) == true
        ? others.Launch(req.Headers["X-PhoneBox-Device"].ToString(), widget, id)
        : library.Launch(req.Headers["X-PhoneBox-Device"].ToString(), widget, id)) is { } refused
        ? Results.BadRequest(new { error = refused.Error, code = refused.Code })
        : Results.Ok(new { ok = true }));
// Synced lyrics of the track playing now, from LRCLIB, for the asking widget ("widget=pageId/widgetId"): only when that
// widget is on an enabled page with "Look up lyrics on LRCLIB" turned on (off by default). The track is the one Now playing
// shows (the agent's own media snapshot, with PhoneBox's Internet Radio in its place while that plays or is paused, which
// is never looked up): the phone sends no text that could reach LRCLIB.
app.MapGet("/api/lyrics", async (string? widget, HttpRequest req, MediaMonitor media, ControlDeck deck, LyricsService lyrics, CancellationToken ct) =>
{
    var shown = deck.EffectiveMedia(media.Snapshot());
    if (shown?.App == "Internet Radio") shown = null;
    return Results.Json(await lyrics.ForAsync(shown, req.Headers["X-PhoneBox-Device"].ToString(), widget, ct));
});

// Battery levels of wireless devices (headphones, mice, keyboards…), for the Device batteries widget.
app.MapGet("/api/batteries", (BatteryMonitor b) => Results.Json(new { devices = b.Snapshot() }));

// Clipboard history widget: the texts copied while a widget allows recording (memory only); the phone picks one by id
// (only to a phone whose own pages show a recording Clipboard history widget)
app.MapGet("/api/clipboard", (HttpRequest req, ConfigStore cfg, ClipboardHistory c) =>
{
    var shows = c.Recording && ClipboardHistory.Shows(cfg.Get(), req.Headers["X-PhoneBox-Device"].ToString());
    return Results.Json(new { recording = shows, windows = OperatingSystem.IsWindows(), items = shows ? c.Snapshot() : [] });
});
// only a phone that shows a recording Clipboard history widget may clear it, as only such a phone sees the list
app.MapPost("/api/clipboard/clear", (HttpRequest req, ConfigStore cfg, ClipboardHistory c) =>
{
    if (!ClipboardHistory.Shows(cfg.Get(), req.Headers["X-PhoneBox-Device"].ToString()))
        return Results.Json(new { error = "This phone shows no Clipboard history widget" }, statusCode: 403);
    c.Clear();
    return Results.Json(new { ok = true });
});
// the tapped widget ("pageId/widgetId") decides: only its own options allow putting a copy back and pasting it
app.MapPost("/api/clipboard/{id:int}", (int id, string? widget, HttpRequest req, ConfigStore cfg, ClipboardHistory c) =>
    ClipboardHistory.Tapped(cfg.Get(), req.Headers["X-PhoneBox-Device"].ToString(), widget) is null
        ? Results.Json(new { error = "This widget doesn't remember copies" }, statusCode: 403)
        : c.Use(id, () => ClipboardHistory.Tapped(cfg.Get(), req.Headers["X-PhoneBox-Device"].ToString(), widget)) switch
        {
            ClipboardHistory.UseResult.Done => Results.Json(new { ok = true }),
            ClipboardHistory.UseResult.Refused => Results.Json(new { error = "This widget doesn't remember copies" }, statusCode: 403),
            ClipboardHistory.UseResult.Busy => Results.Json(new { error = "The clipboard is busy, try again" }, statusCode: 503),
            _ => Results.Json(new { error = "That copy is gone" }, statusCode: 404),
        });

// Settings › Rules › Test: runs a rule's action once (the rule may be unsaved).
app.MapPost("/api/rules/test", (RuleConfig rule, RuleEngine rules) =>
{
    if (!RuleConfig.Actions.Contains(rule.Then)) return Results.BadRequest(new { error = "unknown action" });
    if (rule.Then == "night") return Results.BadRequest(new { error = "the night screen requires an active rule" });
    if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = "test";
    rules.Test(rule);
    return Results.Ok(new { ok = true });
});

// Phone bridge: clipboard text, phone notifications, and the stream of text copied on this computer. Phone endpoints
// are reachable only through the USB tunnel or the Wi-Fi port with the phone's key (RequestGate refuses them on the
// local port); /api/bridge/notification/test is local only (Settings page). 403 while the switch is off, 501 off macOS.
BridgeApi.Map(app, gate);

// The phone reports its battery (charge guard); the settings show the guard's state and can switch the power to test it.
app.MapPost("/api/phone/battery", (HttpRequest request, int level, bool plugged, double? temp, string? source, string? usb, int? viewWidth, int? viewHeight) =>
{
    ChargeGuard.Report(level, plugged, temp, source, usb);
    PhoneRegistry.SetViewport(request.Headers["X-PhoneBox-Device"].ToString(), viewWidth, viewHeight);
    return Results.Ok();
});
app.MapGet("/api/charge", (ChargeGuard guard) => Results.Json(guard.Status()));
app.MapPost("/api/charge/test", async (string action, ChargeGuard guard, ConfigStore cfg) =>
{
    if (action is not ("on" or "off")) return Results.BadRequest(new { error = "unknown action" });
    return await guard.Switch(cfg.Get().Charge, action) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true });
});

// Pause all rules for a while (the phone's overview, the settings); minutes=0 resumes.
app.MapPost("/api/rules/pause", (int? minutes, RuleEngine rules) =>
{
    rules.Pause(minutes ?? 60);
    return Results.Ok(new { pausedUntil = rules.PausedUntil() });
});

app.MapGet("/api/state", (long? ev, HttpContext ctx) =>
    Results.Json(State(ctx.RequestServices, ev, !RequestGate.IsIosApp(ctx.Request.Headers), ctx.Request.Headers["X-PhoneBox-Device"].ToString())));

// Live stream (server-sent events) for the phone: "state" every second, "event" as soon as one happens, "work" when it
// changes. The Android shell keeps one connection open instead of polling; the panel falls back to polling without it.
// Open streams wake on the same second, so build one state frame per platform group on each tick.
// Everything State() reads is a singleton, so the root provider will do.
var stateFrames = new StateFrameCache(() => State(app.Services, null), new JsonSerializerOptions(JsonSerializerDefaults.Web));
var iosStateFrames = new StateFrameCache(() => State(app.Services, null, includeAndroid: false), new JsonSerializerOptions(JsonSerializerDefaults.Web));
app.MapGet("/api/stream", async (HttpContext ctx, PushStore push, GitHubMonitor gh, SpectrumAnalyzer spectrum,
    IHostApplicationLifetime life, ILogger<Program> log) =>
{
    // Ends when the agent begins to stop, too: the server otherwise waits up to 30 s for this never-ending response
    // before it lets a restart, an update or Quit finish.
    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, life.ApplicationStopping);
    var ct = linked.Token;
    var (streamPort, streamHttps, streamMethod, streamPath, streamOrigin, streamAuth, streamDeviceId) = (
        ctx.Connection.LocalPort, ctx.Request.IsHttps, ctx.Request.Method, ctx.Request.Path,
        ctx.Request.Headers.Origin.ToString(), ctx.Request.Headers.Authorization.ToString(),
        ctx.Request.Headers["X-PhoneBox-Device"].ToString());
    var streamBrowser = BrowserPanel.Request.From(ctx.Request);
    bool StillAuthorized() => streamPort == Port || gate.PhoneAllowed(streamPort, streamHttps, streamMethod, streamPath, streamOrigin, streamAuth, streamDeviceId)
        || gate.BrowserAllowed(streamPort, streamHttps, streamBrowser);
    var isPhone = ctx.Request.Headers.ContainsKey("X-PhoneBox-App");
    var device = ctx.Request.Headers["X-PhoneBox-Device"].ToString();
    var frames = RequestGate.IsIosApp(ctx.Request.Headers) ? iosStateFrames : stateFrames;
    var via = ctx.Connection.LocalPort == usb.Port ? "USB" : ctx.Connection.LocalPort == Port ? "local" : "Wi-Fi";
    log.LogInformation("live stream opened ({Who}, {Via})", isPhone ? "phone" : "other client", via);
    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    async Task Send(string name, object data)
    {
        await ctx.Response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(data, opts)}\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);
    }
    using var wake = new SemaphoreSlim(0);
    var poked = 0;
    void OnEmit() { try { wake.Release(); } catch (ObjectDisposedException) { } }
    // something the phone shows just changed (see StateSignal): send a state now, not at the next whole second
    void OnPoke()
    {
        Volatile.Write(ref poked, 1);
        // a Disconnect (or a new Wi-Fi key) pokes: end a phone's stream at once, even one waiting in a write to a phone
        // that stopped reading; the check between rounds alone would miss that. The local port is never cut off.
        if (!StillAuthorized()) try { linked.Cancel(); } catch (ObjectDisposedException) { }
        OnEmit();
    }
    push.Emitted += OnEmit;
    StateSignal.Changed += OnPoke;
    try
    {
        var seq = push.Seq;
        var lastWork = "";
        var next = 0L;
        var lastSpec = 0L;
        var lastState = 0L;
        var sent = new StateFrameGate();
        var tick = 0;
        while (!ct.IsCancellationRequested && StillAuthorized())
        {
            foreach (var e in push.Since(seq)) { if (e.Reaches(device)) await Send("event", e); seq = e.Seq; }
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var tickDue = now >= next;
            var pokeDue = Volatile.Read(ref poked) == 1 && now - lastState >= 100;
            if (tickDue || pokeDue)
            {
                Volatile.Write(ref poked, 0); // before the frame is built: a change during the build is answered by the next pass
                if (isPhone) Interlocked.Exchange(ref ApprovalStore.PhoneLastSeen, now);
                var (frame, content) = frames.GetFrame(push.Seq, StateSignal.Version);
                // a frame that only repeats the last one is left out, with a keepalive at least every other second (#1620)
                if (sent.ShouldSend(content, now))
                {
                    await ctx.Response.WriteAsync(frame, ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
                lastState = now;
            }
            if (tickDue)
            {
                if (tick++ % 2 == 0)
                {
                    var work = new { github = gh.Snapshot() };
                    var json = JsonSerializer.Serialize(work, opts);
                    if (json != lastWork) { lastWork = json; await Send("work", work); }
                }
                next = (now / 1000 + 1) * 1000; // the next whole second, the same for every stream (see stateFrames)
            }
            // spectrum frames for a visualizer on screen (SpectrumAnalyzer runs only while a panel asks for it). While
            // capture runs, every open stream gets them, also a second phone without a visualizer: the stream is opened
            // by the app shell and /api/spectrum by the panel, and nothing ties the two together (over USB both phones
            // are 127.0.0.1). The frames are small (48 numbers) and capture stops ~5 s after the last visible widget.
            var specActive = spectrum.Active;
            if (specActive && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - lastSpec >= 1000 / SpectrumAnalyzer.Fps - 3)
            {
                lastSpec = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (spectrum.Frame() is { } bands) await Send("spectrum", new { b = bands });
            }
            var waitMs = next - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // a change that arrived within 100 ms of the last state waits out the rest of that gap
            if (Volatile.Read(ref poked) == 1) waitMs = Math.Min(waitMs, lastState + 100 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (specActive) waitMs = Math.Min(waitMs, lastSpec + 1000 / SpectrumAnalyzer.Fps - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(5, waitMs)), ct);
        }
    }
    catch (OperationCanceledException) { }
    catch (IOException) { }
    finally
    {
        push.Emitted -= OnEmit;
        StateSignal.Changed -= OnPoke;
        log.LogInformation("live stream closed ({Via})", via);
        // the phone lost its USB link: its adb reverse rule may be gone, so the next adb round asks for it again (#1620)
        if (via == "USB" && !life.ApplicationStopping.IsCancellationRequested) adbReverse.Recheck();
    }
});

app.MapPetSprites(configDir); // the Pet widget's characters from PNG frames

app.MapGet("/api/approvals", (ApprovalStore a) =>
    Results.Json(new { items = a.Snapshot(), now = a.AgentNow() }));
app.MapPost("/api/approvals/{id}", (string id, string decision, string? value, ApprovalStore a) =>
    a.Decide(id, decision, value) ? Results.Ok() : Results.NotFound());

// Spectrum bars widget: each call keeps audio capture running for a few seconds and returns the latest bands
// (the live stream also sends them as "spectrum" events; panels without the stream poll this instead).
// Only band levels leave the agent, never audio; nothing is captured unless an enabled page has the widget.
app.MapGet("/api/spectrum", (SpectrumAnalyzer spectrum) =>
{
    var shown = spectrum.Want();
    return Results.Json(new { shown, active = spectrum.Active, fps = SpectrumAnalyzer.Fps, b = shown ? spectrum.Frame() : null });
});

// Output of a command widget (the command itself stays here). HTTP GET never starts a process (B8-1 / B9-1).
app.MapGet("/api/widget/{page}/{widget}", (string page, string widget, bool? force, CommandRunner runner) =>
    runner.GetSnapshot(page, widget) is { } r ? Results.Json(r) : Results.NotFound());

app.MapPost("/api/widget/{page}/{widget}", (string page, string widget, bool? arm, string? op, string? lease, HttpContext ctx, ConfigStore cfg, CommandRunner runner) =>
    RunCommandWidgetForPhoneAsync(cfg.Get(), runner, page, widget, arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase), lease, ctx));

app.MapPost("/api/deck/command/{page}/{widget}", (string page, string widget, bool? arm, string? op, string? lease, HttpContext ctx, ConfigStore cfg, CommandRunner runner) =>
    RunCommandWidgetForPhoneAsync(cfg.Get(), runner, page, widget, arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase), lease, ctx));

app.MapGet("/api/config", (ConfigStore cfg, HttpRequest req, ShortcutIconUploads icons, SoundUploads sounds, WallpaperStore wallpaper, PagePictures pagePictures, FontStore font) =>
{
    var (settings, version) = cfg.GetLive();
    // the phone the request came from (its tunnel key) is the one "Phone to use" names, also by a remembered phone's
    // serial number while it is on Wi-Fi ADB
    var standby = req.HttpContext.Connection.LocalPort == usb.Port && !string.IsNullOrEmpty(settings.DeviceSerial)
        && adbReverse.PinnedAny(settings, usb.SerialsOf(req.Headers.Authorization));
    return Results.Json(new
    {
        version = version.ToString(CultureInfo.InvariantCulture),
        config = settings.ToPublic(req.Headers["X-PhoneBox-Device"].ToString(),
            s => icons.Revision(s.Id) is { } up ? (up, true) : (ShortcutIcons.Revision(s), false), wallpaper.Revision(), standby,
            pagePicture: pagePictures.Revision, soundRev: sounds.Revision, customFont: font.Info())
    });
});

// The custom font (Appearance › Font › Custom font), for widgets whose appearance font is "custom". The panel asks with
// ?v=<revision>, so the file may be kept for good, like the wallpaper.
app.MapGet("/api/font", (FontStore font, HttpResponse res, string? v) =>
{
    if (font.Read(v) is not { } found) return Results.NotFound();
    res.Headers.CacheControl = v is null ? "no-store" : "private, max-age=31536000, immutable";
    res.Headers.XContentTypeOptions = "nosniff";
    return Results.File(found.Bytes, found.ContentType);
});
// What the settings page shows and hands to its live preview; uploading and removing are local only like the
// wallpaper's, and bump the settings version so connected phones load the new font.
app.MapGet("/api/settings/font", (FontStore font) => Results.Json(new { font = PublicFont(font.Info()) }));
app.MapPost("/api/settings/font", (HttpRequest req, ConfigStore cfg, FontStore font) => UploadFontAsync(req, cfg, font));
app.MapDelete("/api/settings/font", (HttpRequest req, ConfigStore cfg, FontStore font) =>
{
    lock (IconCommit)
    {
        if (cfg.VersionConflict(req.Headers["X-Config-Version"])) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        var error = font.Remove();
        cfg.Touch(); // also when a file stayed: the panel must load whatever is there now
        return error is null ? Results.Ok(new { version = cfg.VersionText })
            : Results.Json(new { error, version = cfg.VersionText }, statusCode: StatusCodes.Status409Conflict);
    }
});

// The panel's wallpaper (Settings › Display), or with ?page=<id> that page's own picture (its photo background's "A
// picture for this page", Settings › Pages). The panel asks with ?v=<revision>, so the picture may be kept for good.
app.MapGet("/api/wallpaper", (WallpaperStore wallpaper, PagePictures pagePictures, ConfigStore cfg, HttpResponse res, string? v, string? page) =>
    WallpaperFile(wallpaper, pagePictures, cfg, res, v, page));
// Uploading and removing it: under /api/settings, so local only like the rest of the settings API. The version bump
// tells connected phones to load the config, and with it the new revision. A page picture needs a saved page.
app.MapPost("/api/settings/wallpaper", (HttpRequest req, ConfigStore cfg, WallpaperStore wallpaper, PagePictures pagePictures, string? page) =>
    UploadWallpaperAsync(req, cfg, wallpaper, pagePictures, page));
app.MapDelete("/api/settings/wallpaper", (HttpRequest req, ConfigStore cfg, WallpaperStore wallpaper, PagePictures pagePictures, string? page) =>
{
    lock (IconCommit)
    {
        if (page is not null && !cfg.GetLive().Config.Pages.Any(p => p.Id == page)) return Results.NotFound(new { error = UnknownPage });
        if (cfg.VersionConflict(req.Headers["X-Config-Version"])) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        var error = page is null ? wallpaper.Remove() : pagePictures.Remove(page);
        cfg.Touch(); // also when a file stayed: the panel must load whatever is there now
        return error is null ? Results.Ok(new { version = cfg.VersionText })
            : Results.Json(new { error, version = cfg.VersionText }, statusCode: StatusCodes.Status409Conflict);
    }
});

// Phones that have talked to this agent, with their settings (Settings › Phones).
app.MapGet("/api/phones", (ConfigStore cfg) =>
{
    var c = cfg.Get();
    var seen = PhoneRegistry.All().ToDictionary(p => p.Id);
    var ids = seen.Keys.Union(c.Phones.Select(p => p.Id)).Where(id => !c.IsPhoneBlocked(id));
    return Results.Json(ids.Select(id => new
    {
        id,
        model = seen.TryGetValue(id, out var s) ? s.Model : null,
        lastSeen = s?.LastSeen,
        via = s?.Via,
        webView = s?.WebView,
        viewport = s?.Viewport,
        chromium = s?.Engine,
        webviewProblem = s is null ? null : WebViewDoctor.Diagnose(s.WebView, s.Model, s.Engine),
        name = c.Phones.FirstOrDefault(p => p.Id == id)?.Name,
        pages = c.Phones.FirstOrDefault(p => p.Id == id)?.Pages,
    }).OrderByDescending(p => p.lastSeen ?? 0));
});

static IResult PhoneAccessResponse(PhoneAccess.Result r, ConfigStore cfg) => r.Status switch
{
    200 => Results.Json(new { ok = true, warning = r.Error, version = r.Version, blockedPhoneIds = r.BlockedPhoneIds, phones = r.Phones }),
    409 => Results.Json(new { error = r.Error, version = cfg.VersionText }, statusCode: StatusCodes.Status409Conflict),
    _ => Results.BadRequest(new { error = r.Error }),
};

app.MapPost("/api/phones/{id}/disconnect", (string id, HttpRequest req, ConfigStore cfg, UsbLink usbLink) =>
{
    long? expected = long.TryParse(req.Headers["X-Config-Version"], out var v) ? v : null;
    return PhoneAccessResponse(PhoneAccess.SetBlocked(cfg, id, blocked: true, expected, usbLink), cfg);
});

app.MapPost("/api/phones/{id}/allow", (string id, HttpRequest req, ConfigStore cfg, UsbLink usbLink) =>
{
    long? expected = long.TryParse(req.Headers["X-Config-Version"], out var v) ? v : null;
    return PhoneAccessResponse(PhoneAccess.SetBlocked(cfg, id, blocked: false, expected, usbLink), cfg);
});

app.MapGet("/api/art", (MediaMonitor media) =>
    media.Art is { } art ? Results.File(art.Bytes, art.Mime) : Results.NotFound());

// A Now playing or Synced lyrics widget on screen asks every few seconds: the agent reads the players every second
// only while one does (on macOS each reading starts nowplaying-cli, #523)
app.MapGet("/api/media", (MediaMonitor media, ControlDeck deck) => Results.Json(new { media = deck.EffectiveMedia(media.Snapshot()) }));
app.MapPost("/api/media/{action}", async (string action, long? ms, MediaMonitor media, ControlDeck deck, CancellationToken ct) =>
{
    var outcome = await deck.RunWithMediaFocusAsync(async token =>
    {
        var sysSnapshot = media.Snapshot();
        if (await deck.TryControlRadioMediaCoreAsync(action, sysSnapshot, token) is { } radioHandled)
            return (Ok: radioHandled, Media: deck.EffectiveMedia(media.Snapshot()));
        var starting = action is "next" or "prev" || (action == "playpause" && sysSnapshot?.Playing != true);
        var ok = await media.Control(action, ms);
        if (ok && starting) deck.StopAllRadios();
        return (Ok: ok, Media: deck.EffectiveMedia(media.Snapshot()));
    }, ct);
    StateSignal.Poke();
    return outcome.Ok ? Results.Json(new { ok = true, media = outcome.Media }) : Results.BadRequest();
});

// Now Playing swipes between the players that have a media session (Windows)
app.MapPost("/api/media/select", async (int? step, MediaMonitor media, ControlDeck deck, ConfigStore cfg) =>
{
    // the same opt-in as the volume row: only while an enabled Now Playing widget allows controlling the player
    if (!ControlDeck.MediaVolumeAllowed(cfg.Get())) return Results.NotFound();
    var ok = await media.Select(step ?? 1);
    if (ok) StateSignal.Poke();
    return ok ? Results.Json(new { ok = true, media = deck.EffectiveMedia(media.Snapshot()) }) : Results.BadRequest();
});

// Now Playing's volume row: the playing app's own volume in the mixer (Chrome for a YouTube video, Spotify for
// Spotify), not the whole computer's. A player without its own mixer session falls back to the master volume.
app.MapPost("/api/media/volume", (int? level, string? op, MediaMonitor media, ControlDeck deck, AudioControl audio, ConfigStore cfg) =>
{
    // only while an enabled Now Playing widget allows the volume row to control the playing app
    if (!ControlDeck.MediaVolumeAllowed(cfg.Get())) return Results.NotFound();
    var result = deck.SetMediaAppVolume(deck.EffectiveMedia(media.Peek()), level, op);
    if (result.Outcome == MediaVolumeOutcome.Applied && result.Audio is { } app)
    {
        StateSignal.Poke();
        return Results.Json(new { volume = app.Volume, muted = app.Muted, canControl = true, perApp = true });
    }
    // it has a mixer session but the write failed: do not change the master volume instead
    if (result.Outcome == MediaVolumeOutcome.Failed)
        return Results.Json(new { error = "The playing app's volume could not be changed." }, statusCode: 500);
    // no session of its own: the master volume, as before
    var ok = op switch
    {
        "mute" => audio.ToggleMute(),
        "up" => audio.Step(+5),
        "down" => audio.Step(-5),
        _ when level is { } l => audio.SetVolume(l),
        _ => false,
    };
    if (ok) StateSignal.Poke();
    return ok && audio.Current() is { } a ? Results.Json(new { volume = a.Volume, muted = a.Muted, canControl = a.CanControl, perApp = false }) : Results.BadRequest();
});

app.MapPost("/api/volume", (int? level, string? op, AudioControl audio) =>
{
    var ok = op switch
    {
        "mute" => audio.ToggleMute(),
        "up" => audio.Step(+5),
        "down" => audio.Step(-5),
        _ when level is { } l => audio.SetVolume(l),
        _ => false,
    };
    if (ok) StateSignal.Poke(); // the phone's other screens and widgets see it now, not at the next second
    return ok ? Results.Json(audio.Current()) : Results.BadRequest();
});

app.MapGet("/api/llamaswap", (LlamaSwapMonitor m) =>
{
    // the snapshot is taken on the refresh timer, but the in-flight list and its elapsed times come straight from
    // the event stream, so the phone reads them fresh on every poll. Both come from one router (ReadForPhone), and
    // an offline snapshot carries no live rows. Only what the widget shows leaves the machine: per request the id,
    // the model and how long it has been running - never the path or the byte count.
    var (s, inflight) = m.ReadForPhone();
    // A null snapshot means either no address, or an address whose first refresh has not finished yet: report
    // which, so the widget can say "set the address" (not "offline") or "loading" (not "set the address").
    if (s is null) return Results.Json(new { connected = false, configured = m.HasAddress, error = (string?)null });
    // the projection is one static method with a test of its own: the same list serialized any other way would
    // also send the request path and the response byte count, which is what must never leave the machine
    var view = LlamaSwapMonitor.InflightView(inflight);
    return Results.Json(new
    {
        connected = s.Connected,
        error = s.Error,
        version = s.Version,
        loadedModels = s.LoadedModels,
        genTps = s.GenTps,
        todayRequests = s.TodayRequests,
        todayInputTokens = s.TodayInputTokens,
        todayOutputTokens = s.TodayOutputTokens,
        lastRequestAt = s.LastRequestAt,
        inflight = inflight.Count,
        inflightRequests = view
    });
});

app.MapGet("/api/work", (GitHubMonitor gh) => Results.Json(new { github = gh.Snapshot() }));

app.MapGet("/api/proxy", (string? url, ConfigStore cfg, CancellationToken ct) =>
    WidgetFeedProxy.FetchAsync(url, cfg.Get(), ct));

app.MapGet("/api/procs", (ProcessMonitor procs, int? top) =>
{
    var all = procs.Snapshot();
    var limit = Math.Clamp(top ?? 40, 1, 200);
    var groups = all.Count <= limit
        ? all
        : all.Take(limit).Concat(all.OrderByDescending(g => g.MemMb).Take(Math.Min(limit, 50))).DistinctBy(g => g.Name).ToList();
    return Results.Json(new { total = all.Sum(g => g.Count), groupCount = all.Count, groups });
});

app.MapGet("/api/procs/icon", (string name, ProcessMonitor procs) =>
    procs.Icon(name) is { } png ? Results.File(png, "image/png") : Results.NotFound());

app.MapGet("/api/procs/detail", (string name, ProcessMonitor procs) => Results.Json(procs.Detail(name)));

// All apps widget: the installed applications, their icons, and opening one by id (never by path).
app.MapGet("/api/apps", (AppCatalog apps) => Results.Json(new
{
    supported = AppCatalog.Supported,
    canOpen = AppCatalog.Supported && apps.OpenAllowed(),
    apps = apps.List().Select(a => new { id = a.Id, name = a.Name }),
}));
app.MapGet("/api/apps/icon", async (string id, AppCatalog apps, HttpResponse res, CancellationToken ct) =>
{
    if (await apps.IconAsync(id, ct) is not { } png) return Results.NotFound();
    res.Headers.CacheControl = "private, max-age=86400"; // icons do not change; the phone may keep them
    return Results.File(png, "image/png");
});
app.MapPost("/api/apps/open", (string id, AppCatalog apps, CancellationToken ct) =>
    apps.Open(id, ct) is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { ok = true }));

// ?name=X ends every instance of X; ?pid=N ends one process together with its children. Requires a single-use server lease (?arm=true then ?lease=<token>).
app.MapPost("/api/procs/kill", (string? name, int? pid, bool? arm, string? op, string? lease, HttpContext ctx, ProcessMonitor procs, ConfigStore cfg) =>
{
    var wantArm = arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase);
    var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
    var (ip, device) = SecurityRejectionLog.CallerOf(ctx);
    var currentCfg = cfg.Get();
    var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
    return KillProcessForPhone(currentCfg, procs, name, pid, lease: leaseToken, arm: wantArm, securityLog: secLog, clientIp: ip, device: device);
});

app.MapPost("/api/kill/{pid:int}", (int pid, bool? arm, string? op, string? lease, HttpContext ctx, ProcessMonitor procs, ConfigStore cfg) =>
{
    var wantArm = arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase);
    var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
    var (ip, device) = SecurityRejectionLog.CallerOf(ctx);
    var currentCfg = cfg.Get();
    var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
    return KillProcessForPhone(currentCfg, procs, null, pid, lease: leaseToken, arm: wantArm, securityLog: secLog, clientIp: ip, device: device);
});

// ?value=37: a number for a key that takes one (its settings give a range); see ShortcutValues
// ?arm=true issues a single-use challenge lease; ?lease=<token> consumes it for destructive or terminal shortcuts.
app.MapPost("/api/run/{id}", (string id, bool? hold, string? value, bool? arm, string? op, string? lease, HttpContext ctx, ConfigStore cfg, PushStore push, AudioControl audio, ILogger<Program> log) =>
{
    var wantArm = arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase);
    var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
    var (ip, device, mismatch) = SecurityRejectionLog.ResolveAuthenticatedCaller(ctx);
    var rawCmdAttempt = HasForbiddenCommandParams(ctx.Request);
    var currentCfg = cfg.Get();
    var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(currentCfg.SecurityLogPath));
    if (mismatch)
    {
        secLog.Record(id, SecurityRejectionLog.InvalidOrExpiredConfirmation, ip, device, currentCfg, SecurityRejectionLog.CustomCommandRejected);
        return Results.Json(new { error = Shortcuts.ConfirmationRequiredMessage, reason = SecurityRejectionLog.InvalidOrExpiredConfirmation, confirmRequired = true, confirmationRequired = true }, statusCode: StatusCodes.Status428PreconditionRequired);
    }
    return RunShortcutForPhone(currentCfg, id, log, push, audio, hold == true, value, gate: null, lease: leaseToken, arm: wantArm, securityLog: secLog, clientIp: ip, device: device, rawCommandAttempt: rawCmdAttempt);
});

// Real icon for a shortcut: an image the user uploaded (settings page) takes priority; otherwise its program's own
// icon, when its command is an actual file on disk. 404 when neither exists (shell addresses, protocol handlers,
// URLs, builtin: commands, and App Execution Alias stubs with no icon of their own), so the phone shows the emoji.
// upload=true: the upload only (see ShortcutIcons.Picture).
app.MapGet("/api/shortcuts/icon", (string id, bool? upload, ConfigStore cfg, ShortcutIconUploads icons, HttpResponse res) =>
{
    if (cfg.Get().Shortcuts.FirstOrDefault(s => s.Id == id) is not { } sc) return Results.NotFound();
    if (ShortcutIcons.Picture(sc, icons, upload == true) is not { } found) return Results.NotFound();
    res.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
    res.Headers["X-Content-Type-Options"] = "nosniff";
    return Results.File(found.Bytes, found.ContentType);
});

// Uploads a custom icon for a shortcut (PNG, WEBP or SVG, 512 KB max); replaces any previous upload for it.
// Under /api/settings, not /api/shortcuts: local-only like the rest of the settings API, since over Wi-Fi the
// phone only ever needs to read an icon (GET /api/shortcuts/icon, above), never write one.
app.MapPost("/api/settings/shortcut-icon", (string id, HttpRequest req, ConfigStore cfg, ShortcutIconUploads icons) =>
    UploadShortcutIconAsync(id, req.Headers["X-Config-Version"], req.Body, req.ContentType, cfg, icons));

// Removes a shortcut's uploaded icon; it falls back to its auto-detected program icon, or the emoji.
app.MapDelete("/api/settings/shortcut-icon", (string id, HttpRequest req, ConfigStore cfg, ShortcutIconUploads icons) =>
{
    lock (IconCommit)
    {
        if (!cfg.Get().Shortcuts.Any(s => s.Id == id)) return Results.NotFound();
        if (cfg.VersionConflict(req.Headers["X-Config-Version"])) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        if (!icons.Remove(id))
            return Results.Json(new { error = "Could not remove the custom icon. Check that the file is writable and try again." }, statusCode: StatusCodes.Status409Conflict);
        cfg.Touch();
        return Results.Ok(new { version = cfg.VersionText });
    }
});

// Custom notification sound for a fixed kind (finish | approval | notify), served to the phone with ?v=<revision>.
app.MapGet("/api/sound/{kind}", (string kind, string? v, SoundUploads sounds, HttpResponse res) =>
    SoundFile(sounds, res, kind, v));

// Uploads a custom notification sound (MP3, WAV or OGG, 512 KB max); local-only under /api/settings.
app.MapPost("/api/settings/sound", (string kind, HttpRequest req, ConfigStore cfg, SoundUploads sounds) =>
    UploadSoundAsync(kind, req.Headers["X-Config-Version"], req.Body, req.ContentType, cfg, sounds));

// Removes a custom notification sound so the panel reverts to the selected built-in tone.
app.MapDelete("/api/settings/sound", (string kind, HttpRequest req, ConfigStore cfg, SoundUploads sounds) =>
{
    if (!SoundUploads.IsValidKind(kind)) return Results.NotFound();
    lock (IconCommit)
    {
        if (cfg.VersionConflict(req.Headers["X-Config-Version"])) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        if (!sounds.Remove(kind))
            return Results.Json(new { error = "Could not remove the custom sound. Check that the file is writable and try again." }, statusCode: StatusCodes.Status409Conflict);
        cfg.Touch();
        return Results.Ok(new { version = cfg.VersionText });
    }
});

app.Lifetime.ApplicationStarted.Register(() =>
    app.Logger.LogInformation("PhoneBox agent {Version} ready on http://127.0.0.1:{Port}, phone USB port {UsbPort} (config: {Path})",
        AppPaths.Version, Port, usb.Port, configPath));
// a second launch opens the installed agent's port; after a port change the AI agents' hooks still post to the old one:
// move them (#682). A development agent does neither.
if (!endpoint.FromArgument)
{
    app.Lifetime.ApplicationStarted.Register(() => AgentEndpoint.NoteRunningPort(configDir, Port));
}
if (lanPortProblem is not null)
    app.Lifetime.ApplicationStarted.Register(() => app.Logger.LogWarning(
        "Wi-Fi is off: port {LanPort} could not be opened ({Problem}). Choose another port in Settings › Wi-Fi{Hint}",
        lanCfg.Port, lanPortProblem,
        OperatingSystem.IsWindows() && lanPortProblem == "reserved"
            ? "; `netsh interface ipv4 show excludedportrange protocol=tcp` lists the ports Windows reserves" : ""));

// #1008: a background service that failed stopped the host and the agent exited with 0, so launchd and systemd left it
// down. HostFailure notes the failed services (and names them in the log) as the host begins stopping; the exit code
// below says it. Resolved now: Run disposes the services.
var hostFailure = app.Services.GetRequiredService<HostFailure>();

// macOS, running as PhoneBox.app: the main thread belongs to the menu bar icon and the host runs beside it (MenuBarHost)
try
{
    if (!MenuBarHost.TryRun(app, args, endpoint, configDir)) app.Run();
}
// should the host ever pass the failure it stopped for on (it is logged above), the exit code below still says it
catch (Exception) when (hostFailure.Failures.Count > 0) { }

// Restart requested from the settings page (e.g. Wi-Fi turned on): hand over to a fresh instance.
single.ReleaseMutex();
single.Dispose();
var restartUnderServiceManager = false;
if (AppRestart.Requested && (AppRestart.Executable ?? Environment.ProcessPath) is { } exe)
{
    if (AppRestart.ServiceManaged(Environment.GetEnvironmentVariable, Environment.ProcessId, AppRestart.ParentName)) restartUnderServiceManager = true;
    else ToolProcess.StartLocalProcess(AppRestart.StartInfo(exe, args));
}
Environment.ExitCode = HostFailure.ExitCodeFor(restartUnderServiceManager, hostFailure.Failures.Count > 0);

static void AddMonitor<T>(IServiceCollection s) where T : class, IHostedService
{
    s.AddSingleton<T>();
    s.AddHostedService(sp => sp.GetRequiredService<T>());
}

/// <summary>Body of POST /api/pair/claim, POST /api/pair/exchange, POST /api/pair/confirm.</summary>
internal sealed record PairClaim(
    string? Code = null,
    string? ClientNonce = null,
    string? ClientProof = null,
    string? ConfirmProof = null,
    string? ObservedFingerprint = null);

/// <summary>Body of POST /api/conversation/process.</summary>
internal sealed record HomeAssistantVoiceRequest(string? Text);

public partial class Program
{
    internal static bool IsHomeAssistantVoiceJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return false;
        var mediaType = contentType.Split(';', 2)[0].Trim();
        return mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (mediaType.StartsWith("application/", StringComparison.OrdinalIgnoreCase)
                && mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));
    }

    internal static async Task<(int Status, HomeAssistantVoiceRequest? Body)> ReadHomeAssistantVoiceRequestAsync(
        HttpRequest req, CancellationToken ct)
    {
        if (!IsHomeAssistantVoiceJsonContentType(req.ContentType))
            return (415, null);
        try
        {
            var body = await req.ReadFromJsonAsync<HomeAssistantVoiceRequest>(cancellationToken: ct);
            return (200, body);
        }
        catch (JsonException)
        {
            return (400, null);
        }
        catch (BadHttpRequestException)
        {
            return (400, null);
        }
    }

    internal static bool LanPortCollidesWithLocal(string json, int localPort)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            // ConfigStore.Save deserializes a repeated member (in any letter case) last-wins, so the last "lan" is the
            // one that gets saved; a last one that is not an object leaves Wi-Fi off
            var collides = false;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.Equals("lan", StringComparison.OrdinalIgnoreCase)) continue;
                collides = false;
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                var enabled = false;
                var port = 8766;
                foreach (var lp in prop.Value.EnumerateObject())
                {
                    if (lp.Name.Equals("enabled", StringComparison.OrdinalIgnoreCase) && lp.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        enabled = lp.Value.GetBoolean();
                    else if (lp.Name.Equals("port", StringComparison.OrdinalIgnoreCase) && lp.Value.ValueKind == JsonValueKind.Number && lp.Value.TryGetInt32(out var p))
                        port = Math.Clamp(p, 1024, 65535);
                }
                collides = enabled && port == localPort;
            }
            return collides;
        }
        catch (JsonException) { }
        return false;
    }

    /// <summary>
    /// True when settings JSON gives the phone key and the webhook key the same value: every webhook sender would then
    /// hold the phone's key (Lan.AuthorizeRequest no longer trusts it as one). Checked on the settings page's save
    /// only, so other writes (a Note from the phone) still go through on a config that was edited by hand.
    /// </summary>
    internal static bool LanKeysShared(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            string? token = null, webhook = null;
            // last-wins for repeated members, like ConfigStore.Save; blank keys are replaced by new ones there
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.Equals("lan", StringComparison.OrdinalIgnoreCase)) continue;
                token = webhook = null;
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var lp in prop.Value.EnumerateObject())
                {
                    var text = lp.Value.ValueKind == JsonValueKind.String ? lp.Value.GetString() : null;
                    if (lp.Name.Equals("token", StringComparison.OrdinalIgnoreCase)) token = text;
                    else if (lp.Name.Equals("webhookToken", StringComparison.OrdinalIgnoreCase)) webhook = text;
                }
            }
            return !string.IsNullOrWhiteSpace(token) && string.Equals(token, webhook, StringComparison.Ordinal);
        }
        catch (JsonException) { }
        return false;
    }

    internal static async Task<IResult> UploadShortcutIconAsync(
        string id, string? configVersion, Stream body, string? contentType, ConfigStore cfg, ShortcutIconUploads icons)
    {
        if (!cfg.Get().Shortcuts.Any(s => s.Id == id)) return Results.NotFound(new { error = "Unknown shortcut (save it once first)" });
        if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        var bytes = await ShortcutIconUploads.ReadBounded(body);
        // The body is read outside the lock; the checks, the write and the version bump are one step, so of two
        // uploads that started from the same version the second gets 409 instead of replacing the first one's icon.
        lock (IconCommit)
        {
            if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
            if (!cfg.Get().Shortcuts.Any(s => s.Id == id)) return Results.NotFound(new { error = "Unknown shortcut (save it once first)" });
            var err = icons.Save(id, contentType, bytes);
            if (err is not null) return Results.BadRequest(new { error = err });
            if (!cfg.Get().Shortcuts.Any(s => s.Id == id))
            {
                icons.Cleanup(() => cfg.Get().Shortcuts.Select(s => s.Id));
                return cfg.VersionConflict(configVersion)
                    ? Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict)
                    : Results.NotFound(new { error = "Unknown shortcut (save it once first)" });
            }
            cfg.Touch();
            return Results.Ok(new { version = cfg.VersionText });
        }
    }

    internal static IResult SoundFile(SoundUploads sounds, HttpResponse res, string kind, string? v)
    {
        if (!SoundUploads.IsValidKind(kind)) return Results.NotFound();
        if (sounds.Read(kind) is not { } found) return Results.NotFound();
        res.Headers.CacheControl = v == SoundUploads.ContentRevision(found.Bytes).ToString(System.Globalization.CultureInfo.InvariantCulture)
            ? "private, max-age=31536000, immutable" : "no-store";
        res.Headers.XContentTypeOptions = "nosniff";
        return Results.File(found.Bytes, found.ContentType);
    }

    internal static async Task<IResult> UploadSoundAsync(
        string kind, string? configVersion, Stream body, string? contentType, ConfigStore cfg, SoundUploads sounds)
    {
        if (!SoundUploads.IsValidKind(kind)) return Results.NotFound(new { error = "Unknown notification sound" });
        if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        var bytes = await SoundUploads.ReadBounded(body);
        lock (IconCommit)
        {
            if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
            var err = sounds.Save(kind, contentType, bytes);
            if (err is not null) return Results.BadRequest(new { error = err });
            cfg.Touch();
            return Results.Ok(new { version = cfg.VersionText, rev = sounds.Revision(kind)?.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }
    }

    internal const string UnknownPage = "Unknown page (save it once first)";

    /// <summary>GET /api/wallpaper: the wallpaper, or a saved page's own picture; 404 when there is none, 503 when there is
    /// one that can't be read now (the settings page must not take it for none: Revert would delete it).</summary>
    internal static IResult WallpaperFile(WallpaperStore wallpaper, PagePictures pagePictures, ConfigStore cfg,
        HttpResponse res, string? v, string? page)
    {
        if (page is not null && !cfg.Get().Pages.Any(p => p.Id == page)) return Results.NotFound();
        var found = page is null ? wallpaper.Read() : pagePictures.Read(page);
        if (found is null)
            return (page is null ? wallpaper.Exists() : pagePictures.Exists(page))
                ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : Results.NotFound();
        // kept for good only when these very bytes are the revision asked for (the revision is their hash): an upload
        // between the config and this request must not leave the new picture cached under the old revision's address
        res.Headers.CacheControl = v == WallpaperStore.ContentRevision(found.Value.Bytes).ToString(System.Globalization.CultureInfo.InvariantCulture)
            ? "private, max-age=31536000, immutable" : "no-store";
        res.Headers.XContentTypeOptions = "nosniff";
        return Results.File(found.Value.Bytes, found.Value.ContentType);
    }

    /// <summary>
    /// The wallpaper upload (Settings › Display), or with <paramref name="page"/> that page's own picture. The body is
    /// read outside the lock; the checks, the write and the version bump are one step, like a shortcut icon's.
    /// </summary>
    internal static async Task<IResult> UploadWallpaperAsync(HttpRequest req, ConfigStore cfg, WallpaperStore wallpaper,
        PagePictures pagePictures, string? page)
    {
        bool PageGone() => page is not null && !cfg.Get().Pages.Any(p => p.Id == page);
        if (PageGone()) return Results.NotFound(new { error = UnknownPage });
        var configVersion = req.Headers["X-Config-Version"].ToString();
        if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        var bytes = await WallpaperStore.ReadBounded(req.Body);
        lock (IconCommit)
        {
            if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
            if (PageGone()) return Results.NotFound(new { error = UnknownPage });
            long? Revision() => page is null ? wallpaper.Revision() : pagePictures.Revision(page);
            var before = Revision();
            if ((page is null ? wallpaper.Save(bytes) : pagePictures.Save(page, bytes)) is { } err)
            {
                // a save that failed halfway can still have changed the picture served: the panels must hear of it
                if (Revision() == before) return Results.BadRequest(new { error = err });
                cfg.Touch();
                return Results.Json(new { error = err, version = cfg.VersionText }, statusCode: StatusCodes.Status409Conflict);
            }
            cfg.Touch();
            return Results.Ok(new { version = cfg.VersionText });
        }
    }

    /// <summary>The custom font as the panel gets it; the revision is text, like the wallpaper's.</summary>
    /// <remarks>"weight" is the font's weight axis (null without one): the weights the settings page can map the
    /// panel's normal and bold text to.</remarks>
    internal static object? PublicFont(FontInfo? font) => font is { } f
        ? new
        {
            rev = f.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            variable = f.Variable,
            weight = f.Weight is { } w ? new { min = w.Min, @default = w.Default, max = w.Max } : null,
        }
        : null;

    /// <summary>The custom font upload (Appearance › Font): the body is the font file, checked by its own bytes.</summary>
    internal static async Task<IResult> UploadFontAsync(HttpRequest req, ConfigStore cfg, FontStore font)
    {
        var configVersion = req.Headers["X-Config-Version"].ToString();
        if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
        var bytes = await WallpaperStore.ReadBounded(req.Body);
        lock (IconCommit)
        {
            if (cfg.VersionConflict(configVersion)) return Results.Json(new { error = ConfigStore.Conflict }, statusCode: StatusCodes.Status409Conflict);
            var before = font.Info();
            if (font.Save(bytes) is { } err)
            {
                // a save that failed halfway can still have changed the font served: the panels must hear of it
                if (font.Info() == before) return Results.BadRequest(new { error = err });
                cfg.Touch();
                return Results.Json(new { error = err, version = cfg.VersionText }, statusCode: StatusCodes.Status409Conflict);
            }
            cfg.Touch();
            return Results.Ok(new { version = cfg.VersionText });
        }
    }

    /// <summary>
    /// Serializes the writes that move <see cref="ConfigStore.Version"/> for shortcut icons (upload, removal) with the
    /// settings save. Taken before the icon store's own lock, never inside it (its cleanup reads the settings).
    /// </summary>
    internal static readonly Lock IconCommit = new();

    internal static IResult PairData(HttpRequest req, ConfigStore cfg, RequestGate gate, int usbPort,
        System.Security.Cryptography.X509Certificates.X509Certificate2? lanCert, int lanPort)
    {
        var connection = req.HttpContext.Connection;
        // the Wi-Fi settings are read before the request is checked: a Disconnect that commits after the check must not
        // hand this request the replacement key (a phone that is still allowed gets it on its next try)
        var lan = cfg.Get().Lan;
        if (connection.LocalPort != usbPort ||
            !gate.PhoneAllowed(connection.LocalPort, req.IsHttps, req.Method, req.Path,
                req.Headers.Origin.ToString(), req.Headers.Authorization, req.Headers["X-PhoneBox-Device"].ToString()))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!lan.Enabled || lanCert is null) return Results.Json(new { enabled = false, pc = Environment.MachineName });
        return Results.Json(new
        {
            enabled = true,
            pc = Environment.MachineName,
            port = lanPort,
            token = lan.Token,
            fingerprint = Lan.Fingerprint(lanCert),
            hosts = Lan.Addresses(lan.ExtraHosts),
            macs = WakeOnLan.LocalMacs(),
        });
    }

    /// <summary>
    /// POST /api/pair/claim. Wi-Fi is checked again once the body has arrived, with the settings that answer the claim:
    /// a claim still waiting for its body when Wi-Fi is turned off is refused and does not use up the code.
    /// </summary>
    internal static async Task<IResult> ClaimPairingAsync(HttpRequest req, ConfigStore cfg, PairingCodes codes,
        System.Security.Cryptography.X509Certificates.X509Certificate2? lanCert, int lanPort, ILogger log, bool manualOnly = false, string? mode = null)
    {
        if (!cfg.Get().Lan.Enabled || lanCert is null || req.ContentLength is > 1024) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var remoteIp = req.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "local";
        var effectiveMode = mode ?? (manualOnly ? "manual" : "qr");
        if (effectiveMode == "qr")
        {
            var code = await PairingCodes.ReadClaimCodeAsync(req);
            var lan = cfg.Get().Lan;
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!lan.Enabled || code is null || !codes.Claim(code, nowMs))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            log.LogInformation("phone paired over Wi-Fi via QR ({Model})", req.Headers["X-PhoneBox-Model"].ToString());
            return Results.Json(new
            {
                enabled = true,
                method = "QR",
                pc = Environment.MachineName,
                port = lanPort,
                token = lan.Token,
                fingerprint = Lan.Fingerprint(lanCert),
                hosts = Lan.Addresses(lan.ExtraHosts),
                macs = WakeOnLan.LocalMacs(),
            });
        }

        var body = await PairingCodes.ReadClaimBodyAsync(req);
        var lanCfg = cfg.Get().Lan;
        if (!lanCfg.Enabled || body is null)
            return Results.StatusCode(StatusCodes.Status400BadRequest);

        var backoffMs = codes.GetManualBackoffMs();
        if (backoffMs > 0)
            await Task.Delay(backoffMs, req.HttpContext.RequestAborted);

        var serverFp = Lan.Fingerprint(lanCert);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // B-S1b: legacy requests containing only { code } (without clientNonce + clientProof or confirmProof)
        // are unconditionally rejected and NEVER issue a session token.
        if (!string.IsNullOrWhiteSpace(body.Code)
            && (string.IsNullOrWhiteSpace(body.ClientNonce) || string.IsNullOrWhiteSpace(body.ClientProof)))
        {
            codes.RejectLegacyManualCodeAttempt(now, remoteIp);
            return Results.Json(new { error = "Manual pairing requires PBKDF2-HMAC-SHA256 certificate proof and SAS confirmation" }, statusCode: StatusCodes.Status400BadRequest);
        }

        if (effectiveMode is "confirm" or "manual" && !string.IsNullOrWhiteSpace(body.ConfirmProof))
        {
            if (effectiveMode == "exchange")
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            if (!codes.ConfirmManual(body.ConfirmProof, now, remoteIp))
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            log.LogInformation("phone paired over Wi-Fi via manual code + SAS ({Model})", req.Headers["X-PhoneBox-Model"].ToString());
            return Results.Json(new
            {
                enabled = true,
                method = "manual code + SAS",
                pc = Environment.MachineName,
                port = lanPort,
                token = lanCfg.Token,
                fingerprint = serverFp,
                hosts = Lan.Addresses(lanCfg.ExtraHosts),
                macs = WakeOnLan.LocalMacs(),
            });
        }

        if (effectiveMode is "exchange" or "manual"
            && !string.IsNullOrWhiteSpace(body.ClientNonce)
            && !string.IsNullOrWhiteSpace(body.ClientProof))
        {
            var outcome = codes.ExchangeManual(body.ClientNonce, body.ClientProof, serverFp, now, remoteIp);
            if (!outcome.Ok)
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            return Results.Json(new
            {
                enabled = true,
                requiresConfirmation = true,
                serverNonce = outcome.ServerNonce,
                serverProof = outcome.ServerProof,
                pc = Environment.MachineName,
                port = lanPort,
                fingerprint = serverFp,
                hosts = Lan.Addresses(lanCfg.ExtraHosts),
                macs = WakeOnLan.LocalMacs(),
            });
        }

        codes.RejectLegacyManualCodeAttempt(now, remoteIp);
        return Results.StatusCode(StatusCodes.Status400BadRequest);
    }

    internal static bool IsInvalidActionId(string? id) =>
        string.IsNullOrWhiteSpace(id)
        || id.Length > SecurityRejectionLog.MaxFieldChars
        || id.Any(c => char.IsControl(c) || c == '\0');

    internal static bool HasForbiddenCommandParams(HttpRequest? req)
    {
        if (req is null) return false;
        if (req.ContentLength is > 0) return true;
        foreach (var key in req.Query.Keys)
        {
            if (key.Equals("cmd", StringComparison.OrdinalIgnoreCase)
                || key.Equals("command", StringComparison.OrdinalIgnoreCase)
                || key.Equals("args", StringComparison.OrdinalIgnoreCase)
                || key.Equals("script", StringComparison.OrdinalIgnoreCase)
                || key.Equals("shell", StringComparison.OrdinalIgnoreCase)
                || key.Equals("exec", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static bool LooksLikeRawCommand(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        return id.IndexOfAny([' ', '\t', ';', '|', '&', '$', '`', '>', '<', '/', '\\', '\n', '\r']) >= 0
            || id.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// POST /api/procs/kill (and /api/kill/{pid}). Requires a single-use server-issued challenge lease
    /// (<c>?arm=true</c> followed by <c>?lease=&lt;token&gt;</c>) and AllowKill enabled on an active page;
    /// every refusal is recorded in <see cref="SecurityRejectionLog"/>.
    /// </summary>
    internal static IResult KillProcessForPhone(AgentConfig cfg, ProcessMonitor procs, string? name, int? pid,
        string? lease = null, bool arm = false, SecurityRejectionLog? securityLog = null,
        ActionConfirmations? confirmations = null, string? clientIp = null, string? device = null)
    {
        var secLog = securityLog ?? SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfg.SecurityLogPath));
        var conf = confirmations ?? ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
        var callerDevice = string.IsNullOrWhiteSpace(device) ? (clientIp ?? "local") : device;

        if (name is not null && (name.Length > SecurityRejectionLog.MaxFieldChars || name.Any(c => char.IsControl(c) || c == '\0')))
        {
            secLog.Record($"proc:{name}", SecurityRejectionLog.InvalidActionId, clientIp, callerDevice, cfg, SecurityRejectionLog.ProcessKillRejected);
            return Results.Json(new KillResult(0, 0, "Invalid process name"), statusCode: StatusCodes.Status400BadRequest);
        }
        var targetId = pid is { } p ? $"pid:{p}" : !string.IsNullOrWhiteSpace(name) ? $"proc:{name.Trim()}" : "proc:unknown";
        if (!cfg.AllowKill())
        {
            secLog.Record(targetId, SecurityRejectionLog.KillDisabled, clientIp, callerDevice, cfg, SecurityRejectionLog.ProcessKillRejected);
            return Results.Json(new KillResult(0, 0, "Terminating processes is disabled in the settings"), statusCode: StatusCodes.Status403Forbidden);
        }
        if (pid is null && string.IsNullOrWhiteSpace(name))
        {
            secLog.Record(targetId, SecurityRejectionLog.UnknownAction, clientIp, callerDevice, cfg, SecurityRejectionLog.ProcessKillRejected);
            return Results.Json(new KillResult(0, 0, "no name given"), statusCode: StatusCodes.Status400BadRequest);
        }
        if (procs.IsProtectedTarget(name, pid))
        {
            secLog.Record(targetId, SecurityRejectionLog.ProtectedProcess, clientIp, callerDevice, cfg, SecurityRejectionLog.ProcessKillRejected);
            return Results.Json(new KillResult(0, 0, $"{targetId} is protected and cannot be terminated"), statusCode: StatusCodes.Status403Forbidden);
        }
        var leaseKey = $"kill:{targetId}";
        if (arm)
        {
            var issued = conf.Arm(leaseKey, callerDevice);
            return Results.Ok(new { armed = true, lease = issued, targetId, ttlMs = ActionConfirmations.DefaultTtlMs });
        }
        if (!conf.TryConsume(lease, leaseKey, callerDevice, out var killReason))
        {
            secLog.Record(targetId, killReason, clientIp, callerDevice, cfg, SecurityRejectionLog.ProcessKillRejected);
            return Results.Json(new { killed = 0, failed = 0, error = "Confirmation on the phone is required before terminating a process", reason = killReason, confirmRequired = true }, statusCode: StatusCodes.Status403Forbidden);
        }
        var r = pid is { } id ? procs.KillPid(id) : procs.Kill(name ?? "");
        if (r.Error?.Contains("protected", StringComparison.OrdinalIgnoreCase) == true)
        {
            secLog.Record(targetId, SecurityRejectionLog.ProtectedProcess, clientIp, callerDevice, cfg, SecurityRejectionLog.ProcessKillRejected);
            return Results.Json(r, statusCode: StatusCodes.Status403Forbidden);
        }
        return r.Killed > 0 ? Results.Json(r) : Results.Json(r, statusCode: StatusCodes.Status409Conflict);
    }

    /// <summary>
    /// POST /api/run/{id}. Why a shortcut failed stays in the agent log: an exception text can carry the configured
    /// command, its arguments, a key sequence or a working folder (Process.Start names the program and the folder).
    /// A refused value answers 400 with the agent's own reason (it names no configured text), and too many values for
    /// one key in a second answer 429. Destructive actions and terminal commands require a single-use server-issued
    /// challenge lease (<paramref name="arm"/> then <paramref name="lease"/>).
    /// </summary>
    internal static async Task<IResult> RunCommandWidgetForPhoneAsync(
        AgentConfig cfg,
        CommandRunner runner,
        string page,
        string widget,
        bool arm = false,
        string? lease = null,
        HttpContext? ctx = null,
        SecurityRejectionLog? securityLog = null,
        ActionConfirmations? confirmations = null,
        string? clientIp = null,
        string? device = null)
    {
        var (ip, dev, mismatch) = ctx is not null ? SecurityRejectionLog.ResolveAuthenticatedCaller(ctx) : (clientIp ?? "127.0.0.1", device ?? "local", false);
        var callerDevice = string.IsNullOrWhiteSpace(device) ? dev : device;
        var callerIp = string.IsNullOrWhiteSpace(clientIp) ? ip : clientIp;
        var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : (ctx?.Request.Headers["X-PhoneBox-Lease"].ToString().Trim() ?? "");
        var conf = confirmations ?? ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
        var secLog = securityLog ?? SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfg.SecurityLogPath));
        var targetId = $"{page}/{widget}";
        var leaseKey = UserCommandGate.FormatLeaseTarget("command-widget", targetId);

        if (mismatch)
        {
            secLog.Record(targetId, SecurityRejectionLog.InvalidOrExpiredConfirmation, callerIp, callerDevice, cfg, SecurityRejectionLog.CustomCommandRejected);
            return Results.Json(new
            {
                ok = false,
                error = Shortcuts.ConfirmationRequiredMessage,
                reason = SecurityRejectionLog.InvalidOrExpiredConfirmation,
                confirmRequired = true,
                confirmationRequired = true,
            }, statusCode: StatusCodes.Status428PreconditionRequired);
        }

        if (runner.GetSnapshot(page, widget) is null)
            return Results.NotFound();

        if (arm)
        {
            var issued = conf.Arm(leaseKey, callerDevice);
            return Results.Ok(new { ok = true, armed = true, lease = issued, challenge = issued, targetId, ttlMs = ActionConfirmations.DefaultTtlMs });
        }

        var (decision, res) = await runner.RunConfirmedAsync(page, widget, leaseToken, callerDevice, callerIp, conf, secLog);
        if (!decision.Approved)
        {
            var issuedChallenge = decision.ErrorCode == SecurityRejectionLog.MissingConfirmation
                ? conf.Arm(leaseKey, callerDevice)
                : null;
            return Results.Json(new
            {
                ok = false,
                error = decision.Message,
                reason = decision.ErrorCode,
                confirmRequired = true,
                confirmationRequired = true,
                lease = issuedChallenge,
                challenge = issuedChallenge,
                targetId,
                ttlMs = ActionConfirmations.DefaultTtlMs,
            }, statusCode: StatusCodes.Status428PreconditionRequired);
        }
        return res is not null ? Results.Json(res) : Results.NotFound();
    }

    internal static IResult RunShortcutForPhone(AgentConfig cfg, string id, ILogger log, PushStore push, AudioControl audio, bool hold = false,
        string? value = null, ValueRateGate? gate = null, string? lease = null, bool arm = false,
        SecurityRejectionLog? securityLog = null, ActionConfirmations? confirmations = null,
        string? clientIp = null, string? device = null, bool rawCommandAttempt = false,
        IUserCommandGate? userGate = null)
    {
        var secLog = securityLog ?? SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfg.SecurityLogPath));
        var conf = confirmations ?? ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
        var callerDevice = string.IsNullOrWhiteSpace(device) ? (clientIp ?? "local") : device;

        if (IsInvalidActionId(id))
        {
            secLog.Record(id, SecurityRejectionLog.InvalidActionId, clientIp, callerDevice, cfg, SecurityRejectionLog.QuickActionRejected);
            return Results.BadRequest(new { error = "Invalid shortcut identifier.", reason = SecurityRejectionLog.InvalidActionId });
        }
        if (rawCommandAttempt)
        {
            secLog.Record(id, SecurityRejectionLog.UnauthorizedCustomCommand, clientIp, callerDevice, cfg, SecurityRejectionLog.CustomCommandRejected);
            return Results.Json(new { error = "Custom commands must be defined on the computer; arbitrary command strings from the phone are refused.", reason = SecurityRejectionLog.UnauthorizedCustomCommand }, statusCode: StatusCodes.Status403Forbidden);
        }
        var sc = cfg.Shortcuts.FirstOrDefault(s => s.Id == id);
        if (sc is null)
        {
            var isRawCmd = LooksLikeRawCommand(id);
            var reason = isRawCmd ? SecurityRejectionLog.UnauthorizedCustomCommand : SecurityRejectionLog.UnknownAction;
            var evtType = isRawCmd ? SecurityRejectionLog.CustomCommandRejected : SecurityRejectionLog.QuickActionRejected;
            secLog.Record(id, reason, clientIp, callerDevice, cfg, evtType);
            return Results.Json(new
            {
                error = reason == SecurityRejectionLog.UnauthorizedCustomCommand
                    ? "Custom commands must be defined on the computer; arbitrary command strings from the phone are refused."
                    : "The requested shortcut is not defined on this computer.",
                reason,
            }, statusCode: StatusCodes.Status403Forbidden);
        }
        var target = sc;
        if (hold)
        {
            if (value is not null)
            {
                secLog.Record(id, SecurityRejectionLog.InvalidValue, clientIp, callerDevice, cfg, SecurityRejectionLog.QuickActionRejected);
                return Results.BadRequest(new { error = "A long press takes no value." });
            }
            if (sc.LongPress is null || cfg.Shortcuts.FirstOrDefault(s => s.Id == sc.LongPress) is not { } held)
            {
                secLog.Record(id, SecurityRejectionLog.UnknownAction, clientIp, callerDevice, cfg, SecurityRejectionLog.QuickActionRejected);
                return Results.BadRequest(new { error = $"Shortcut '{id}' has no long press.", reason = SecurityRejectionLog.UnknownAction });
            }
            target = held;
        }
        CheckedValue? number = null;
        if (value is not null)
        {
            if (ShortcutValues.Check(sc, value, out number) is { } refusal)
            {
                secLog.Record(id, SecurityRejectionLog.InvalidValue, clientIp, callerDevice, cfg, SecurityRejectionLog.QuickActionRejected);
                return Results.BadRequest(new { error = refusal });
            }
        }
        var leaseKey = hold ? $"shortcut:{id}:hold:{target.Id}" : $"shortcut:{target.Id}";
        if (arm)
        {
            var issued = conf.Arm(leaseKey, callerDevice);
            return Results.Ok(new { armed = true, lease = issued, challenge = issued, targetId = target.Id, ttlMs = ActionConfirmations.DefaultTtlMs });
        }
        var activeGate = userGate ?? UserCommandGate.Current;
        if (Shortcuts.RequiresConfirmation(cfg, target) && ReferenceEquals(activeGate, UserCommandGate.Shared))
        {
            if (!UserCommandGate.Shared.TryConsumeChallenge(leaseKey, lease, callerDevice, out var runReason, conf))
            {
                var evtType = Shortcuts.EventTypeFor(target);
                secLog.Record(target.Id, runReason, clientIp, callerDevice, cfg, evtType);
                var issuedChallenge = runReason == SecurityRejectionLog.MissingConfirmation
                    ? conf.Arm(leaseKey, callerDevice)
                    : null;
                return Results.Json(new
                {
                    error = Shortcuts.ConfirmationRequiredMessage,
                    reason = runReason,
                    confirmRequired = true,
                    confirmationRequired = true,
                    lease = issuedChallenge,
                    challenge = issuedChallenge,
                    targetId = target.Id,
                    ttlMs = ActionConfirmations.DefaultTtlMs,
                }, statusCode: StatusCodes.Status428PreconditionRequired);
            }
        }
        if (value is not null && !(gate ?? ValueRateGate.Shared).TryTake(id))
            return Results.Json(new { error = $"At most {ValueRateGate.PerSecond} values a second for one shortcut." }, statusCode: StatusCodes.Status429TooManyRequests);
        return Shortcuts.Run(cfg, id, log, push, audio, hold, number, confirmed: true, origin: "phone", gate: activeGate, lease: lease, device: callerDevice) is { } error
            ? Results.Problem(HintOrGeneric(error))
            : Results.Ok();
    }

    /// <summary>
    /// What the phone may see of a failed shortcut: an error can carry configured command text, so only the agent's own
    /// fixed hint (it tells the user what to do) goes through as it is; anything else becomes a generic message.
    /// </summary>
    internal static string HintOrGeneric(string error) =>
        error.Contains(KeySender.AccessibilityHint, StringComparison.Ordinal)
            ? KeySender.AccessibilityHint
            : "The shortcut failed. The agent log on the computer has the details.";
}
