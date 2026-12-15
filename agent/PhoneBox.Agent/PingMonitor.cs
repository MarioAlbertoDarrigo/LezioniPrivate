namespace PhoneBox.Agent;

public sealed record PingSnapshot(string Host, double? Ms, double? AvgMs, double LossPct);

/// <summary>
/// Measures internet latency to <see cref="PingConfig.Host"/> (empty by default) every 5 s; reports the 5-minute
/// average and packet loss. An empty host turns it off (no packets, no snapshot).
/// </summary>
public sealed class PingMonitor(ConfigStore? config = null) : BackgroundService
{
    internal const string DefaultHost = "";
    private readonly Queue<double?> _samples = new();
    private volatile PingSnapshot? _snap;
    private string? _host;

    public PingSnapshot? Snapshot()
    {
        var snapshot = _snap;
        return snapshot is not null && snapshot.Host == CurrentHost() ? snapshot : null;
    }

    private string? CurrentHost() => config is null ? DefaultHost : config.Get().Ping.Host;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var host = CurrentHost();
            if (host != _host)
            {
                // a new target (or none): the average and the loss must not mix two hosts
                _host = host;
                _samples.Clear();
                _snap = null;
            }
            if (!string.IsNullOrEmpty(host) && NetworkGuard.IsAllowed(config?.Get(), host))
                Sample(await PingOnce(host, config?.Get(), ct), host);
            await Task.Delay(5000, ct);
        }
    }

    internal static Task<double?> PingOnce(
        string host,
        AgentConfig? cfg = null,
        CancellationToken ct = default,
        Func<string, CancellationToken, Task<System.Net.IPAddress[]>>? resolve = null) =>
        NetworkGuard.SendPingAsync(host, NetworkGuard.IsInternetAllowed(cfg), 2000, resolve, ct);

    internal void Sample(double? ms, string host)
    {
        _samples.Enqueue(ms);
        while (_samples.Count > 60) _samples.Dequeue();
        var ok = _samples.Where(s => s is not null).Select(s => s!.Value).ToList();
        _snap = new PingSnapshot(host, ms, ok.Count > 0 ? Math.Round(ok.Average(), 1) : null,
            Math.Round(100.0 * (_samples.Count - ok.Count) / _samples.Count, 1));
    }
}
