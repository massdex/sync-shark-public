using System.Net;

namespace SyncShark.Dropbox;

/// <summary>A refused read with Dropbox's answer for the log and the wait it asked for.</summary>
internal sealed class DropboxRefusedException(string message, HttpStatusCode? status,
    WriteResult reply, string answer, TimeSpan? wait, Exception? inner = null)
    : RefusedReadException(message, inner, status, reply)
{
    internal string Answer { get; } = answer;
    internal TimeSpan? Wait { get; } = wait;
}
