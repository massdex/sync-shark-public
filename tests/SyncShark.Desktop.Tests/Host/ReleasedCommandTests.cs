using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Fake;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public class ReleasedCommandTests
{
    private readonly ReleasedPair pair = new("one", "sample", @"C:\sample", "/sample", "account", "pc");
    private ReleasedCommandHost Host() => new(new[] { pair });

    [Fact]
    public void Each_spelling_has_one_key_and_only_exclude_is_aliased()
    {
        Assert.Equal(27, ReleasedCommand.Catalog.Select(c => c.Spelling).Distinct().Count());
        Assert.Equal(26, ReleasedCommand.Catalog.Select(c => c.Key).Distinct().Count());
        Assert.Equal(new[] { "pairs exclude", "notices exclude" }, ReleasedCommand.Catalog.Where(c => c.Key == "PairsExclude").Select(c => c.Spelling));
    }

    [Fact]
    public void Mutations_are_not_replayed_when_the_reply_is_lost()
    {
        var host = Host(); host.Present = false;
        Assert.Equal(3, host.Execute("pairs disable", ("--pair", "one")).ExitCode);
        Assert.Equal(0, host.Sends); Assert.True(pair.Enabled);
        host.Present = true; host.LoseNextReply = true;
        var lost = host.Execute("pairs disable", ("--pair", "one"));
        Assert.Equal(ReplyState.Lost, lost.State); Assert.Equal(1, lost.ExitCode);
        Assert.Equal(1, host.Sends); Assert.False(pair.Enabled);
    }

    [Fact]
    public void Zero_exit_is_not_success_for_refused_status_or_missing_log()
    {
        var host = Host(); host.StartupRefusal = "no start\r\nmore";
        var status = host.Execute("status"); Assert.Equal(0, status.ExitCode); Assert.False(status.Succeeded);
        Assert.Equal(host.StartupRefusal, status.Stdout); Assert.Equal("", status.Stderr);
        host.Present = false;
        var logs = host.Execute("logs", ("--pair", "one"), ("--run", "known"));
        Assert.Equal(0, logs.ExitCode); Assert.Equal(ReplyState.Unavailable, logs.State);
    }

    [Theory]
    [InlineData("../sibling")]
    [InlineData(@"C:\outside")]
    [InlineData(@"\\server\share")]
    public void Invalid_paths_leave_rules_unchanged(string path)
    {
        var host = Host(); var reply = host.Execute("notices exclude", ("--pair", "one"), ("--side", "local"), ("--rel", path));
        Assert.Equal(2, reply.ExitCode); Assert.Empty(pair.Exclusions);
    }

    [Fact]
    public void Both_spellings_share_side_specific_exclusions()
    {
        var host = Host();
        foreach (var (command, side) in new[] { ("pairs exclude", "local"), ("notices exclude", "dropbox") })
            Assert.True(host.Execute(command, ("--side", side), ("--pair", "one"), ("--rel", @"folder\file")).Succeeded);
        Assert.True(host.Execute("pairs include", ("--side", "local"), ("--pair", "one"), ("--rel", "folder/file")).Succeeded);
        Assert.Equal(("dropbox", "folder/file"), Assert.Single(pair.Exclusions));
    }

    [Fact]
    public void Permanent_effect_requires_current_visible_version_and_exact_target()
    {
        var host = Host(); pair.Notices.Add(new("refusal", "docs/a", "v2"));
        CommandReply Delete(string path, string version) => host.Execute("notices delete", ("--pair", "one"), ("--rel", path), ("--version", version));
        Assert.Equal(2, Delete("docs/a", "v1").ExitCode); Assert.Equal(2, Delete("docs/b", "v2").ExitCode);
        Assert.Single(pair.Notices); Assert.True(Delete("docs/a", "v2").Succeeded); Assert.Empty(pair.Notices);
    }
}
