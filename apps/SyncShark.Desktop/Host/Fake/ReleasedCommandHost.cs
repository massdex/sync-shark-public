using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Release command boundary; all effects occur in fixture memory.</summary>
public sealed class ReleasedCommandHost : IStructuredHost
{
    private readonly Dictionary<string, ReleasedPair> pairs;
    private readonly HashSet<string> accounts;
    private readonly FakeHostState state;
    /// <summary>Signals that a released command changed state displayed by the workspace.</summary>
    public event Action? Changed;
    /// <summary>Whether commands can be sent to the simulated host.</summary>
    public bool Present
    {
        get => state.Reachability != HostReachability.NotRunning;
        set => state.Reachability = value ? HostReachability.Ok : HostReachability.NotRunning;
    }
    /// <summary>Simulates losing the next dispatched reply after the command takes effect.</summary>
    public bool LoseNextReply { get; set; }
    /// <summary>A startup refusal returned by the fixture instead of healthy status.</summary>
    public string? StartupRefusal
    {
        get => state.StartupRefused ? state.StartupNotice : null;
        set { state.StartupNotice = value; state.StartupRefused = value != null; }
    }
    /// <summary>Counts dispatched commands, excluding validation and pre-send failures.</summary>
    public int Sends { get; private set; }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<ReleasedPair> Pairs => pairs.Values;
    /// <summary>Detached fixture logs indexed by pair and run identity.</summary>
    public Dictionary<(string Pair, string Run), string> KnownLogs { get; } = new();

    /// <summary>Creates the released-command fixture from the shared neutral sample pairs.</summary>
    public static ReleasedCommandHost Sample() => Sample(new FakeHostState());

    internal static ReleasedCommandHost Sample(FakeHostState state)
    {
        var seed = FakeHostSamples.Create().Pairs.Select(p => {
            var row = new ReleasedPair(p.PairId, p.Name, p.LocalRoot, p.DropboxRoot, p.AccountId,
                ReleasedPair.Policy(p.FirstSyncRule))
                { Enabled = p.IsOn, LastRepairFinish = p.LastRepairFinished?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
            foreach (var e in p.StoredExclusions.Where(x => x.Kind == ExclusionKind.Keep))
            {
                var local = e.Side == ExclusionSide.ThisPc;
                var root = (local ? p.LocalRoot : p.DropboxRoot).TrimEnd('/', Path.DirectorySeparatorChar);
                if (e.Path.Length > root.Length && e.Path.StartsWith(root,StringComparison.OrdinalIgnoreCase)) row.Exclusions.Add((local ? "local" : "dropbox", e.Path[(root.Length + 1)..].Replace(Path.DirectorySeparatorChar,'/')));
            }
            foreach (var n in p.Notices) row.Notices.Add(new(n.Reason + Environment.NewLine + n.Fix, n.Path, null));
            row.Rules = string.Join(';',p.IgnoreRules.Select(r => r.Kind + ":" + r.Value));
            if (p.Notices.Count > 0)
            {
                var path = FakeStrings.Get("SampleRefusalPath"); var version = Guid.NewGuid().ToString("N");
                row.Notices.Add(new(string.Join(Environment.NewLine,FakeStrings.Get("RecycleUnavailable").Replace("{Path}",path),FakeStrings.Get("NoticeItemActions"),FakeStrings.Get("NoticeDeleteAction").Replace("{Pair}",row.Id).Replace("{Value}",version)),path,version));
                row.Problem = p.Notices[0].Reason;
            }
            return row;
        });
        return new ReleasedCommandHost(seed, state);
    }

    /// <summary>Initializes the in-memory host with the supplied pairs and their referenced accounts.</summary>
    public ReleasedCommandHost(IEnumerable<ReleasedPair> seed) : this(seed, new FakeHostState()) { }

    private ReleasedCommandHost(IEnumerable<ReleasedPair> seed, FakeHostState state)
    {
        this.state = state;
        pairs = seed.ToDictionary(p => p.Id, StringComparer.Ordinal);
        accounts = pairs.Values.Select(p => p.Account).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Validates and dispatches one command and preserves its delivery outcome.</summary>
    public CommandReply Execute(string spelling, params (string Flag, string Value)[] options)
    {
        var command = ReleasedCommand.Catalog.FirstOrDefault(c => c.Spelling == spelling);
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in options) if (!args.TryAdd(key, value)) return Invalid();
        if (command is null || !command.Accepts(args)) return Invalid();
        if (command.Key == "Logs") return KnownLogs.TryGetValue((args["--pair"], args["--run"]), out var text)
            ? Ok(text) : new(0, FakeStrings.Get("HumanLogNotFound").Replace("{Pair}",args["--pair"]).Replace("{Run}",args["--run"]), "", ReplyState.Unavailable);
        if (!Present && command.Key == "HostStop") return Ok();
        if (!Present && command.Key != "HostStart") return new(3, "", FakeHostText.HostCannotServe, ReplyState.NotSent);
        Sends++;
        if (state.Reachability == HostReachability.NoAnswer) return new(1, "", FakeHostText.HostDidNotAnswer, ReplyState.Lost);
        var reply = Dispatch(command.Key, args);
        var lost = LoseNextReply; LoseNextReply = false;
        if (reply.Succeeded && command.Key is "PairsAdd" or "PairsRemove" or "PairsEnable" or "PairsDisable" or "Pause" or "Resume" or "Ignore" or "RestoreNotice" or "DeleteNotice") Changed?.Invoke();
        if (!lost) return reply;
        return new(1, "", FakeHostText.HostDidNotAnswer, ReplyState.Lost);
    }

    private CommandReply Dispatch(string key, Dictionary<string, string> args)
    {
        if (key == "HostStop") { Present = false; return Ok(); }
        if (StartupRefusal is {} refusal) return key == "Status" ? new(0, refusal, "", ReplyState.Refused) : new(1, "", refusal, ReplyState.Refused);
        if (key == "HostStart") { Present = true; return Ok(); }
        ReleasedPair? pair = null;
        if (args.TryGetValue("--pair", out var id) && !pairs.TryGetValue(id, out pair)) return Invalid(FakeHostText.PairMissing);
        if (key is "PairsList" or "Status") return Ok(pairs.Count == 0 ? FakeStrings.Get("NoPairsYet") : string.Join(Environment.NewLine,
            (pair is null ? Pairs : new[] { pair }).Select(p => key == "Status" ? StatusLine(p) : PairLine(p))));
        if (key == "AccountsConnect") { var account = Guid.NewGuid().ToString("N"); accounts.Add(account); return Ok(account); }
        if (key == "AccountsDisconnect") { accounts.Remove(args["--account"]); return Ok(); }
        if (key == "PairsAdd")
        {
            if (string.IsNullOrWhiteSpace(args["--name"])) return Invalid(FakeHostText.PairNameMissing);
            if (!Path.IsPathFullyQualified(args["--local"]) || !Directory.Exists(args["--local"])) return Invalid(FakeHostText.LocalFolderUnavailable);
            if (!args["--path"].StartsWith('/')) return Invalid(FakeHostText.DropboxPathSlash);
            if (!accounts.Contains(args["--account"])) return Invalid(FakeHostText.AccountNotConnected);
            var added = new ReleasedPair(Guid.NewGuid().ToString("N"), args["--name"], args["--local"], args["--path"], args["--account"], args.GetValueOrDefault("--first-sync", "newest"));
            pairs.Add(added.Id, added); return Ok(PairLine(added)) with { CreatedPairId = added.Id };
        }
        if (key is "Pause" or "Resume") { if (pair is null) state.GlobalPaused = key == "Pause"; else pair.Paused = key == "Pause"; return Ok(); }
        if (pair is null) return Invalid();
        if (key == "Repair") return !pair.Enabled || state.GlobalPaused || pair.Paused || pair.Problem != null
            ? new(1, "", pair.Problem ?? FakeHostText.RepairBlocked, ReplyState.Refused) : Ok(FakeHostText.RepairCompleted);
        if (key == "PairsRemove" && args.ContainsKey("--choice")) return Invalid(); // No online-only removal fixture.
        if (key == "PairsRemove") { pairs.Remove(pair.Id); return Ok(FakeStrings.Get("ResultPairRemoved").Replace("{Pair}", pair.Id)); }
        if (key is "PairsEnable" or "PairsDisable") { pair.Enabled = key == "PairsEnable"; return Ok(); }
        if (key == "PairsRoot") return Ok();
        if (key == "IgnoresList") return Ok(string.Join(Environment.NewLine, pair.Rules.Split(';',StringSplitOptions.RemoveEmptyEntries).Select(r => FakeStrings.Get("ResultIgnoreRuleLine").Replace("{Value}",r)).Prepend(FakeStrings.Get("ResultIgnoreRulesHeader").Replace("{Pair}",pair.Id)).Append(FakeStrings.Get("ResultIgnoreRulesDefaults"))));
        if (key == "IgnoresSet") { if (NormalizedRules(args["--rules"]) is not {} rules) return Invalid(FakeHostText.InvalidIgnoreRule); pair.Rules = rules; return Ok(); }
        if (key == "PairsExclusions") return Ok(string.Join(Environment.NewLine, pair.Exclusions.Select(x => FakeStrings.Get("ResultStatusExclusion").Replace("{Side}", x.Side).Replace("{Path}", x.Path))));
        if (key is "Notices" or "IgnoredNotices") return Ok(string.Join(Environment.NewLine, pair.Notices.Where(n => n.Ignored == (key == "IgnoredNotices")).Select(n => n.Text)));
        if (!args.TryGetValue("--rel", out var raw) || Normalize(raw) is not {} path) return Invalid(FakeHostText.PathOutsidePair);
        if (key is "PairsExclude" or "PairsInclude")
        {
            var side = args["--side"];
            pair.Exclusions.RemoveAll(x => x.Side == side && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (key == "PairsExclude") pair.Exclusions.Add((side, path));
            return Ok();
        }
        var i = pair.Notices.FindIndex(n => n.Path == path && n.Ignored == (key == "RestoreNotice"));
        if (i < 0) return Invalid();
        var notice = pair.Notices[i];
        if (key == "DeleteNotice") { if (notice.Version is null || notice.Version != args["--version"]) return Invalid(); pair.Notices.RemoveAt(i); }
        else if (key is "Ignore" or "RestoreNotice") pair.Notices[i] = notice with { Ignored = key == "Ignore" };
        else if (key != "Retry") return Invalid();
        return Ok();
    }

    private static string? NormalizedRules(string spec)
    {
        if (string.Equals(spec.Trim(),"none",StringComparison.OrdinalIgnoreCase)) return "";
        var rules = new List<(IgnoreRuleKind Kind,string Value)>();
        foreach (var entry in spec.Split(';',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = entry.Split(':',2);
            if (parts.Length != 2 || !Enum.TryParse<IgnoreRuleKind>(parts[0].Replace("-",""),true,out var kind) || !Enum.IsDefined(kind)) return null;
            var value = parts[1].Trim().Normalize().ToLowerInvariant();
            if (kind == IgnoreRuleKind.FileExtension) { if (value.StartsWith("*.")) value = value[1..]; if (!value.StartsWith('.')) value = "." + value; }
            if (value.Length == 0 || value.EndsWith('.') || value.Any(c => char.IsControl(c) || Path.GetInvalidFileNameChars().Contains(c))) return null;
            rules.Add((kind,value));
        }
        return string.Join(';',rules.Distinct().OrderBy(r => r.Kind).ThenBy(r => r.Value,StringComparer.Ordinal).Select(r => r.Kind + ":" + r.Value));
    }
    private static string StatusLine(ReleasedPair p) => FakeStrings.Get(p.LastRepairFinish == null ? "ResultStatusLineNever" : "ResultStatusLine").Replace("{Pair}",p.Id).Replace("{Name}",p.Name).Replace("{Finished}",p.LastRepairFinish ?? "").Replace("{Count}",p.OpenNoticeCount.ToString(System.Globalization.CultureInfo.InvariantCulture)) + (p.Problem == null ? "" : Environment.NewLine + p.Problem);
    private static string PairLine(ReleasedPair p) => FakeStrings.Get(p.Enabled ? "ResultPairLine" : "ResultPairLineOff")
        .Replace("{Pair}", p.Id).Replace("{Name}", p.Name).Replace("{LocalRoot}", p.Local).Replace("{DropboxRoot}", p.Remote)
        .Replace("{Account}", p.Account).Replace("{FirstRun}", p.FirstSync);
    private static string? Normalize(string value)
    {
        var trimmed = value.Trim('/', '\\');
        if (string.IsNullOrWhiteSpace(trimmed) || Path.IsPathFullyQualified(value) || Path.IsPathRooted(trimmed) || trimmed.Any(char.IsControl)) return null;
        var parts = trimmed.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(x => x is "." or "..") ? null : string.Join('/', parts);
    }
    private static CommandReply Ok(string output = "") => new(0, output, "");
    private static CommandReply Invalid(string? error = null) => new(2, "", error ?? FakeHostText.RefusedChange, ReplyState.Refused);
}
