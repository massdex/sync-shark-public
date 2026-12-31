using System.Globalization;
using System.Text;
namespace SyncShark.Core.Contracts;
/// <summary>Encodes log events as tab-separated fields and decodes their escape sequences.</summary>
public static class LogLine
{
    /// <summary>The record kinds of an effect on an item and of a step of the engine's own work.</summary>
    public const string EffectKind = "Effect", StageKind = "Stage";
    /// <summary>The step that opens a pair's log: its detail is the connection ID of the account whose history the log holds.</summary>
    public const string LogAccount = nameof(LogAccount);
    /// <summary>The operation that brings the content of an online-only file when Windows asks for it.</summary>
    public const string Fetch = "Fetch";
    /// <summary>The detail of an upload that Dropbox made as a copy of a file it already has: no content was sent.</summary>
    public const string CopiedInDropbox = nameof(CopiedInDropbox);
    /// <summary>Records an operation result without adding a successful sync effect to run history.</summary>
    public static void Result(this ILog? log, string operation, string outcome, string path = "", string detail = "", Exception? error = null) =>
        log?.Line(Of("Issue", operation, path, detail, outcome, error));
    /// <summary>An operation ended without a confirmed result.</summary>
    public const string Stopped = nameof(Stopped);
    public const string Requested = "Requested", Automatic = "Automatic";
    /// <summary>Separates the record columns; the timestamp is first.</summary>
    public const char FieldSeparator = '\t';
    /// <summary>The required column count: timestamp, kind, what, path, detail, outcome.</summary>
    public static readonly int RecordFieldCount = Of("", "", "", "", "").Split(FieldSeparator).Length + 1;
    /// <summary>Appended to a torn record before logging resumes.</summary>
    public static readonly string TearMarker = new(FieldSeparator, RecordFieldCount);
    /// <summary>UTC round-trip timestamp format of the first column.</summary>
    public const string TimestampFormat = "O";
    /// <summary>Outcome recorded for an ended stage.</summary>
    public const string EndedOutcome = "Ended";
    /// <summary>Outcome of a stage, run or operation that has started and not yet ended.</summary>
    public const string InProgressOutcome = "InProgress";
    /// <summary>Separates the named facts in a stage or operation detail.</summary>
    public const string FactSeparator = "; ";
    /// <summary>A refused operation left this item unchanged.</summary>
    public const string NotChanged = nameof(NotChanged);
    /// <summary>Number of items submitted in a single operation.</summary>
    public const string CountFact = "count=";
    /// <summary>Formats the four operation totals in the order used by the diagnostics log.</summary>
    public static string OperationCounts(long done, long failed, long unknown, long cancelled) =>
        string.Create(CultureInfo.InvariantCulture, $"done={done}{FactSeparator}failed={failed}{FactSeparator}unknown={unknown}{FactSeparator}cancelled={cancelled}");
    // Stored logs hold these spellings, so they are a format and not a text.
    private const string DirtiedFact = "dirtied=", LocalFact = "local=", RemoteFact = "remote=";
    private const string SideComplete = "1", SideIncomplete = "0", SideNotSelected = "skipped";
    /// <summary>Formats the end of a Repair: the rows it marked, whether each side was read to its end (null: Dropbox was not selected), and the measured milliseconds and rows.</summary>
    public static string RepairEnd(int dirtied, bool local, bool? remote, (long Elapsed, long Rows) walk, (long Elapsed, long Rows) list, long merge)
    {
        var localSide = local ? SideComplete : SideIncomplete;
        var remoteSide = remote switch { true => SideComplete, false => SideIncomplete, null => SideNotSelected };
        return string.Create(CultureInfo.InvariantCulture, $"{DirtiedFact}{dirtied}{FactSeparator}{LocalFact}{localSide}{FactSeparator}{RemoteFact}{remoteSide}{FactSeparator}walk={walk.Elapsed}/{walk.Rows}{FactSeparator}list={list.Elapsed}/{list.Rows}{FactSeparator}merge={merge}");
    }
    /// <summary>Whether the detail of an ended Repair says that every selected side was read to its end.</summary>
    public static bool RepairSucceeded(string detail)
    {
        var facts = detail.Split(FactSeparator);
        return facts.Contains(LocalFact + SideComplete) && (facts.Contains(RemoteFact + SideComplete) || facts.Contains(RemoteFact + SideNotSelected));
    }
    /// <summary>The rows an ended Repair marked for comparison, or null when the detail reports none.</summary>
    public static int? RepairDirtied(string detail) =>
        detail.Split(FactSeparator).FirstOrDefault(fact => fact.StartsWith(DirtiedFact, StringComparison.Ordinal)) is { } fact
            && int.TryParse(fact.AsSpan(DirtiedFact.Length), out var count) ? count : null;
    private const string EscapeTab = "\\t";
    private const string EscapeReturn = "\\r";
    private const string EscapeNewLine = "\\n";
    private const string EscapeBackslash = "\\\\";
    private const string UnicodeEscape = "\\u";
    /// <summary>Characters the longest escape of one character takes: the prefix, then a UTF-16 unit in four hexadecimal digits.</summary>
    public const int LongestFieldEscape = 6;
    private static readonly int UnicodeDigitCount = LongestFieldEscape - UnicodeEscape.Length;
    private static readonly string UnicodeFormat = $"x{UnicodeDigitCount}";
    /// <summary>The optional effect field contains either this item kind or a file byte count.</summary>
    public const string Folder = "Folder";
    /// <summary>One effect line: what was done to the path, its detail and outcome; a folder adds the Folder kind, and a file adds its byte count only when the size is known and not negative.</summary>
    public static string Effect(string what, string path, string detail, string outcome, long? size, bool isFolder = false, Exception? error = null)
    {
        var line = Of(EffectKind, what, path, detail, outcome, error);
        if (isFolder) return line + FieldSeparator + Folder;
        return size is >= 0 ? line + FieldSeparator + size.Value.ToString(CultureInfo.InvariantCulture) : line;
    }
    /// <summary>Builds an escaped event payload without the timestamp supplied by the writer.</summary>
    public static string Of(string kind, string what, string path, string detail, string outcome, Exception? error = null)
    {
        if (error != null)
        {
            var facts = new StringBuilder(detail);
            for (; error != null; error = error.InnerException)
            {
                if (facts.Length != 0) facts.Append(FactSeparator);
                facts.Append(error.GetType().Name).Append(": ").Append(error.Message);
            }
            detail = facts.ToString();
        }
        return string.Join(FieldSeparator, EscapeField(kind), EscapeField(what), EscapeField(path), EscapeField(detail), EscapeField(outcome));
    }
    /// <summary>Escapes backslashes and control characters for lossless storage in one field.</summary>
    public static string EscapeField(string value) => EscapeValue(value, escapeBackslash: true);

    /// <summary>Escapes control characters for a human view, leaving a Windows path's own backslashes readable.</summary>
    public static string EscapeDisplay(string value) => EscapeValue(value, escapeBackslash: false);

    private static string EscapeValue(string value, bool escapeBackslash)
    {
        if (value.Length == 0) return value;
        var first = 0;
        while (first < value.Length && !NeedsEscape(value[first], escapeBackslash)) first++;
        if (first == value.Length) return value;
        var escaped = new StringBuilder(value.Length);
        escaped.Append(value.AsSpan(0, first));
        for (var index = first; index < value.Length; index++)
        {
            var character = value[index];
            if (!NeedsEscape(character, escapeBackslash))
            {
                escaped.Append(character);
                continue;
            }
            // Append the escape prefix and the formatted digits straight to the builder, never a concatenated
            // string, so an uncommon control costs only the digits it must format, for identical bytes.
            switch (character)
            {
                case '\\': escaped.Append(EscapeBackslash); break;
                case '\t': escaped.Append(EscapeTab); break;
                case '\r': escaped.Append(EscapeReturn); break;
                case '\n': escaped.Append(EscapeNewLine); break;
                default:
                    escaped.Append(UnicodeEscape)
                        .Append(((int)character).ToString(UnicodeFormat, CultureInfo.InvariantCulture));
                    break;
            }
        }
        return escaped.ToString();
    }

    /// <summary>Reverses <see cref="EscapeField"/>, or reports a malformed value rather than guessing.</summary>
    public static bool TryUnescape(string value, out string result)
    {
        result = value;
        if (value.IndexOf('\\') < 0) return true;
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character != '\\')
            {
                builder.Append(character);
                continue;
            }
            if (index + 1 >= value.Length) return false;
            switch (value[index + 1])
            {
                case 't': builder.Append('\t'); index++; break;
                case 'r': builder.Append('\r'); index++; break;
                case 'n': builder.Append('\n'); index++; break;
                case '\\': builder.Append('\\'); index++; break;
                case 'u':
                    if (index + LongestFieldEscape > value.Length) return false;
                    if (!ushort.TryParse(value.AsSpan(index + UnicodeEscape.Length, UnicodeDigitCount),
                            NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)) return false;
                    builder.Append((char)code);
                    index += LongestFieldEscape - 1;
                    break;
                default: return false;
            }
        }
        result = builder.ToString();
        return true;
    }

    private static bool NeedsEscape(char value, bool escapeBackslash) =>
        char.IsControl(value) || (escapeBackslash && value == '\\');
}
