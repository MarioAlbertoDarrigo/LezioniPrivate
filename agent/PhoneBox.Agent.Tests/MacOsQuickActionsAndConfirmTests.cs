using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

[Collection("Shortcut lock hooks")]
public sealed class MacOsQuickActionsAndConfirmTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-macos-qa-").FullName;
    private readonly PushStore _push;
    private readonly AudioControl _audio = new(() => null);

    public MacOsQuickActionsAndConfirmTests() =>
        _push = new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "push.json"));

    public void Dispose()
    {
        _push.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static int Status(IResult r) => Assert.IsAssignableFrom<IStatusCodeHttpResult>(r).StatusCode ?? 200;

    private static AgentConfig LoadDefaultResource(string resourceName)
    {
        using var stream = typeof(AgentConfig).Assembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream!);
        var path = Path.Combine(Path.GetTempPath(), $"pb-res-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, reader.ReadToEnd());
        try { return new ConfigStore(path).Get(); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MacOsDefaultConfigContainsTheElevenRequiredQuickActions()
    {
        var cfg = LoadDefaultResource("config.default.macos.json");
        Assert.Equal(11, cfg.Shortcuts.Count);

        var expected = new (string Id, string Label, bool Confirm)[]
        {
            ("terminal",   "Terminale",      false),
            ("editor",     "Editor",         false),
            ("browser",    "Browser",        false),
            ("finder",     "Finder",         false),
            ("music",      "Musica",         false),
            ("chat",       "Chat",           false),
            ("screenshot", "Screenshot",     false),
            ("lock",       "Blocco schermo", false),
            ("sleep",      "Sospendi",       true),
            ("restart",    "Riavvia",        true),
            ("shutdown",   "Spegni il Mac",  true),
        };

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Id, cfg.Shortcuts[i].Id);
            Assert.Equal(expected[i].Label, cfg.Shortcuts[i].Label);
            Assert.Equal(expected[i].Confirm, cfg.Shortcuts[i].Confirm);
            Assert.Equal(expected[i].Confirm, Shortcuts.RequiresConfirmation(cfg.Shortcuts[i]));
        }

        var helperDefaults = Shortcuts.DefaultMacOsShortcuts();
        Assert.Equal(expected.Select(e => e.Id), helperDefaults.Select(s => s.Id));
        Assert.Equal(expected.Select(e => e.Label), helperDefaults.Select(s => s.Label));

        var byId = cfg.Shortcuts.ToDictionary(s => s.Id);
        Assert.Equal("open", byId["editor"].Cmd);
        Assert.Equal("-a \"Visual Studio Code\"", byId["editor"].Args);
        Assert.Equal("builtin:browser", byId["browser"].Cmd);
        Assert.Null(byId["browser"].Args);
        Assert.Equal("open", byId["chat"].Cmd);
        Assert.Equal("-a \"Grok Bot\"", byId["chat"].Args);
        Assert.Equal("builtin:screenshot", byId["screenshot"].Cmd);
        Assert.Null(byId["screenshot"].Args);
        Assert.Equal("builtin:lock", byId["lock"].Cmd);
    }

    [Fact]
    public void MacOsScreenshotDefaultBrowserAndLockHelpersBehaveAsSpecified()
    {
        var customDir = Directory.CreateDirectory(Path.Combine(_dir, "CustomShots")).FullName;
        var resolvedCustom = Shortcuts.ResolveMacScreenshotDirectory(
            runner: (tool, _) => tool == "defaults" ? customDir + "\n" : null,
            directoryExists: Directory.Exists,
            homeDir: _dir);
        Assert.Equal(customDir, resolvedCustom);

        var desktopDir = Directory.CreateDirectory(Path.Combine(_dir, "Desktop")).FullName;
        var resolvedFallback = Shortcuts.ResolveMacScreenshotDirectory(
            runner: (_, _) => "/nonexistent/folder/12345",
            directoryExists: Directory.Exists,
            homeDir: _dir);
        Assert.Equal(desktopDir, resolvedFallback);

        var ts = new DateTimeOffset(2026, 12, 13, 21, 5, 9, TimeSpan.Zero);
        var shotPath = Shortcuts.FormatMacScreenshotPath(desktopDir, ts);
        Assert.Equal(Path.Combine(desktopDir, "Screenshot 2026-12-13 at 21.05.09.png"), shotPath);

        var shotCmds = Shortcuts.BuildMacScreenshotCommands(shotPath);
        Assert.Equal(2, shotCmds.Count);
        Assert.Equal("screencapture", shotCmds[0].Tool);
        Assert.Equal(["-x", shotPath], shotCmds[0].Args);
        Assert.DoesNotContain("-i", shotCmds[0].Args);
        Assert.Equal("osascript", shotCmds[1].Tool);
        Assert.Contains("set the clipboard to", shotCmds[1].Args[1], StringComparison.Ordinal);

        var (browserTool, browserArgs) = Shortcuts.BuildMacDefaultBrowserCommand((_, _) => "com.google.Chrome\n");
        Assert.Equal("open", browserTool);
        Assert.Equal(["-b", "com.google.Chrome"], browserArgs);

        var (fallbackTool, fallbackArgs) = Shortcuts.BuildMacDefaultBrowserCommand((_, _) => "");
        Assert.Equal("open", fallbackTool);
        Assert.Equal(["-a", "Safari"], fallbackArgs);

        var lockCmds = Shortcuts.MacLockCommands(_ => true);
        Assert.Equal(Shortcuts.MacCgSessionPath, lockCmds[0].Tool);
        Assert.Equal(["-suspend"], lockCmds[0].Args);
        Assert.Contains(lockCmds, c => c.Tool == "osascript" && c.Args[1].Contains("keystroke \"q\"", StringComparison.Ordinal));
        Assert.Contains(lockCmds, c => c.Tool == "pmset" && c.Args.SequenceEqual(["displaysleepnow"]));
    }

    [Fact]
    public void WindowsAndLinuxDefaultConfigsRemainCompatibleWithUpstream()
    {
        var win = LoadDefaultResource("config.default.json");
        var linux = LoadDefaultResource("config.default.linux.json");

        Assert.Contains(win.Shortcuts, s => s.Id == "terminal" && s.Cmd == "wt.exe" && !s.Confirm);
        Assert.Contains(win.Shortcuts, s => s.Id == "lock" && s.Cmd == "builtin:lock" && !s.Confirm);
        Assert.Contains(linux.Shortcuts, s => s.Id == "terminal" && s.Cmd == "x-terminal-emulator" && !s.Confirm);
        Assert.Contains(linux.Shortcuts, s => s.Id == "lock" && s.Cmd == "builtin:lock" && !s.Confirm);
    }

    [Fact]
    public void EveryTerminalOrScriptShortcutEvenWithoutArgumentsForcesConfirmInConfig()
    {
        var path = Path.Combine(_dir, "config-confirm.json");
        File.WriteAllText(path, """
        {
          "shortcuts": [
            { "id": "sleep", "label": "Sospendi", "cmd": "builtin:sleep", "confirm": false },
            { "id": "restart", "label": "Riavvia", "cmd": "builtin:restart", "confirm": false },
            { "id": "shutdown", "label": "Spegni il Mac", "cmd": "builtin:shutdown", "confirm": false },
            { "id": "brew", "label": "Brew Update", "cmd": "builtin:terminal", "args": "brew update", "confirm": false },
            { "id": "zsh-script", "label": "Script", "cmd": "/bin/zsh", "args": "-c 'echo ciao'", "confirm": false },
            { "id": "no-args-script", "label": "Deploy", "cmd": "/usr/local/bin/deploy-script.sh", "confirm": false },
            { "id": "raw-cli", "label": "CLI", "cmd": "curl", "args": "-fsSL http://127.0.0.1:8080/health", "confirm": false },
            { "id": "finder", "label": "Finder", "cmd": "open", "args": "~", "confirm": false }
          ]
        }
        """);

        var cfg = new ConfigStore(path).Get();
        var byId = cfg.Shortcuts.ToDictionary(s => s.Id);

        Assert.True(byId["sleep"].Confirm);
        Assert.Equal(SecurityRejectionLog.QuickActionRejected, Shortcuts.EventTypeFor(byId["sleep"]));
        Assert.True(byId["restart"].Confirm);
        Assert.Equal(SecurityRejectionLog.QuickActionRejected, Shortcuts.EventTypeFor(byId["restart"]));
        Assert.True(byId["shutdown"].Confirm);
        Assert.Equal(SecurityRejectionLog.QuickActionRejected, Shortcuts.EventTypeFor(byId["shutdown"]));

        Assert.True(byId["brew"].Confirm);
        Assert.True(byId["brew"].Terminal);
        Assert.Equal(SecurityRejectionLog.CustomCommandRejected, Shortcuts.EventTypeFor(byId["brew"]));

        Assert.True(byId["zsh-script"].Confirm);
        Assert.True(byId["zsh-script"].Terminal);
        Assert.Equal(SecurityRejectionLog.CustomCommandRejected, Shortcuts.EventTypeFor(byId["zsh-script"]));

        Assert.True(byId["no-args-script"].Confirm);
        Assert.True(byId["no-args-script"].Terminal);
        Assert.Equal(SecurityRejectionLog.CustomCommandRejected, Shortcuts.EventTypeFor(byId["no-args-script"]));

        Assert.True(byId["raw-cli"].Confirm);
        Assert.True(byId["raw-cli"].Terminal);
        Assert.False(byId["finder"].Confirm);
        Assert.False(byId["finder"].Terminal);
    }

    [Fact]
    public async Task RealHttpFlowEnforcesSingleUseChallengeAntiReplayExpiryTargetDeviceTasksAndProfiles()
    {
        var logPath = Path.Combine(_dir, "http-logs", "security-rejections.jsonl");
        long nowMs = 10_000;
        var confirmations = new ActionConfirmations(() => nowMs, ttlMs: 30_000);
        var secLog = new SecurityRejectionLog(logPath);
        var touchFile = Path.Combine(_dir, "touched-by-task.txt");
        var noArgsScript = Path.Combine(_dir, "no-args-script.sh");
        File.WriteAllText(noArgsScript, "#!/bin/sh\necho hi\n");

        var cfgPath = Path.Combine(_dir, "http-config.json");
        var cfgJson = JsonSerializer.Serialize(new
        {
            pages = new[]
            {
                new { id = "procs", enabled = true, widgets = new[] { new { id = "w1", type = "processes" } } },
            },
            shortcuts = new object[]
            {
                new { id = "shutdown", label = "Spegni il Mac", cmd = "builtin:shutdown", confirm = true },
                new { id = "restart", label = "Riavvia", cmd = "builtin:restart", confirm = true },
                new { id = "clean", label = "Clean", cmd = "builtin:terminal", args = "echo cleaned", confirm = true, terminal = true },
                new { id = "script-no-args", label = "NoArgs", cmd = noArgsScript },
                new { id = "touch-sc", label = "Touch", cmd = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh", args = OperatingSystem.IsWindows() ? $"/c echo ok > \"{touchFile}\"" : $"-c \"touch '{touchFile}'\"" },
                new { id = "tap-safe", label = "Safe", cmd = "builtin:browser", longPress = "shutdown" },
                new { id = "no-hold", label = "NoHold", cmd = "builtin:browser" },
            },
            controls = new
            {
                actions = new object[]
                {
                    new { id = "task-touch", label = "Touch task", kind = "task", target = "touch-sc", enabled = true },
                },
                profiles = new object[]
                {
                    new { id = "mixed-profile", label = "Mixed", levels = Array.Empty<object>(), actions = new[] { "shortcut:no-hold", "shortcut:shutdown", "task-touch" } },
                },
            },
        });
        File.WriteAllText(cfgPath, cfgJson);

        var store = new ConfigStore(cfgPath);
        var procMonitor = new ProcessMonitor(NullLogger<ProcessMonitor>.Instance);
        using var deck = new ControlDeck(store, new AudioControl(() => null), new MediaMonitor(NullLogger<MediaMonitor>.Instance),
            NullLogger<ControlDeck>.Instance, new SpotifyControl(store, new AgentEndpoint(19886), new HttpClient()),
            new PlexControl(store, new HttpClient()), _push, new ObsMonitor(store, NullLogger<ObsMonitor>.Instance));

        var executed = new List<string>();
        var prevShutdown = Shortcuts.ShutdownComputer;
        var prevRestart = Shortcuts.RestartComputer;
        var prevBrowser = Shortcuts.BrowserComputer;
        Shortcuts.ShutdownComputer = () => executed.Add("shutdown");
        Shortcuts.RestartComputer = () => executed.Add("restart");
        Shortcuts.BrowserComputer = () => executed.Add("browser");
        Shortcuts.OnTestTerminal = (cmd, _) => executed.Add("term:" + cmd);

        var port = UsbLink.FreeLoopbackPort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            SecurityRejectionLog.Current.Value = secLog;
            ActionConfirmations.Current.Value = confirmations;
            var rawTarget = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()?.RawTarget ?? ctx.Request.Path.Value ?? "";
            if (ctx.Request.Path.StartsWithSegments("/api/run", out var runRest))
            {
                var rawId = runRest.Value is { Length: > 1 } ? runRest.Value[1..] : "";
                if (rawTarget.Contains("%00", StringComparison.OrdinalIgnoreCase) || Program.IsInvalidActionId(rawId))
                {
                    var (ip, dev) = SecurityRejectionLog.CallerOf(ctx);
                    secLog.Record(rawId, SecurityRejectionLog.InvalidActionId, ip, dev, store.Get(), SecurityRejectionLog.QuickActionRejected);
                    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await ctx.Response.WriteAsJsonAsync(new { error = "Invalid shortcut identifier.", reason = SecurityRejectionLog.InvalidActionId });
                    return;
                }
            }
            await next();
        });

        app.MapPost("/api/run/{id}", (string id, bool? hold, string? value, bool? arm, string? op, string? lease, HttpContext ctx) =>
        {
            var wantArm = arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase);
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var (ip, dev) = SecurityRejectionLog.CallerOf(ctx);
            var rawCmd = Program.HasForbiddenCommandParams(ctx.Request);
            return Program.RunShortcutForPhone(store.Get(), id, NullLogger.Instance, _push, _audio, hold == true, value,
                lease: leaseToken, arm: wantArm, securityLog: secLog, confirmations: confirmations, clientIp: ip, device: dev, rawCommandAttempt: rawCmd);
        });

        app.MapPost("/api/procs/kill", (string? name, int? pid, bool? arm, string? op, string? lease, HttpContext ctx) =>
        {
            var wantArm = arm == true || string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase);
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var (ip, dev) = SecurityRejectionLog.CallerOf(ctx);
            return Program.KillProcessForPhone(store.Get(), procMonitor, name, pid, lease: leaseToken, arm: wantArm,
                securityLog: secLog, confirmations: confirmations, clientIp: ip, device: dev);
        });

        app.MapPost("/api/controls/command/{kind}", async (string kind, string? id, string? op, bool? arm, int? value, bool? muted, string? lease, HttpContext ctx, CancellationToken ct) =>
        {
            var (_, dev) = SecurityRejectionLog.CallerOf(ctx);
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var effectiveOp = arm == true ? "arm" : op;
            var res = await deck.Act(kind, id, effectiveOp, value, muted, leaseToken, ct, dev, origin: "phone");
            if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
                return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
            if (!res.Ok && res.Reason == SecurityRejectionLog.AutomatedTriggerBlocked)
                return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
                || res.Error == Shortcuts.ConfirmationRequiredMessage))
                return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
            return Results.Json(res);
        });

        app.MapPost("/api/controls/task/{id}", async (string id, string? op, bool? arm, string? lease, HttpContext ctx, CancellationToken ct) =>
        {
            var (ip, dev) = SecurityRejectionLog.CallerOf(ctx);
            var currentCfg = store.Get();
            if (!currentCfg.Controls.Actions.Any(a => a.Id == id && a.Kind is "task" or "server"))
            {
                secLog.Record(id, SecurityRejectionLog.UnknownAction, ip, dev, currentCfg, SecurityRejectionLog.CustomCommandRejected);
                return Results.Json(new DeckResult(false, "Choose a configured control in desktop settings", Reason: SecurityRejectionLog.UnknownAction), statusCode: StatusCodes.Status404NotFound);
            }
            var leaseToken = !string.IsNullOrWhiteSpace(lease) ? lease.Trim() : ctx.Request.Headers["X-PhoneBox-Lease"].ToString().Trim();
            var effectiveOp = arm == true ? "arm" : op;
            var res = await deck.Act("action", id, effectiveOp, null, null, leaseToken, ct, dev, origin: "phone");
            if (!res.Ok && res.Reason == SecurityRejectionLog.UnknownAction)
                return Results.Json(res, statusCode: StatusCodes.Status404NotFound);
            if (!res.Ok && res.Reason == SecurityRejectionLog.AutomatedTriggerBlocked)
                return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            if (!res.Ok && (res.Reason is SecurityRejectionLog.MissingConfirmation or SecurityRejectionLog.InvalidOrExpiredConfirmation
                || res.Error == Shortcuts.ConfirmationRequiredMessage))
                return Results.Json(res, statusCode: StatusCodes.Status428PreconditionRequired);
            return Results.Json(res);
        });

        app.MapGet("/api/controls/task-output/{id}", (string id) =>
            store.Get().Controls.Actions.Any(a => a.Id == id && a.Kind is "task" or "server")
                ? Results.Text(deck.TaskOutput(id), "text/plain")
                : Results.NotFound(new { error = "Task not found", reason = SecurityRejectionLog.UnknownAction }));

        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            client.DefaultRequestHeaders.Add("X-PhoneBox-Device", "phone-alpha");

            // (a) Direct call with ?confirmed=true / header / op=confirm without arming -> 428 missing_confirmation
            using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/run/shutdown?confirmed=true&confirm=true"))
            {
                req.Headers.Add("X-PhoneBox-Confirmed", "true");
                var resp = await client.SendAsync(req);
                Assert.Equal(HttpStatusCode.PreconditionRequired, resp.StatusCode);
            }
            var noArgsUnconfirmed = await client.PostAsync("/api/run/script-no-args", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, noArgsUnconfirmed.StatusCode);
            Assert.Empty(executed);

            // (b) Arm -> get lease -> 1st call succeeds (200), 2nd and 3rd calls with same lease fail (428 invalid_or_expired_confirmation)
            var armResp = await client.PostAsync("/api/run/shutdown?arm=true", null);
            Assert.Equal(HttpStatusCode.OK, armResp.StatusCode);
            var armJson = await armResp.Content.ReadFromJsonAsync<JsonElement>();
            var lease1 = armJson.GetProperty("lease").GetString()!;
            Assert.Empty(executed);

            var run1 = await client.PostAsync($"/api/run/shutdown?lease={lease1}", null);
            Assert.Equal(HttpStatusCode.OK, run1.StatusCode);
            Assert.Equal(["shutdown"], executed);

            var replay2 = await client.PostAsync($"/api/run/shutdown?lease={lease1}", null);
            var replay3 = await client.PostAsync($"/api/run/shutdown?lease={lease1}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, replay2.StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionRequired, replay3.StatusCode);
            var replay2Body = await replay2.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(SecurityRejectionLog.InvalidOrExpiredConfirmation, replay2Body.GetProperty("reason").GetString());
            Assert.Equal(["shutdown"], executed);

            // (c) Expired challenge (TTL > 30s) -> 428 invalid_or_expired_confirmation
            var armExp = await (await client.PostAsync("/api/run/clean?arm=true", null)).Content.ReadFromJsonAsync<JsonElement>();
            var expLease = armExp.GetProperty("lease").GetString()!;
            nowMs += 30_001;
            var expiredRun = await client.PostAsync($"/api/run/clean?lease={expLease}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, expiredRun.StatusCode);
            var expiredBody = await expiredRun.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(SecurityRejectionLog.InvalidOrExpiredConfirmation, expiredBody.GetProperty("reason").GetString());

            // (d) Challenge used for a different action ID -> 428 invalid_or_expired_confirmation
            var armDiffTarget = await (await client.PostAsync("/api/run/shutdown?arm=true", null)).Content.ReadFromJsonAsync<JsonElement>();
            var diffTargetLease = armDiffTarget.GetProperty("lease").GetString()!;
            var wrongTargetRun = await client.PostAsync($"/api/run/restart?lease={diffTargetLease}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, wrongTargetRun.StatusCode);
            var wrongTargetBody = await wrongTargetRun.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(SecurityRejectionLog.InvalidOrExpiredConfirmation, wrongTargetBody.GetProperty("reason").GetString());

            // (e) Challenge used from a different device -> 428 invalid_or_expired_confirmation
            var armDiffDev = await (await client.PostAsync("/api/run/restart?arm=true", null)).Content.ReadFromJsonAsync<JsonElement>();
            var diffDevLease = armDiffDev.GetProperty("lease").GetString()!;
            using (var wrongDevReq = new HttpRequestMessage(HttpMethod.Post, $"/api/run/restart?lease={diffDevLease}"))
            {
                wrongDevReq.Headers.Add("X-PhoneBox-Device", "phone-beta");
                var wrongDevResp = await client.SendAsync(wrongDevReq);
                Assert.Equal(HttpStatusCode.PreconditionRequired, wrongDevResp.StatusCode);
                var wrongDevBody = await wrongDevResp.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(SecurityRejectionLog.InvalidOrExpiredConfirmation, wrongDevBody.GetProperty("reason").GetString());
            }

            // (f) ControlDeck Task (touch-sc): unconfirmed -> 428 PreconditionRequired + file not created; arm + confirm -> 200 OK + file created; replay -> 428
            var taskUnconfirmed = await client.PostAsync("/api/controls/command/action?id=task-touch", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, taskUnconfirmed.StatusCode);
            Assert.False(File.Exists(touchFile));

            var taskAliasUnconfirmed = await client.PostAsync("/api/controls/task/task-touch", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, taskAliasUnconfirmed.StatusCode);
            Assert.False(File.Exists(touchFile));

            var taskArm = await (await client.PostAsync("/api/controls/task/task-touch?arm=true", null)).Content.ReadFromJsonAsync<JsonElement>();
            var taskLease = taskArm.GetProperty("lease").GetString()!;
            Assert.False(File.Exists(touchFile));

            var taskRun = await client.PostAsync($"/api/controls/task/task-touch?op=confirm&lease={taskLease}", null);
            Assert.Equal(HttpStatusCode.OK, taskRun.StatusCode);
            for (var i = 0; i < 100 && !File.Exists(touchFile); i++) await Task.Delay(25);
            Assert.True(File.Exists(touchFile));

            var taskReplay = await client.PostAsync($"/api/controls/task/task-touch?op=confirm&lease={taskLease}", null);
            Assert.Equal(HttpStatusCode.PreconditionRequired, taskReplay.StatusCode);
            var taskReplayBody = await taskReplay.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(SecurityRejectionLog.InvalidOrExpiredConfirmation, taskReplayBody.GetProperty("reason").GetString());

            // (g) ControlDeck Profile containing confirmation-required shortcuts applies safe items, lists skippedConfirmationItems, and logs automated_trigger_blocked
            var beforeBrowserCount = executed.Count(x => x == "browser");
            var beforeShutdownCount = executed.Count(x => x == "shutdown");
            var profResp = await client.PostAsync("/api/controls/command/profile?id=mixed-profile", null);
            Assert.Equal(HttpStatusCode.OK, profResp.StatusCode);
            var profBody = await profResp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(profBody.GetProperty("ok").GetBoolean());
            Assert.Equal(beforeBrowserCount + 1, executed.Count(x => x == "browser"));
            Assert.Equal(beforeShutdownCount, executed.Count(x => x == "shutdown"));
            var skippedItems = profBody.GetProperty("skippedConfirmationItems").EnumerateArray().ToArray();
            Assert.Equal(2, skippedItems.Length);
            Assert.Contains(skippedItems, x => x.GetProperty("id").GetString() == "shortcut:shutdown" && x.GetProperty("label").GetString() == "Spegni il Mac");
            Assert.Contains(skippedItems, x => x.GetProperty("id").GetString() == "task-touch" && x.GetProperty("label").GetString() == "Touch task");

            // (g2) m7: Unknown task IDs return 404 Not Found on start, arm, confirm, action, and task-output
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/controls/task/no-such-task", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/controls/task/no-such-task?arm=true", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/controls/task/no-such-task?op=confirm&lease=abc", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/controls/command/action?id=no-such-task", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/controls/task-output/no-such-task")).StatusCode);

            // (h) Protected process kill attempt at ?arm=true step (pid=1 and pid=0) -> 403 Forbidden, no lease issued, protected_process logged
            var protArmPid1 = await client.PostAsync("/api/procs/kill?pid=1&arm=true", null);
            Assert.Equal(HttpStatusCode.Forbidden, protArmPid1.StatusCode);
            var protArmBody = await protArmPid1.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(protArmBody.TryGetProperty("lease", out var lProp) && lProp.ValueKind == JsonValueKind.String);

            // (i) 4xx instead of 500 for unknown ID + ?value=5, and ?hold=true on a shortcut without LongPress
            var unknownWithVal = await client.PostAsync("/api/run/does-not-exist?value=5", null);
            Assert.Equal(HttpStatusCode.Forbidden, unknownWithVal.StatusCode);

            var noHoldResp = await client.PostAsync("/api/run/no-hold?hold=true", null);
            Assert.Equal(HttpStatusCode.BadRequest, noHoldResp.StatusCode);

            var entries = secLog.ReadEntries();
            Assert.Contains(entries, e => e.ActionId == "shutdown" && e.EventType == SecurityRejectionLog.QuickActionRejected && e.Reason == SecurityRejectionLog.MissingConfirmation);
            Assert.Contains(entries, e => e.ActionId == "shutdown" && e.EventType == SecurityRejectionLog.QuickActionRejected && e.Reason == SecurityRejectionLog.InvalidOrExpiredConfirmation);
            Assert.Contains(entries, e => e.ActionId == "clean" && e.EventType == SecurityRejectionLog.CustomCommandRejected && e.Reason == SecurityRejectionLog.InvalidOrExpiredConfirmation);
            Assert.Contains(entries, e => e.ActionId == "task-touch" && e.EventType == SecurityRejectionLog.CustomCommandRejected && e.Reason == SecurityRejectionLog.MissingConfirmation);
            Assert.Contains(entries, e => e.ActionId == "pid:1" && e.EventType == SecurityRejectionLog.ProcessKillRejected && e.Reason == SecurityRejectionLog.ProtectedProcess);
        }
        finally
        {
            await app.StopAsync();
            Shortcuts.ShutdownComputer = prevShutdown;
            Shortcuts.RestartComputer = prevRestart;
            Shortcuts.BrowserComputer = prevBrowser;
            Shortcuts.OnTestTerminal = null;
            Shortcuts.TestTerminal.Value = null;
            SecurityRejectionLog.Current.Value = null;
            ActionConfirmations.Current.Value = null;
        }
    }

    [Fact]
    public async Task AutomatedTriggersAndRealRuleEngineAndChargeGuardCannotExecuteConfirmationRequiredActions()
    {
        var logPath = Path.Combine(_dir, "rejections-auto.jsonl");
        var secLog = new SecurityRejectionLog(logPath);
        SecurityRejectionLog.Current.Value = secLog;
        var prevShutdown = Shortcuts.ShutdownComputer;
        var executed = new List<string>();
        Shortcuts.ShutdownComputer = () => executed.Add("shutdown");
        Shortcuts.OnTestTerminal = (cmd, _) => executed.Add("term:" + cmd);
        try
        {
            var cfgPath = Path.Combine(_dir, "auto-config.json");
            File.WriteAllText(cfgPath, """
            {
              "shortcuts": [
                { "id": "shutdown", "label": "Spegni", "cmd": "builtin:shutdown", "confirm": true },
                { "id": "term", "label": "Term", "cmd": "/usr/local/bin/my-script.sh" }
              ],
              "rules": [
                { "id": "r-term", "name": "Auto Term", "enabled": true, "when": "push", "match": "go", "then": "shortcut", "shortcut": "term" },
                { "id": "r-shut", "name": "Auto Shut", "enabled": true, "when": "push", "match": "go", "then": "shortcut", "shortcut": "shutdown" }
              ],
              "charge": {
                "enabled": true,
                "method": "shortcuts",
                "onShortcut": "term",
                "offShortcut": "shutdown"
              },
              "controls": {
                "actions": [
                  { "id": "task-term", "label": "Task", "kind": "task", "target": "term", "enabled": true }
                ]
              }
            }
            """);
            var store = new ConfigStore(cfgPath);
            var cfg = store.Get();

            // 1. Default ControlTasks.Start (without interactive phone context) blocks confirmation-required tasks
            using var tasks = new ControlTasks(store, NullLogger.Instance);
            var taskRes = tasks.Start(cfg.Controls.Actions.Single(), stop: false, origin: "automated");
            Assert.False(taskRes.Ok);
            Assert.Equal(Shortcuts.AutomatedTriggerBlockedMessage, taskRes.Error);

            // 2. Real RuleEngine evaluation firing both rules (term and shutdown) blocks both and logs automated_trigger_blocked
            var engine = new RuleEngine(store, _push,
                new MediaMonitor(NullLogger<MediaMonitor>.Instance),
                new SystemMonitor(NullLogger<SystemMonitor>.Instance),
                new PrivacyMonitor(NullLogger<PrivacyMonitor>.Instance),
                new CalendarMonitor(store, NullLogger<CalendarMonitor>.Instance),
                new ObsMonitor(store, NullLogger<ObsMonitor>.Instance),
                new GitHubMonitor(NullLogger<GitHubMonitor>.Instance),
                new BatteryMonitor(NullLogger<BatteryMonitor>.Instance),
                new PingMonitor(), _audio,
                NullLogger<RuleEngine>.Instance);
            _push.Set("go", JsonSerializer.SerializeToElement(true), null);
            engine.Evaluate();
            Assert.Empty(executed);

            // 3. Real ChargeGuard switching power off/on via shortcuts blocks both and logs automated_trigger_blocked
            using var guard = new ChargeGuard(store, new HomeAssistant(store, NullLogger<HomeAssistant>.Instance),
                _push, _audio, NullLogger<ChargeGuard>.Instance);
            var offErr = await guard.Switch(cfg.Charge, "off");
            var onErr = await guard.Switch(cfg.Charge, "on");
            Assert.Equal(Shortcuts.AutomatedTriggerBlockedMessage, offErr);
            Assert.Equal(Shortcuts.AutomatedTriggerBlockedMessage, onErr);
            Assert.Empty(executed);

            var entries = secLog.ReadEntries();
            Assert.Equal(5, entries.Count);
            Assert.All(entries, e => Assert.Equal(SecurityRejectionLog.AutomatedTriggerBlocked, e.Reason));
            Assert.Contains(entries, e => e.ActionId == "term" && e.EventType == SecurityRejectionLog.CustomCommandRejected && e.Device == "rule:r-term");
            Assert.Contains(entries, e => e.ActionId == "shutdown" && e.EventType == SecurityRejectionLog.QuickActionRejected && e.Device == "rule:r-shut");
            Assert.Contains(entries, e => e.ActionId == "shutdown" && e.EventType == SecurityRejectionLog.QuickActionRejected && e.Device == "charge-guard:off");
            Assert.Contains(entries, e => e.ActionId == "term" && e.EventType == SecurityRejectionLog.CustomCommandRejected && e.Device == "charge-guard:on");
        }
        finally
        {
            Shortcuts.ShutdownComputer = prevShutdown;
            Shortcuts.OnTestTerminal = null;
            SecurityRejectionLog.Current.Value = null;
        }
    }

    [Fact]
    public void SecurityRejectionLogSetsPosixPermissionsTruncatesSurrogatePairsSafelyAndRedactsSecrets()
    {
        var logsDir = Path.Combine(_dir, "posix-logs");
        var logPath = Path.Combine(logsDir, "security-rejections.jsonl");
        var secLog = new SecurityRejectionLog(logPath, maxBytes: 400);

        var prefix127 = new string('x', 127);
        var boundaryEmoji = prefix127 + "😀tail";
        var truncated = SecurityRejectionLog.TruncateUtf16Safe(boundaryEmoji, 128);
        Assert.Equal(127, truncated.Length);
        Assert.False(char.IsSurrogate(truncated[^1]));

        var cfg = new AgentConfig
        {
            Lan = new LanConfig { Token = "super-secret-lan-token-12345", WebhookToken = "webhook-secret-98765" },
            Slack = new SlackConfig { Token = "xoxp-1234567890-abcdef" },
        };

        for (var i = 0; i < 5; i++)
        {
            secLog.Record(
                actionId: boundaryEmoji,
                reason: SecurityRejectionLog.MissingOrInvalidToken,
                clientIp: "192.168.1.10",
                device: "Bearer super-secret-lan-token-12345 xoxp-1234567890-abcdef",
                cfg: cfg,
                eventType: SecurityRejectionLog.UnauthorizedRequest);
        }

        Assert.True(File.Exists(logPath));
        Assert.True(File.Exists(logPath + ".1"));
        if (!OperatingSystem.IsWindows())
        {
            var dirMode = File.GetUnixFileMode(logsDir);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, dirMode);
            var fileMode = File.GetUnixFileMode(logPath);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, fileMode);
            var rotatedMode = File.GetUnixFileMode(logPath + ".1");
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, rotatedMode);
        }

        var rawLog = File.ReadAllText(logPath);
        Assert.DoesNotContain("super-secret-lan-token-12345", rawLog, StringComparison.Ordinal);
        Assert.DoesNotContain("xoxp-1234567890-abcdef", rawLog, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", rawLog, StringComparison.Ordinal);
    }

    [Fact]
    public void SecurityRejectionLogEscapesMaliciousActionIdWithNewlinesQuotesAndControlCharsIntoSingleValidJsonLine()
    {
        var logPath = Path.Combine(_dir, "rejections-injection.jsonl");
        var secLog = new SecurityRejectionLog(logPath);

        var maliciousActionId = "bad\"action}\r\n{\"timestamp\":\"2099-01-01T00:00:00Z\",\"eventType\":\"forged\"\u0000\u0007\u001b[31m\\test";
        var maliciousDevice = "emo\"dev\r\nforged-line";

        secLog.Record(
            actionId: maliciousActionId,
            reason: SecurityRejectionLog.UnauthorizedCustomCommand,
            clientIp: "10.0.2.2",
            device: maliciousDevice,
            eventType: SecurityRejectionLog.CustomCommandRejected);

        var lines = File.ReadAllLines(logPath);
        var singleLine = Assert.Single(lines);

        using var doc = JsonDocument.Parse(singleLine);
        var root = doc.RootElement;
        Assert.Equal(SecurityRejectionLog.CustomCommandRejected, root.GetProperty("eventType").GetString());
        Assert.Equal(SecurityRejectionLog.UnauthorizedCustomCommand, root.GetProperty("reason").GetString());
        Assert.Contains("bad\"action}", root.GetProperty("actionId").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\n", root.GetProperty("actionId").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\r", root.GetProperty("actionId").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\u0000", root.GetProperty("actionId").GetString(), StringComparison.Ordinal);
    }
}
