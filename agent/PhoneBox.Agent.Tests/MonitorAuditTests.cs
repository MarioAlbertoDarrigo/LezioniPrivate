using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>Regression tests for the monitor defects found in the 0.9.4 audit.</summary>
public sealed class MonitorAuditTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "phonebox-audit094-" + Guid.NewGuid().ToString("N"));
    public MonitorAuditTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private ConfigStore Config(object cfg)
    {
        var path = Path.Combine(_dir, $"config-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(cfg));
        return new ConfigStore(path);
    }

    // ------------------------------------------------------------------ 1. calendars sharing a name
    [Fact]
    public async Task CalendarsWithTheSameNameDoNotMultiplyEventsWhileAFeedFails()
    {
        using var server = TestPorts.Listen();
        var url = server.Prefixes.Single();
        var healthy = true;
        var day = DateTime.UtcNow.Date.AddDays(1);
        string Feed(string title) => "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:" + title + $"\r\nDTSTART:{day:yyyyMMdd}T090000Z\r\nDTEND:{day:yyyyMMdd}T093000Z\r\nSUMMARY:" + title + "\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        var loop = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await server.GetContextAsync(); } catch { return; }
                if (!healthy) ctx.Response.StatusCode = 503;
                else await ctx.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Feed(ctx.Request.Url!.AbsolutePath.Trim('/'))));
                ctx.Response.Close();
            }
        });

        // "Add calendar" in the settings creates entries with an empty name, so two unnamed feeds are the normal case
        var cfg = Config(new { calendars = new[] { new { name = "", url = url + "work" }, new { name = "", url = url + "home" } } });
        var monitor = new CalendarMonitor(cfg, NullLogger<CalendarMonitor>.Instance);
        var refresh = typeof(CalendarMonitor).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Task Refresh() => (Task)refresh.Invoke(monitor, [cfg.Get().Calendars, CancellationToken.None])!;

        await Refresh();
        Assert.Equal(["home", "work"], monitor.Snapshot().Events.Select(e => e.Title).Order());

        healthy = false;                       // the network drops (laptop asleep, Wi-Fi down) for half an hour
        for (var i = 0; i < 3; i++) await Refresh();
        server.Close(); // not Stop(): Stop() then Dispose() re-binds the port on macOS and can hit "Address already in use"

        Assert.Equal(2, monitor.Snapshot().Errors.Count);
        Assert.Equal(2, monitor.Snapshot().Events.Count);
        Assert.Equal(["home", "work"], monitor.Snapshot().Events.Select(e => e.Title).Order());
    }

    // ------------------------------------------------------------------ 2. charge guard
    [Fact]
    public async Task ChargeGuardKeepsTryingToRestoreThePowerAfterAFailedSwitchOn()
    {
        using var server = TestPorts.Listen();
        var plugReachable = true;
        var calls = new List<string>();
        var loop = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await server.GetContextAsync(); } catch { return; }
                lock (calls) calls.Add(ctx.Request.Url!.AbsolutePath);
                if (!plugReachable) ctx.Response.StatusCode = 503;
                ctx.Response.Close();
            }
        });
        var cfg = Config(new
        {
            homeAssistant = new { url = server.Prefixes.Single().TrimEnd('/'), token = "secret" },
            charge = new { enabled = true, min = 50, max = 80, method = "ha", entity = "switch.phone_plug" },
        });
        var guard = new ChargeGuard(cfg, new HomeAssistant(cfg, NullLogger<HomeAssistant>.Instance),
            new PushStore(NullLogger<PushStore>.Instance, Path.Combine(_dir, "data.json")), new AudioControl(), NullLogger<ChargeGuard>.Instance);
        var charge = cfg.Get().Charge;

        Assert.Null(await guard.Switch(charge, "off"));        // 80 % reached: the plug is switched off
        plugReachable = false;                                  // Home Assistant restarts / the network drops
        Assert.NotNull(await guard.Switch(charge, "on"));      // the phone went silent: "on" is attempted and fails
        server.Close(); // not Stop(): Stop() then Dispose() re-binds the port on macOS and can hit "Address already in use"

        var status = JsonSerializer.SerializeToElement(guard.Status());
        var power = status.GetProperty("power").GetString();
        var switchedAt = status.GetProperty("switchedAt").GetInt64();
        // the plug is still off, so the guard has to keep asking for "on" (phone silent: r == null)
        Assert.Equal("on", ChargeGuard.Decide(charge, null, switchedAt + 30_000, power, switchedAt));
    }

    [Fact]
    public void ProcessDetailLocksAgentProcess()
    {
        var selfProc = System.Diagnostics.Process.GetCurrentProcess();
        var pid = selfProc.Id;
        var procMon = new ProcessMonitor(NullLogger<ProcessMonitor>.Instance);
        var detail = procMon.Detail(selfProc.ProcessName);
        var inst = Assert.Single(detail.Instances, i => i.Pid == pid);
        Assert.Null(inst.Session);
        Assert.True(inst.Locked);
        if (detail.Instances.All(i => i.Locked)) Assert.True(detail.Locked);
    }

    [Fact]
    public void ColdProcessIconDoesNotCacheNullAndShortenArgsHandlesTabSeparators()
    {
        var procMon = new ProcessMonitor(NullLogger<ProcessMonitor>.Instance);
        const string missing = "missing-proc-f390";
        Assert.Null(procMon.Icon(missing));
        var iconsField = typeof(ProcessMonitor).GetField("_icons", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var iconsDict = (System.Collections.Concurrent.ConcurrentDictionary<string, byte[]?>)iconsField.GetValue(procMon)!;
        Assert.False(iconsDict.ContainsKey(missing));

        Assert.Equal("--daemon", ProcessMonitor.ShortenArgs("tool.exe\t--daemon"));
        Assert.Equal("--port 9000", ProcessMonitor.ShortenArgs("\"C:\\Program Files\\My App\\tool.exe\"\t--port 9000"));
        Assert.Null(ProcessMonitor.ShortenArgs("tool.exe"));
    }

    // ------------------------------------------------------------------ 5. Windows time zone names without ICU (run with DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1)
}
