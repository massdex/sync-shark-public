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

    public PersonalLiteralScan(string[] patterns)
    {
        this.patterns = Array.ConvertAll(patterns ?? Array.Empty<string>(),
            pattern => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled));
    }

    public static string[] Decode(byte[] bytes) => new[] {
        Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes), Encoding.BigEndianUnicode.GetString(bytes)
    };

    /// <summary>Includes the relative path even when the file contains no text.</summary>
    public bool Matches(string relative, string text)
    {
        var candidate = relative + "\n" + text;
        // shortcut: normalize quoted addition and adjacency; extend if another assembly form is observed.
        var joined = quotedJoin.Replace(candidate, "");
        foreach (var pattern in patterns)
            if (pattern.IsMatch(candidate) || pattern.IsMatch(joined)) return true;
        return false;
    }

    // Both proof producers emit disjoint spans in source order.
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
    public bool OnlyMatchesWithin(string candidate, List<(int Start, int End)> spans, string[] alwaysRefuse)
    {
        var removed = new List<(int At, int Total)>();
        int total = 0;
        string joined = quotedJoin.Replace(candidate, match => {
            int at = match.Index - total;
            total += match.Length;
            removed.Add((at, total));
            return "";
        });
        foreach (var pattern in new PersonalLiteralScan(alwaysRefuse).patterns)
            if (pattern.IsMatch(joined) || pattern.IsMatch(candidate)) return false;
        int Original(int position) {
            int low = 0, high = removed.Count;
            while (low < high) {
                int mid = low + (high - low) / 2;
                if (removed[mid].At <= position) low = mid + 1; else high = mid;
            }
            return position + (low == 0 ? 0 : removed[low - 1].Total);
        }
        bool approved = false;
        foreach (var text in removed.Count == 0 ? new[] { candidate } : new[] { candidate, joined }) {
            foreach (var pattern in patterns) foreach (Match match in pattern.Matches(text)) {
                int start = match.Index, end = start + match.Length - 1;
                if (match.Length == 0) return false;
                if (!ReferenceEquals(text, candidate)) { start = Original(start); end = Original(end); }
                if (!WithinProvenSpan(spans, start, end)) return false;
                approved = true;
            }
        }
        return approved;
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
