using System.Security.Principal;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Builds the mutex and pipe names for one user, not merely one terminal session (R13).</summary>
public static class InstanceName
{
    /// <summary>The Desktop product name in per-user names and its local app-data folder.</summary>
    internal const string Product = "SyncSharkDesktop";

    /// <summary>The global mutex and pipe names for the current Windows user.</summary>
    public static (string Mutex, string Pipe) ForCurrentUser()
    {
        return ForUser(CurrentUserSid());
    }

    /// <summary>The global names for a given user SID; exposed so the scope can be tested without a second session.</summary>
    public static (string Mutex, string Pipe) ForUser(string sid)
    {
        var user = string.IsNullOrWhiteSpace(sid) ? "unknown" : sid;
        return ($@"Global\{Product}.{user}.SingleInstance", $"{Product}.{user}.Activate");
    }

    private static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new UnauthorizedAccessException();
    }
}
