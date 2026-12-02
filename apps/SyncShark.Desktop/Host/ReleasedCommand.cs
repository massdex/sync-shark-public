namespace Massdex.SyncShark.Desktop.Host;

/// <summary>Offline vocabulary pinned to the released engine-cli catalog at 813118fe.</summary>
public sealed record ReleasedCommand(string Spelling, string Key, string Options)
{
    /// <summary>The released command spellings, shared command keys, and supported flags.</summary>
    public static IReadOnlyList<ReleasedCommand> Catalog { get; } = Array.AsReadOnly(new ReleasedCommand[]
    {
        new("pairs list", "PairsList", ""),
        new("pairs add", "PairsAdd", "--account ?--first-sync --local --name --path"),
        new("pairs remove", "PairsRemove", "--pair"),
        new("pairs exclude", "PairsExclude", "--pair --side --rel"),
        new("pairs include", "PairsInclude", "--pair --rel --side"),
        new("pairs exclusions", "PairsExclusions", "--pair"),
        new("ignores list", "IgnoresList", "--pair"),
        new("ignores set", "IgnoresSet", "--pair --rules"),
        new("host start", "HostStart", ""),
        new("host stop", "HostStop", ""),
        new("status", "Status", "?--pair"),
        new("pause", "Pause", "?--pair"),
        new("resume", "Resume", "?--pair"),
        new("repair", "Repair", "--pair ?--show-files"),
        new("notices", "Notices", "--pair"),
        new("notices ignored", "IgnoredNotices", "--pair"),
        new("notices exclude", "PairsExclude", "--pair --side --rel"),
        new("notices restore", "RestoreNotice", "--pair --rel"),
        new("notices delete", "DeleteNotice", "--pair --rel --version"),
        new("logs", "Logs", "--pair --run ?--show-files"),
        new("accounts connect", "AccountsConnect", ""),
        new("accounts disconnect", "AccountsDisconnect", "--account"),
        new("pairs enable", "PairsEnable", "--pair"),
        new("pairs disable", "PairsDisable", "--pair"),
        new("pairs root", "PairsRoot", "--pair --choice"),
        new("retry", "Retry", "--pair --rel"),
        new("ignore", "Ignore", "--pair --rel"),
    });

    /// <summary>Checks the supplied options against this command's required flags and allowed values.</summary>
    public bool Accepts(IReadOnlyDictionary<string, string> arguments)
    {
        var options = Options.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (options.Any(o => !o.StartsWith('?') && !arguments.ContainsKey(o))) return false;
        foreach (var (flag, value) in arguments)
        {
            if (!options.Any(o => o.TrimStart('?') == flag)) return false;
            if (flag == "--side" && value is not ("local" or "dropbox")) return false;
            if (flag == "--choice" && value is not ("keep" or "first-sync")) return false;
            if (flag == "--first-sync" && value is not ("pc" or "dropbox" or "newest")) return false;
            if (flag == "--show-files" && value.Length != 0) return false;
        }
        return true;
    }
}
