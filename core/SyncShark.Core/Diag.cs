namespace SyncShark.Core;

// Diagnostic-only instrumentation (investigator-829, throwaway). No product path reads it; Sink is null in production.
public static class Diag
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> Counts = [];
    private static string? last;
    private static long suppressed;
    public static Action<string>? Sink;
    public static volatile string CurrentCase = "";

    public static bool Enabled => Sink != null;

    public static void Reset()
    {
        lock (Gate) { Counts.Clear(); last = null; suppressed = 0; }
    }

    public static void Note(string message)
    {
        var sink = Sink;
        if (sink == null) return;
        lock (Gate)
        {
            if (message == last) { suppressed++; return; }
            if (suppressed > 0) { sink(last + " [x" + (suppressed + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "]"); suppressed = 0; }
            last = message;
        }
        try { sink(message); } catch { }
    }

    public static void NoteCapped(string key, string message)
    {
        if (Sink == null) return;
        lock (Gate)
        {
            Counts.TryGetValue(key, out var n);
            if (n >= 25) return;
            Counts[key] = n + 1;
        }
        Note(message);
    }
}
