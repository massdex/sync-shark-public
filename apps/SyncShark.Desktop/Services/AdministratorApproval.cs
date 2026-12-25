using System.Diagnostics;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Runs the administrator approval of the installed setup module, in a Windows PowerShell without a window.</summary>
internal sealed class AdministratorApproval(string tools)
{
    internal const string Module = "SyncShark.Registration.psm1", Function = "Invoke-SyncSharkApproval";

    /// <summary>The approval of the installation this Desktop runs from.</summary>
    internal static AdministratorApproval Installed { get; } = new(Path.Combine(AppContext.BaseDirectory, "tools"));

    /// <summary>Whether something of the approval is missing, after asking the user for it when <paramref name="request"/> is set.
    /// A copy that setup did not install has nothing to approve.</summary>
    internal async Task<bool> IsMissing(bool request)
    {
        if (!File.Exists(Path.Combine(tools, Module))) return false;
        // The module is named from its own folder, so no character of the path can end the command.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = tools };
        // The module path of a PowerShell 7 that started the Desktop hides the modules of Windows PowerShell.
        start.Environment.Remove("PSModulePath");
        foreach (var word in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
            $"Import-Module ./{Module}; {Function}" + (request ? " -Request" : string.Empty) }) start.ArgumentList.Add(word);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? bool.Parse(await output)
            : throw new InvalidOperationException(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed), new InvalidOperationException(await error));
    }
}
