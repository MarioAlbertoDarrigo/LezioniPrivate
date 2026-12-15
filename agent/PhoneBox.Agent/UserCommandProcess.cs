using System.Diagnostics;

namespace PhoneBox.Agent;

/// <summary>
/// Dedicated process launcher for explicit user-defined commands configured on the PC (Shortcuts, Command widgets,
/// Control Deck tasks, and user-initiated browser/game launches) (<c>Bloccante 3</c>).
/// Unlike internal integrations (<see cref="ToolProcess"/> and <see cref="NetworkGuard"/>), user-defined commands are
/// authored locally on the computer and are not filtered by command content (e.g. <c>curl</c>, <c>ssh</c>, or URLs).
/// </summary>
internal static class UserCommandProcess
{
    public static ProcessStartInfo CreateStartInfo(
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

    public static Process? Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        return Process.Start(startInfo);
    }
}
