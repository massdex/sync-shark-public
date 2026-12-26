using System.Net;

namespace SyncShark.Core.Contracts;

/// <summary>A read that Dropbox refused, or did not answer in time (then without a status), and what that means for who asked.</summary>
public class RefusedReadException(string message, Exception? inner, HttpStatusCode? status, WriteResult reply)
    : HttpRequestException(message, inner, status)
{
    /// <summary>Whether asking again may help, and the wait Dropbox asked for.</summary>
    public WriteResult Reply { get; } = reply;
}
