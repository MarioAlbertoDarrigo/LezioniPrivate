using System.Diagnostics;

namespace PhoneBox.Agent;

/// <summary>
/// Bounded execution and centralized guarded launcher for internal OS system tools (<c>B3</c>).
/// Rejects network/media streaming binaries (<c>ffmpeg</c>, <c>ffplay</c>, <c>mpv</c>, <c>vlc</c>, <c>curl</c>,
/// <c>wget</c>, <c>nc</c>, <c>ncat</c>, <c>socat</c>, <c>telnet</c>, <c>ftp</c>, <c>ssh</c>, <c>scp</c>, <c>sftp</c>)
/// and rejects remote network URLs (<c>rtsp://</c>, <c>rtsps://</c>, <c>rtmp://</c>, <c>udp://</c>, <c>tcp://</c>,
/// <c>http://</c>, <c>https://</c>). User-defined commands use <see cref="UserCommandProcess"/> instead.
/// </summary>
internal static class ToolProcess
{
    private static readonly HashSet<string> BannedLocalToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ffmpeg", "ffplay", "mpv", "vlc", "cvlc",
        "curl", "wget", "nc", "ncat", "socat", "telnet", "ftp", "ssh", "scp", "sftp",
    };

    private static readonly string[] BannedStreamingSchemes =
    [
        "rtsp://", "rtsps://", "rtmp://", "rtmps://", "udp://", "tcp://",
    ];

    public static string? Find(string tool)
    {
        var names = OperatingSystem.IsWindows() ? new[] { tool + ".exe", tool } : [tool];
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(OperatingSystem.IsWindows() ? [] : new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin" });
        return dirs.SelectMany(d => names.Select(n => Path.Combine(d.Trim('"', ' '), n))).FirstOrDefault(File.Exists);
    }

    /// <summary>Creates a <see cref="ProcessStartInfo"/> for an internal local OS tool.</summary>
    public static ProcessStartInfo CreateLocalStartInfo(
        string? fileName = null,
        string? arguments = null,
        bool? useShellExecute = null,
        bool? createNoWindow = null,
        bool? redirectStandardOutput = null,
        bool? redirectStandardError = null,
        bool? redirectStandardInput = null,
        string? workingDirectory = null,
        IEnumerable<string>? argumentList = null)
    {
        var psi = fileName is null
            ? new ProcessStartInfo()
            : arguments is null
                ? new ProcessStartInfo(fileName)
                : new ProcessStartInfo(fileName, arguments);
        if (useShellExecute is { } useShell) psi.UseShellExecute = useShell;
        if (createNoWindow is { } noWin) psi.CreateNoWindow = noWin;
        if (redirectStandardOutput is { } redirOut) psi.RedirectStandardOutput = redirOut;
        if (redirectStandardError is { } redirErr) psi.RedirectStandardError = redirErr;
        if (redirectStandardInput is { } redirIn) psi.RedirectStandardInput = redirIn;
        if (workingDirectory is not null) psi.WorkingDirectory = workingDirectory;
        if (argumentList is not null)
        {
            foreach (var a in argumentList)
                psi.ArgumentList.Add(a);
        }
        return psi;
    }

    /// <summary>Validates and starts an internal local OS process (rejecting media/network streaming tools and remote URLs).</summary>
    public static Process? StartLocalProcess(ProcessStartInfo startInfo)
    {
        ValidateLocalSystemProcessStartInfo(startInfo);
        return Process.Start(startInfo);
    }

    public static void ValidateLocalSystemProcessStartInfo(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        var exeName = Path.GetFileNameWithoutExtension(startInfo.FileName ?? "");
        if (!string.IsNullOrEmpty(exeName) && BannedLocalToolNames.Contains(exeName))
            throw new NetworkGuard.NotLocalException($"Binary '{exeName}' must not be started through ToolProcess");

        CheckLocalArg(startInfo.FileName);
        CheckLocalArg(startInfo.Arguments);
        foreach (var arg in startInfo.ArgumentList)
            CheckLocalArg(arg);
    }

    private static void CheckLocalArg(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        foreach (var scheme in BannedStreamingSchemes)
        {
            if (text.Contains(scheme, StringComparison.OrdinalIgnoreCase))
                throw new NetworkGuard.NotLocalException($"Disallowed streaming URL scheme '{scheme}' in local process arguments");
        }
        var trimmed = text.Trim();
        if (!trimmed.Contains('\t')
            && !trimmed.Contains('\n')
            && (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains(" http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains(" https://", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("=http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("=https://", StringComparison.OrdinalIgnoreCase))
            && !trimmed.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            && !trimmed.Contains("localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new NetworkGuard.NotLocalException("Disallowed non-loopback HTTP(S) URL in local process arguments");
        }
    }

    internal sealed record Result(int ExitCode, string Output, string Error);

    public static Task<Result> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct) => RunAsync(start, timeout, ct, null);

    /// <param name="stdin">Text written to the program's standard input before it is closed; null leaves the input alone.</param>
    public static async Task<Result> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct, string? stdin)
    {
        ct.ThrowIfCancellationRequested();
        ValidateLocalSystemProcessStartInfo(start);
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.RedirectStandardInput = stdin is not null;
        start.WorkingDirectory = AppPaths.NeutralCwd;
        using var process = Process.Start(start) ?? throw new IOException("Could not start " + start.FileName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            if (stdin is not null)
            {
                // inside the deadline: a program that never reads its input must not hold the caller for ever
                try { await process.StandardInput.WriteAsync(stdin.AsMemory(), deadline.Token); await process.StandardInput.FlushAsync(deadline.Token); process.StandardInput.Close(); }
                catch (IOException) { } // the program ended before it read everything: its exit code says why
            }
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(output, error).WaitAsync(deadline.Token);
            return new Result(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            // bounded too: a child that outlived the kill could keep the pipes open
            try { await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) { }
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException(Path.GetFileName(start.FileName) + " timed out");
        }
        finally
        {
            // Process.Dispose leaves the redirected streams it handed out open until they are collected: a tool polled
            // every second (pactl, playerctl) would hold two pipes per call until the next GC
            Close(process.StandardOutput);
            Close(process.StandardError);
            if (start.RedirectStandardInput) Close(process.StandardInput);
        }
    }

    private static void Close(IDisposable stream)
    {
        try { stream.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }
}
