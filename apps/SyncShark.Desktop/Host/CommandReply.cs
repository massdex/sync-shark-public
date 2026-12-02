namespace Massdex.SyncShark.Desktop.Host;

/// <summary>A command's streams and observed delivery are independent of its terminal exit code.</summary>
public sealed record CommandReply(int ExitCode, string Stdout, string Stderr, ReplyState State = ReplyState.Received)
{
    /// <summary>The exact new identity from a successful pair creation, independent of display streams.</summary>
    public string? CreatedPairId { get; init; }

    /// <summary>Whether a received terminal reply reports success rather than refusal or unavailability.</summary>
    public bool Succeeded => ExitCode == 0 && State == ReplyState.Received;
}

/// <summary>Distinguishes delivery from the meaning of the returned exit code.</summary>
public enum ReplyState {
    /// <summary>The host returned an ordinary terminal reply.</summary>
    Received,
    /// <summary>The host received the request and declined it.</summary>
    Refused,
    /// <summary>The requested information is not available in this reply.</summary>
    Unavailable,
    /// <summary>Absence was established before the command was sent.</summary>
    NotSent,
    /// <summary>Delivery is uncertain and the command must not be replayed automatically.</summary>
    Lost }
