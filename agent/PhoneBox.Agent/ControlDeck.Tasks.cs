using System.Diagnostics;
using System.Text;

namespace PhoneBox.Agent;

/// <summary>Tracks only processes started by a configured Control Deck task (<c>B8-1</c>).</summary>
internal sealed class ControlTasks(ConfigStore config, ILogger log, IUserCommandGate? gate = null) : IDisposable
{
    private sealed class Job
    {
        public readonly CancellationTokenSource Stop = new();
        public string State = "Starting";
        public string Output = "";
        public Task? Work;
    }
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Job> _jobs = [];
    public string State(string id) { lock (_gate) return _jobs.TryGetValue(id, out var job) ? job.State : "Not started"; }
    public string Output(string id) { lock (_gate) return _jobs.TryGetValue(id, out var job) ? job.Output : "No task output"; }
    public DeckResult Start(DeckAction action, bool stop, string? op = null, string? lease = null, string? device = null, bool automated = true, string? origin = null, IUserCommandGate? gateOverride = null)
    {
        lock (_gate)
        {
            if (stop)
            {
                if (!_jobs.TryGetValue(action.Id, out var current) || current.Work?.IsCompleted != false) return new(false, "This task is not running");
                current.Stop.Cancel(); return new(true);
            }
            var cfgNow = config.Get();
            var activeGate = gateOverride ?? gate ?? UserCommandGate.Current;
            var secLog = SecurityRejectionLog.Current.Value ?? new SecurityRejectionLog(AppPaths.ResolveSecurityLogPath(cfgNow.SecurityLogPath));
            var normKind = (action.Kind ?? "task").Trim().ToLowerInvariant();
            if (normKind is "power" or "power-arm")
            {
                secLog.Record(action.Id, SecurityRejectionLog.UnauthorizedCustomCommand, device: device, cfg: cfgNow, eventType: SecurityRejectionLog.QuickActionRejected);
                return new(false, "Power controls are only available through the dedicated power control endpoints", Reason: SecurityRejectionLog.UnauthorizedCustomCommand);
            }
            var shortcut = cfgNow.Shortcuts.FirstOrDefault(s => s.Id == action.Target);
            var isInteractivePhone = !automated
                && (string.Equals(origin, "phone", StringComparison.OrdinalIgnoreCase)
                    || (origin is null && (!string.IsNullOrWhiteSpace(op) || !string.IsNullOrWhiteSpace(lease))));
            if (shortcut is not null && !isInteractivePhone && Shortcuts.RequiresConfirmation(cfgNow, shortcut) && ReferenceEquals(activeGate, UserCommandGate.Shared))
            {
                // When invoked without an explicit interactive phone context (or without arm/lease parameters),
                // automated triggers are blocked and direct unconfirmed starts are rejected.
                var reason = automated && string.IsNullOrWhiteSpace(op) && string.IsNullOrWhiteSpace(lease) && string.Equals(origin, "automated", StringComparison.OrdinalIgnoreCase)
                    ? SecurityRejectionLog.AutomatedTriggerBlocked
                    : (automated && origin is null && string.IsNullOrWhiteSpace(op) && string.IsNullOrWhiteSpace(lease)
                        ? SecurityRejectionLog.MissingConfirmation
                        : SecurityRejectionLog.AutomatedTriggerBlocked);
                var msg = reason == SecurityRejectionLog.AutomatedTriggerBlocked ? Shortcuts.AutomatedTriggerBlockedMessage : Shortcuts.ConfirmationRequiredMessage;
                var evtType = Shortcuts.EventTypeFor(shortcut);
                secLog.Record(reason == SecurityRejectionLog.AutomatedTriggerBlocked ? shortcut.Id : action.Id, reason, "127.0.0.1", device ?? ("deck-task:" + action.Id), cfgNow, evtType);
                return new(false, msg, Reason: reason);
            }
            if (shortcut is null)
            {
                secLog.Record(action.Id, SecurityRejectionLog.UnknownAction, device: device, cfg: cfgNow, eventType: SecurityRejectionLog.CustomCommandRejected);
                return new(false, "Choose an executable shortcut for this task", Reason: SecurityRejectionLog.UnknownAction);
            }
            if (shortcut.Cmd.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(shortcut.Cmd.Trim(), "builtin:terminal", StringComparison.OrdinalIgnoreCase))
            {
                secLog.Record(action.Id, SecurityRejectionLog.UnauthorizedCustomCommand, device: device, cfg: cfgNow, eventType: SecurityRejectionLog.QuickActionRejected);
                return new(false, "Choose an executable shortcut for this task", Reason: SecurityRejectionLog.UnauthorizedCustomCommand);
            }
            if (Shortcuts.RequiresConfirmation(cfgNow, shortcut) && ReferenceEquals(activeGate, UserCommandGate.Shared))
            {
                var confirmations = ActionConfirmations.Current.Value ?? ActionConfirmations.Shared;
                var leaseTarget = $"task:{action.Id}";
                if (string.Equals(op, "arm", StringComparison.OrdinalIgnoreCase))
                    return new(true, Lease: confirmations.Arm(leaseTarget, device));
                if (!UserCommandGate.Shared.TryConsumeChallenge(leaseTarget, lease, device, out var failureReason, confirmations))
                {
                    var evtType = Shortcuts.EventTypeFor(shortcut);
                    secLog.Record(action.Id, failureReason, device: device, cfg: cfgNow, eventType: evtType);
                    var challenge = failureReason == SecurityRejectionLog.MissingConfirmation
                        ? confirmations.Arm(leaseTarget, device)
                        : null;
                    return new(false, Shortcuts.ConfirmationRequiredMessage, Lease: challenge, Reason: failureReason);
                }
            }
            if (_jobs.TryGetValue(action.Id, out var previous) && previous.Work?.IsCompleted == false) return new(false, "This task is already running");
            previous?.Stop.Dispose();
            var job = new Job(); _jobs[action.Id] = job;
            job.Work = Run(job, action.Id, shortcut, action.Kind == "server" ? TimeSpan.FromHours(24) : TimeSpan.FromMinutes(30), activeGate, lease, device, cfgNow);
            return job.State == "Failed to start" ? new(false, "The configured task could not be started") : new(true);
        }
    }

    /// <summary>Cancels a running task or server job if still active without failing when stopped.</summary>
    public void StopIfRunning(string id)
    {
        lock (_gate)
        {
            if (_jobs.TryGetValue(id, out var current) && current.Work?.IsCompleted == false)
                current.Stop.Cancel();
        }
    }
    private async Task Run(Job job, string taskId, Shortcut shortcut, TimeSpan timeout, IUserCommandGate activeGate, string? lease, string? device, AgentConfig cfgNow)
    {
        var start = activeGate.CreateStartInfo(shortcut.Cmd, shortcut.Args ?? "",
            useShellExecute: false, createNoWindow: true, redirectStandardOutput: true, redirectStandardError: true,
            workingDirectory: shortcut.Cwd ?? AppPaths.NeutralCwd);
        try
        {
            using var process = activeGate.ExecuteApproved("deck-task", taskId, start, lease, device, shortcut, cfgNow) ?? throw new IOException("Could not start configured task");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(job.Stop.Token);
            deadline.CancelAfter(timeout);
            using var drain = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var output = new StringBuilder(); var outputGate = new object();
            async Task Read(StreamReader reader)
            {
                var buffer = new char[2048];
                try
                {
                    int count;
                    while ((count = await reader.ReadAsync(buffer, drain.Token)) > 0)
                        lock (outputGate)
                        {
                            output.Append(buffer, 0, count); if (output.Length > 65536) output.Remove(0, output.Length - 65536);
                            lock (_gate) job.Output = output.ToString();
                        }
                }
                catch (OperationCanceledException) when (drain.IsCancellationRequested) { }
            }
            var stdout = Read(process.StandardOutput); var stderr = Read(process.StandardError);
            lock (_gate) job.State = "Running";
            try
            {
                await process.WaitForExitAsync(deadline.Token);
                // A daemon child can inherit a pipe after its parent exits; do not wait forever for that pipe.
                drain.CancelAfter(TimeSpan.FromSeconds(1));
                await Task.WhenAll(stdout, stderr);
                lock (_gate) { job.State = process.ExitCode == 0 ? "Completed" : $"Failed ({process.ExitCode})"; job.Output = output.ToString(); }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
                await Task.WhenAll(stdout, stderr);
                lock (_gate) { job.State = job.Stop.IsCancellationRequested ? "Stopped" : "Timed out"; job.Output = output.ToString(); }
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "Configured Control Deck task failed"); lock (_gate) job.State = "Failed to start"; }
    }
    public void Dispose()
    {
        lock (_gate) foreach (var job in _jobs.Values) job.Stop.Cancel();
    }
    public async Task StopAsync()
    {
        Task[] work;
        lock (_gate) { foreach (var job in _jobs.Values) job.Stop.Cancel(); work = _jobs.Values.Select(j => j.Work).OfType<Task>().ToArray(); }
        try { await Task.WhenAll(work).WaitAsync(TimeSpan.FromSeconds(8)); } catch (TimeoutException) { }
    }
}
