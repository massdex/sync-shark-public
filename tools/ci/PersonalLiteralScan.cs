using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>Matches supplied personal-data patterns against paths and decoded file bytes.</summary>
public sealed class PersonalLiteralScan
{
    private static readonly Regex quotedJoin = new(@"(['""])\s*\+?\s*\1");
    private readonly Regex[] patterns;

    /// <summary>Compiles the supplied private and built-in patterns for a scan.</summary>
    public PersonalLiteralScan(string[] patterns)
    {
        this.patterns = Array.ConvertAll(patterns ?? Array.Empty<string>(),
            pattern => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled));
    }

    /// <summary>Decodes Git or file bytes in the encodings the guard recognizes.</summary>
    public static string[] Decode(byte[] bytes) => new[] {
        Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes), Encoding.BigEndianUnicode.GetString(bytes)
    };

    /// <summary>Decodes a stream in the same encodings into one buffer after its path, and says where each view lies.</summary>
    // Preserve BOMs as data, just like Encoding.GetString. A private regex may cross any read or view boundary.
    public static char[] Decode(Stream stream, string path, out Range[] views)
    {
        var size = checked((int)stream.Length);
        // UTF-8 produces at most one char per byte, UTF-16 one per pair including an odd final byte.
        var chars = new char[checked(path.Length + 3 + size + size + (size & 1))];
        path.AsSpan().CopyTo(chars);
        int end = path.Length;
        var encodings = new Encoding[] { new UTF8Encoding(false), new UnicodeEncoding(false, false), new UnicodeEncoding(true, false) };
        views = new Range[encodings.Length];
        for (int i = 0; i < encodings.Length; i++) {
            chars[end++] = '\n';
            stream.Position = 0;
            using var reader = new StreamReader(stream, encodings[i], detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            int count = reader.ReadBlock(chars, end, chars.Length - end);
            views[i] = end..(end + count);
            end += count;
        }
        return chars;
    }

    /// <summary>Checks changed index entries, not any subsequently edited working files.</summary>
    public bool MatchesStaged(string root)
    {
        var rows = Encoding.UTF8.GetString(ReadGit(root, "diff", "--cached", "--raw", "-z", "--no-abbrev", "--no-renames", "--diff-filter=AMT")).Split('\0');
        for (int i = 0; i < rows.Length - 1; i += 2)
        {
            var header = rows[i].Split(' ');
            if (header.Length != 5 || i + 1 >= rows.Length - 1) throw new IOException("Invalid staged entry.");
            var path = rows[i + 1];
            // A gitlink names a commit in another repository rather than a staged blob.
            if (header[1] == "160000") { if (Matches(path, "")) return true; continue; }
            if (Matches(path, string.Join("\n", Decode(ReadGit(root, "cat-file", "blob", header[3]))))) return true;
        }
        return false;
    }

    private static byte[] ReadGit(string root, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = root,
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("Cannot start Git.");
        var error = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using var bytes = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(bytes);
        process.WaitForExit();
        error.GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new IOException("Cannot read staged Git data.");
        return bytes.ToArray();
    }

    /// <summary>Includes the relative path even when the file contains no text.</summary>
    public bool Matches(string relative, string text)
    {
        var candidate = new char[checked(relative.Length + 1 + text.Length)];
        relative.AsSpan().CopyTo(candidate);
        candidate[relative.Length] = '\n';
        text.AsSpan().CopyTo(candidate.AsSpan(relative.Length + 1));
        return MatchesInPlace(candidate);
    }

    private static int Join(Span<char> candidate, List<(int At, int Total)> removed = null)
    {
        int src = 0, dst = 0;
        foreach (var match in quotedJoin.EnumerateMatches(candidate)) {
            candidate[src..match.Index].CopyTo(candidate[dst..]);
            dst += match.Index - src;
            src = match.Index + match.Length;
            removed?.Add((dst, src - dst));
        }
        if (src != 0) candidate[src..].CopyTo(candidate[dst..]);
        return dst + candidate.Length - src;
    }

    /// <summary>Checks a buffer as written and with adjacent quoted pieces joined; joining overwrites the buffer.</summary>
    public bool MatchesInPlace(Span<char> candidate)
    {
        foreach (var pattern in patterns) if (pattern.IsMatch(candidate)) return true;
        int length = Join(candidate);
        if (length < candidate.Length)
            foreach (var pattern in patterns) if (pattern.IsMatch(candidate[..length])) return true;
        return false;
    }

    /// <summary>Whether an interval lies inside one proven span; both producers emit disjoint spans in source order.</summary>
    public static bool WithinProvenSpan(List<(int Start, int End)> spans, int start, int endInclusive)
    {
        int low = 0, high = spans?.Count ?? 0;
        while (low < high) {
            int mid = low + (high - low) / 2;
            var span = spans[mid];
            if (start < span.Start) high = mid;
            else if (start >= span.End) low = mid + 1;
            else return endInclusive < span.End;
        }
        return false;
    }

    /// <summary>Maps normalized matches back to their complete source interval, including removed quotes.</summary>
    public bool OnlyMatchesWithin(Span<char> candidate, List<(int Start, int End)> spans, string[] alwaysRefuse)
    {
        var removed = new List<(int At, int Total)>();
        var builtIn = new PersonalLiteralScan(alwaysRefuse).patterns;
        int Original(int position) {
            int low = 0, high = removed.Count;
            while (low < high) {
                int mid = low + (high - low) / 2;
                if (removed[mid].At <= position) low = mid + 1; else high = mid;
            }
            return position + (low == 0 ? 0 : removed[low - 1].Total);
        }
        bool approved = false;
        bool Check(ReadOnlySpan<char> text, bool joined) {
            foreach (var pattern in builtIn) if (pattern.IsMatch(text)) return false;
            foreach (var pattern in patterns) foreach (var match in pattern.EnumerateMatches(text)) {
                int start = match.Index, end = start + match.Length - 1;
                if (match.Length == 0) return false;
                if (joined) { start = Original(start); end = Original(end); }
                if (!WithinProvenSpan(spans, start, end)) return false;
                approved = true;
            }
            return true;
        }
        if (!Check(candidate, false)) return false;
        int length = Join(candidate, removed);
        return (removed.Count == 0 || Check(candidate[..length], true)) && approved;
    }

    /// <summary>Standalone checks use the same decoding and matcher as an in-memory export.</summary>
    public static string[] Scan(string root, FileInfo[] files, string[] patterns)
    {
        var matcher = new PersonalLiteralScan(patterns);
        var findings = new List<string>();
        foreach (var file in files)
        {
            var relative = file.FullName.Substring(root.Length);
            if (matcher.Matches(relative, string.Join("\n", Decode(File.ReadAllBytes(file.FullName)))))
                findings.Add(relative);
        }
        return findings.ToArray();
    }
}
