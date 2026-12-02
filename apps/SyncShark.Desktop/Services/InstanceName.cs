using System.Security.Principal;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Builds the mutex and event names for one user, not merely one terminal session (R13).</summary>
public static class InstanceName
{
    private const string Product = "SyncSharkDesktop";

    /// <summary>The global mutex and event names for the current Windows user.</summary>
    public static (string Mutex, string Event) ForCurrentUser()
    {
        return ForUser(CurrentUserSid());
    }

    /// <summary>The global names for a given user SID; exposed so the scope can be tested without a second session.</summary>
    public static (string Mutex, string Event) ForUser(string sid)
    {
        var user = string.IsNullOrWhiteSpace(sid) ? "unknown" : sid;
        return ($@"Global\{Product}.{user}.SingleInstance", $@"Global\{Product}.{user}.Activate");
    }

    private static string CurrentUserSid()
    {
        try
        {
            return WindowsIdentity.GetCurrent().User?.Value ?? "unknown";
        }
        catch (PlatformNotSupportedException)
        {
            return "unknown";
        }
        catch (UnauthorizedAccessException)
        {
            return "unknown";
        }
    }
}
