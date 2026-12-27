extern alias cli;
using System.Runtime.CompilerServices;
using cli::SyncShark.Cli.Shared;

namespace SyncShark.Core.Tests.Host;

/// <summary>What the logs command prints, and what it does for a row it leaves out.</summary>
internal static class LogReadChecks
{
    private sealed class Log(params string[] lines) : ILogFiles
    {
        public TextWriter Open(string path,int bufferCharacters) => throw new NotSupportedException();
        public string Resolve(string folder,string pairId,string runId) => runId;
        public long Length(string path) => lines.Length;
        public async IAsyncEnumerable<(string? Text,bool WellFormed)> ReadAsync(string path,long start,long end,int bufferBytes,[EnumeratorCancellation] CancellationToken ct) {
            await Task.CompletedTask;
            foreach(var line in lines) yield return (line,true);
        }
    }
    private static string Stored(string line) => DateTimeOffset.UnixEpoch.ToString(LogLine.TimestampFormat)+LogLine.FieldSeparator+line;
    private static Task<int> Read(TextWriter output,bool files,params string[] lines) {
        string[] command=["logs","--pair","pair","--run","run"];
        return LogRead.ReadAsync(CliSyntax.Parse(files ? [..command,"--show-files"] : command)!,new Log(lines),output,default);
    }

    internal static async Task DamagedRun() {
        foreach(var damaged in new[]{"{}","""{"Kind":"Other","Outcome":"Running"}""","{","null"}) {
            using var output=new StringWriter();
            var code=await Read(output,false,Stored(LogLine.Of("Stage",nameof(RunHistory),"",damaged,LogLine.InProgressOutcome)),
                Stored(new RunHistory(RunHistory.Repair,LogLine.Requested,DateTimeOffset.UnixEpoch,RunHistory.Running).Line()));
            var text=output.ToString();
            Check.Require(code==CliSyntax.SuccessExitCode && text.StartsWith(Text.Get(TextKey.HumanMalformedRecord,(TextArg.Value,"1"))+Environment.NewLine,StringComparison.Ordinal) &&
                text.Contains(RunHistory.Repair),"A damaged run record "+damaged+" lost its numbered line or the row after it: "+text);
        }
    }

    /// <summary>The line that names the log's account is not printed, and the line after it still is.</summary>
    internal static async Task AccountRow() {
        const string account="connection-000000000000000000000000";
        var opening=Stored(LogLine.Of(LogLine.StageKind,LogLine.LogAccount,"",account,LogLine.EndedOutcome));
        var paused=Stored(LogLine.Of(LogLine.StageKind,nameof(TextKey.StagePaused),"","",LogLine.EndedOutcome));
        foreach(var files in new[]{false,true}) {
            using var alone=new StringWriter(); using var output=new StringWriter();
            await Read(alone,files,paused);
            var code=await Read(output,files,opening,paused);
            Check.Require(code==CliSyntax.SuccessExitCode && output.ToString()==alone.ToString() && alone.ToString().Contains(Text.Get(TextKey.StagePaused)),
                $"With files {files}, a log that starts with its account reads: {output}");
        }
    }

    // The builder and its text are at least the row's own text again; a row left out must not cost them.
    internal static async Task HiddenRows() {
        const int length=1<<20;
        var row=Stored(LogLine.Effect(nameof(Op.Upload),new string('a',length),"",nameof(Side.Remote),1,false));
        async Task<long> Cost(bool files) {
            await Read(TextWriter.Null,files,row);
            var before=GC.GetAllocatedBytesForCurrentThread();
            await Read(TextWriter.Null,files,row);
            return GC.GetAllocatedBytesForCurrentThread()-before;
        }
        var (hidden,shown)=(await Cost(false),await Cost(true));
        Check.Require(shown-hidden>length*sizeof(char),$"A hidden file row was formatted: {hidden} bytes against {shown} for a shown one");
    }
}
