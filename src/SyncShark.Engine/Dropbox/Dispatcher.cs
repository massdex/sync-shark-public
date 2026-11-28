using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Massdex.SyncShark.Engine.Dropbox;

/// <summary>Collects ready writes for the same pair and route and retains accepted batches in wire order.</summary>
public sealed class Dispatcher
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send;
    private readonly IStore store;
    private readonly Func<string, Uri> endpoint;
    private readonly Func<string, int> maxEntries;
    private readonly Func<AcceptedJob, Task>? installed;
    private readonly TimeProvider clock = TimeProvider.System;
    private readonly DropboxApi? api;
    private readonly Dictionary<(PairConfig? Pair, string PairId, string Route, CancellationToken Token), List<Pending>> pending = [];

    /// <summary>Supplies the configured transport and provider catalog; acceptance notification follows the durable save.</summary>
    public Dispatcher(DropboxApi api, IStore store, Func<AcceptedJob, Task>? installed = null)
        : this(api.SendAsync, store, Routes.Endpoint, Routes.MaxEntries, installed) { this.api = api; clock = api.Clock; }

    /// <summary>Accepts the configured transport and catalog operations separately for isolated wire checks.</summary>
    public Dispatcher(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, IStore store,
        Func<string, Uri> endpoint, Func<string, int> maxEntries, Func<AcceptedJob, Task>? installed = null)
    {
        this.send = send; this.store = store; this.endpoint = endpoint; this.maxEntries = maxEntries; this.installed = installed;
    }

    /// <summary>Submits an identity-only delete; a destination name requires the configured pair.</summary>
    public Task<(AcceptedJob? Accepted, JobReply MemberReply)> SubmitAsync(string pairId, string route, JobMember member,
        string? expectedRevision, bool exclusiveCreate, DropboxStaged? upload, CancellationToken ct) => route == DropboxProtocol.Delete
        ? Enqueue(null, pairId, route, member, expectedRevision, exclusiveCreate, upload, ct) : throw new ArgumentException(nameof(route));

    /// <summary>Uses the loaded root for path-addressed destinations; deletes and move sources use only the selected ID.</summary>
    public Task<(AcceptedJob? Accepted, JobReply MemberReply)> SubmitAsync(PairConfig pair, string route, JobMember member,
        string? expectedRevision, bool exclusiveCreate, DropboxStaged? upload, CancellationToken ct) =>
        Enqueue(pair, pair.PairId, route, member, expectedRevision, exclusiveCreate, upload, ct);

    private Task<(AcceptedJob?, JobReply)> Enqueue(PairConfig? pair, string pairId, string route, JobMember member,
        string? revision, bool exclusive, DropboxStaged? upload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (route == DropboxProtocol.UploadSessionFinish) route = DropboxProtocol.Upload;
        if (revision is not null) ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        if (route is not (DropboxProtocol.CreateFolder or DropboxProtocol.Move or DropboxProtocol.Delete or DropboxProtocol.Upload) || (exclusive && route != DropboxProtocol.CreateFolder) ||
            (route is DropboxProtocol.Delete or DropboxProtocol.Move && (member.Id is null || !member.Id.StartsWith("id:", StringComparison.Ordinal) || member.Id.Length == "id:".Length)) ||
            (route == DropboxProtocol.Move && string.IsNullOrEmpty(member.Destination)) || (route == DropboxProtocol.Upload) != (upload is not null) ||
            (upload is not null && upload.Path != member.Path)) throw new ArgumentException(nameof(member));
        var item = new Pending(route == DropboxProtocol.CreateFolder ? member with { Id = null, Destination = null, ExclusiveCreate = exclusive } : member, revision, upload);
        var key = (pair, pairId, route, ct);
        lock (pending)
        {
            if (pending.TryGetValue(key, out var group)) group.Add(item);
            else { pending.Add(key, [item]); _ = DrainAsync(key); }
        }
        return item.Done.Task;
    }

    private async Task DrainAsync((PairConfig? Pair, string PairId, string Route, CancellationToken Token) key)
    {
        await Task.Yield(); // Collect already-ready writes without a timer or fill wait.
        List<Pending> group;
        lock (pending) { group = pending[key]; pending.Remove(key); }
        try
        {
            var batch = key.Route switch { DropboxProtocol.CreateFolder => DropboxProtocol.CreateFolderBatch, DropboxProtocol.Delete => DropboxProtocol.DeleteBatch, DropboxProtocol.Move => DropboxProtocol.MoveBatch, _ => DropboxProtocol.UploadSessionFinishBatch };
            var limit = group.Count > 1 ? maxEntries(batch) : group.Count;
            await Task.WhenAll(group.Chunk(limit).Select(async members =>
            {
                try { await SubmitGroupAsync(key.Pair, key.PairId, key.Route, batch, members, key.Token).ConfigureAwait(false); }
                catch (Exception error) { foreach (var item in members) item.Done.TrySetException(error); }
            })).ConfigureAwait(false);
        }
        catch (Exception error) { foreach (var item in group) item.Done.TrySetException(error); }
    }

    // One group's request and body share one lifetime; proof and reply handling stay in their own functions.
    private async Task SubmitGroupAsync(PairConfig? pair, string pairId, string single, string batch, Pending[] group, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (group.Length > 1 && single == DropboxProtocol.Upload)
        {
            group = await StageBatchAsync(group, ct).ConfigureAwait(false);
            if (group.Length == 0) return;
        }
        bool many = group.Length > 1;
        var first = group[0];
        var route = many ? batch : first.Upload?.SessionId is not null ? DropboxProtocol.UploadSessionFinish : single;
        var bytes = !many ? first.Upload?.Content : null;
        if (bytes is not null && (bytes.Position != 0 || bytes.Length != first.Upload!.Total || first.Upload.Total != first.Upload.Source.Size)) throw new ChangedUnderneathException(first.Member.Path);
        object[] args = group.Select(x => Argument(pair, single, x)).ToArray();
        object argument = many ? single == DropboxProtocol.CreateFolder ? new { paths = args, autorename = false } : new { entries = args } :
            single == DropboxProtocol.CreateFolder ? new { path = args[0], autorename = false } : args[0];
        using var hash = bytes is null ? null : new ContentHash();
        using var body = bytes is null ? null : new UploadContent.Body(bytes, 0, first.Upload!.Total, hash!, true);
        if (!many) first.Single = (body, hash);
        using var request = route is DropboxProtocol.Upload or DropboxProtocol.UploadSessionFinish ? UploadContent.Request(endpoint(route), argument, (HttpContent?)body ?? new ByteArrayContent([])) :
            new HttpRequestMessage(HttpMethod.Post, endpoint(route)) { Content = JsonContent.Create(argument) };
        bool receivedResponse = false;
        try
        {
            using var response = await send(request, ct).ConfigureAwait(false);
            receivedResponse = true;
            await SettleRepliesAsync(pair, pairId, single, route, group, response, body, hash, ct).ConfigureAwait(false);
        }
        catch (ItemFailedException error) when (!receivedResponse)
        {
            foreach (var item in group) item.Done.TrySetException(new ItemFailedException(item.Member.Path, error.Cause, error)
                { Disposition = error.Disposition, ProviderWait = error.ProviderWait, ProviderWaitStarted = error.ProviderWaitStarted, Provider = error.Provider });
        }
        catch (ChangedUnderneathException) { throw; } // Reobserve the local version and the possibly committed remote write.
        // Stopped while held or queued, before the transport send: nothing reached Dropbox, so there is no outcome to keep.
        catch (OperationCanceledException) when (ct.IsCancellationRequested && api is not null && !request.Options.TryGetValue(DropboxHttp.SentKey, out _)) { throw; }
        catch (Exception error) when (error is not NotImplementedException)
        {
            if (!many && await ReadBackAsync(pair, first, ct).ConfigureAwait(false)) return; // no receipt: only the read can settle it
            foreach (var item in group) item.Done.TrySetException(new ItemFailedException(item.Member.Path, TextKey.FailDropboxOutcomeUnknown, error)
                { Disposition = FailureDisposition.UnknownEffect });
        }
        finally { if (body is not null) await body.StopAsync().ConfigureAwait(false); }
    }

    /// <summary>Settles a single selected update whose reply was lost, unusable or an unknown refusal by one exact path read: only
    /// Dropbox holding the selected ID with the digest of fully sent bytes (or of the finished session) counts as this write.
    /// No write is replayed.</summary>
    private async Task<bool> ReadBackAsync(PairConfig? pair, Pending item, CancellationToken ct)
    {
        // A create has no selected ID: equal bytes at the path may be another file moved there, not our publication.
        if (pair is null || api is null || item.Single is not {} sent || item.Upload is not {} upload || item.Member.Id is null ||
            ct.IsCancellationRequested) return false;
        if (item.Digest is null && sent.Body is {Sent: true})
        {
            item.Digest = sent.Hash!.Finish();
            // Sent bytes that are not the selected version: re-observe the source, as when the reply arrives (no read).
            UploadContent.RequireSelectedDigest(item.Member.Path, upload.Source, item.Digest);
        }
        if ((item.Digest ?? upload.ContentHash) is null) return false; // a partial send has no digest to prove: no read
        Entry? held;
        try { held = await new DropboxListing().ReadOneAsync(api, pair, item.Member.Path, ct).ConfigureAwait(false); }
        // A failed read proves neither outcome, and its own wait or refusal is not this write's: the unknown outcome stands,
        // also when the caller cancels, as for a cancelled send (an uncertain effect outlives the run's cancellation).
        catch (Exception error) when (error is not NotImplementedException) { return false; }
        if (!Proven(item, DropboxProtocol.Upload, held)) return false;
        Finish(item, DropboxProtocol.Upload, (held, null, null), false, null);
        return true;
    }

    private async Task<Pending[]> StageBatchAsync(Pending[] group, CancellationToken ct)
    {
        await Task.WhenAll(group.Where(x => x.Upload?.Content is not null).Select(async item =>
        {
            var stage = item.Upload!;
            try { item.Upload = await UploadContent.SessionAsync(send, endpoint, Routes.ContentRequestBytes, stage.Path, stage.Content!, stage.Source, ct, clock, api).ConfigureAwait(false); }
            catch (Exception error) { item.Done.TrySetException(error); }
        })).ConfigureAwait(false);
        return group.Where(item => !item.Done.Task.IsCompleted).ToArray();
    }

    private async Task SettleRepliesAsync(PairConfig? pair, string pairId, string single, string route, Pending[] group,
        HttpResponseMessage response, UploadContent.Body? body, ContentHash? hash, CancellationToken ct)
    {
        var first = group[0];
        var received = api is null ? clock.GetTimestamp() : DropboxHttp.ReceivedAt(response, clock);
        if (!response.IsSuccessStatusCode)
        {
            await RefuseGroupAsync(pair, single, route, group, response, body, received, ct).ConfigureAwait(false);
            return;
        }
        if (body is not null)
        {
            await body.CompleteAsync(ct).ConfigureAwait(false);
            first.Digest = hash!.Finish();
            UploadContent.RequireSelectedDigest(first.Member.Path, first.Upload!.Source, first.Digest);
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (group.Length == 1)
        {
            Entry? entry = pair is null ? null : single == DropboxProtocol.Delete
                ? await DropboxReply.ReadAsync(stream, DropboxReplyShapes.SelectedDelete(pair, first.Member.Id!), ct).ConfigureAwait(false)
                : await DropboxReply.ReadAsync(stream, DropboxReplyShapes.Metadata(pair,
                    single == DropboxProtocol.Upload ? "file" : single == DropboxProtocol.CreateFolder ? "folder" : null, nested: single != DropboxProtocol.Upload), ct).ConfigureAwait(false);
            await SettleAsync(pair, first, single, (entry, null, null), ct).ConfigureAwait(false);
            return;
        }
        var wait = response.Headers.RetryAfter is null ? null : DropboxHttp.RetryAfter(response, clock);
        await SettleBatchAsync(pair, pairId, route, single, group, stream, response.StatusCode, wait, received, ct).ConfigureAwait(false);
    }

    private async Task RefuseGroupAsync(PairConfig? pair, string single, string route, Pending[] group, HttpResponseMessage response,
        UploadContent.Body? body, long received, CancellationToken ct)
    {
        if (body is not null) await body.StopAsync().ConfigureAwait(false);
        var refusal = await DropboxHttp.ReadErrorAsync(response, ct).ConfigureAwait(false);
        var wait = DropboxApi.ReplyWait(response, refusal, clock);
        var fact = DropboxApi.ProviderFact(response, route, refusal);
        // One decision per response: only a singleton's route reads the create context, so the first member's serves all.
        var classified = new DropboxErrors().Classify(response.StatusCode, refusal, route, single == DropboxProtocol.CreateFolder || (single == DropboxProtocol.Upload && group[0].Revision is null),
            new(false, true, response.StatusCode == HttpStatusCode.TooManyRequests, response.StatusCode == HttpStatusCode.TooManyRequests));
        api?.ReportRefusal(response, classified, wait, received);
        foreach (var item in group)
        {
            if (classified.Disposition == FailureDisposition.TemporaryNoEffect)
                item.Done.TrySetException(ItemFailure(item.Member.Path, classified, wait, received, fact));
            else await SettleAsync(pair, item, single, (null, classified.Cause, classified.Disposition), ct,
                    SelectedIdAbsent(single == DropboxProtocol.Delete, group.Length > 1, item.Member, classified.Absent), fact).ConfigureAwait(false);
        }
    }

    private async Task SettleBatchAsync(PairConfig? pair, string pairId, string route, string single, Pending[] group,
        Stream stream, HttpStatusCode status, TimeSpan? wait, long received, CancellationToken ct)
    {
        var launch = group.Select(x => x.Member).ToArray();
        AcceptedJob? job = null;
        JobReply reply;
        if (pair is not null) (job, reply) = await DropboxReply.ReadAsync(stream, DropboxReplyShapes.Submit(pair, route, launch), ct).ConfigureAwait(false);
        else
        {
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = json.RootElement;
            if (root.TryGetProperty(".tag", out var tag) && tag.GetString() == "async_job_id")
            {
                var token = root.GetProperty("async_job_id").GetString();
                if (string.IsNullOrEmpty(token)) throw new InvalidDataException();
                job = new AcceptedJob(pairId, route, token, launch);
                reply = new JobReply.Running();
            }
            else reply = DropboxReplyShapes.Job(root, new AcceptedJob(pairId, route, string.Empty, launch));
        }
        if (job is not null)
        {
            await store.SaveJobAsync(job, CancellationToken.None).ConfigureAwait(false);
            // Index the saved job synchronously before any submitter resumes, so an overlapping page checks new coverage.
            var install = installed?.Invoke(job);
            foreach (var item in group) item.Done.TrySetResult((job, reply));
            if (install is not null) await install.ConfigureAwait(false);
            return;
        }
        if (reply is not JobReply.Terminal terminal || terminal.Members.Count != group.Length) throw new InvalidDataException();
        bool reportedBusy = false;
        await Task.WhenAll(group.Select((item, i) =>
        {
            var projected = MemberReply(terminal, i);
            var receipt = projected.Members[0];
            if (receipt.Failure == FailureDisposition.TemporaryNoEffect)
            {
                var classified = new DropboxErrors.Classified(receipt.Cause ?? TextKey.DropboxRefused, FailureDisposition.TemporaryNoEffect, true);
                if (!reportedBusy && classified.Cause == TextKey.WaitTooManyWrites)
                {
                    api?.ReportBusy(status, classified, wait, received);
                    reportedBusy = true;
                }
                item.Done.TrySetException(ItemFailure(item.Member.Path, classified, wait, received, DropboxErrors.Fact(route, status, null)));
                return Task.CompletedTask;
            }
            return SettleAsync(pair, item, single, receipt, ct, projected.AbsentOrdinals.Contains(0), DropboxErrors.Fact(route, status, null));
        })).ConfigureAwait(false);
    }

    /// <summary>Only an attributable by-ID delete miss proves absence of that selected identity.</summary>
    public static bool SelectedIdAbsent(bool delete, bool batch, JobMember member, bool absent) => !batch && delete && member.Id is not null && absent;

    /// <summary>Project one selected ordinal for a waiting caller.</summary>
    public static JobReply.Terminal MemberReply(JobReply.Terminal batch, int ordinal) => new([batch.Members[ordinal]])
        { AbsentOrdinals = batch.AbsentOrdinals.Contains(ordinal) ? SingletonAbsent : System.Collections.Frozen.FrozenSet<int>.Empty };
    private static readonly IReadOnlySet<int> SingletonAbsent = System.Collections.Frozen.FrozenSet.ToFrozenSet(new[] { 0 });

    /// <summary>Classify an exception raised while validating an already successful publication reply.</summary>
    public static JobReply.Terminal UnusableReceipt(Exception error) => error is NotImplementedException ? throw error :
        new([(null, TextKey.FailDropboxOutcomeUnknown, FailureDisposition.UnknownEffect)]);

    private static object Argument(PairConfig? pair, string route, Pending item)
    {
        var m = item.Member;
        if (route == DropboxProtocol.Delete) return string.IsNullOrEmpty(item.Revision) ? new { path = m.Id } : new { path = m.Id, parent_rev = item.Revision };
        if (route == DropboxProtocol.Move) return new { from_path = m.Id, to_path = DropboxPaths.Remote(pair!, m.Destination!) };
        var path = DropboxPaths.Remote(pair!, m.Path);
        if (route == DropboxProtocol.CreateFolder) return path;
        var stage = item.Upload!;
        object mode = item.Revision is null ? "add" : new Dictionary<string, string> { [".tag"] = "update", ["update"] = item.Revision };
        var commit = new { path, mode, autorename = false, strict_conflict = true,
            client_modified = stage.Source.Modified.UtcDateTime.ToString(DropboxProtocol.ClientModifiedFormat, CultureInfo.InvariantCulture) };
        return stage.SessionId is null ? commit : new { cursor = new { session_id = stage.SessionId, offset = stage.Total }, commit };
    }

    /// <summary>Resolve an attributable create conflict once, identically after an immediate or deferred result.</summary>
    public async Task<JobReply.Terminal> ResolveCreateClashAsync(PairConfig pair, JobMember member, JobReply.Terminal reply, CancellationToken ct)
    {
        if (member.ExclusiveCreate || reply.Members.Count != 1 || reply.Members[0] is not (null, TextKey.ClashNameTaken, FailureDisposition.Permanent)) return reply;
        try
        {
            var existing = await new DropboxListing().ReadOneAsync(api ?? throw new InvalidOperationException(), pair, member.Path, ct).ConfigureAwait(false);
            return existing is {IsFolder:true} && !string.IsNullOrWhiteSpace(existing.Id) && PathNames.Same(existing.Path, member.Path)
                ? new JobReply.Terminal([(existing, null, null)]) : reply;
        }
        catch (Exception error) when (error is not (OperationCanceledException or NotImplementedException or
            ItemFailedException { Disposition: FailureDisposition.TemporaryNoEffect }))
        { return UnusableReceipt(error); }
    }

    private async Task SettleAsync(PairConfig? pair, Pending item, string route,
        (Entry? Entry, TextKey? Cause, FailureDisposition? Failure) receipt, CancellationToken ct, bool absent = false, string? refusal = null)
    {
        try
        {
            if (route == DropboxProtocol.CreateFolder && receipt.Cause == TextKey.ClashNameTaken)
                receipt = (await ResolveCreateClashAsync(pair!, item.Member, new JobReply.Terminal([receipt]), ct).ConfigureAwait(false)).Members[0];
            if (receipt.Cause is null && receipt.Failure is null && !Proven(item, route, receipt.Entry))
                receipt = (null, TextKey.FailDropboxOutcomeUnknown, FailureDisposition.UnknownEffect);
        }
        catch (Exception error) when (error is OperationCanceledException or NotImplementedException ||
            error is ItemFailedException { Disposition: FailureDisposition.TemporaryNoEffect } && route == DropboxProtocol.CreateFolder && receipt.Cause == TextKey.ClashNameTaken)
        { item.Done.TrySetException(error); return; }
        catch (Exception error) { receipt = UnusableReceipt(error).Members[0]; }
        // An unusable receipt and an unknown refusal reach the same exact read as a lost reply; the receipt stands otherwise.
        if (receipt.Failure == FailureDisposition.UnknownEffect && await ReadBackAsync(pair, item, ct).ConfigureAwait(false)) return;
        Finish(item, route, receipt, absent, refusal);
    }

    // One proof of a publication receipt: the selected identity and, for an upload, the bytes this request sent.
    private static bool Proven(Pending item, string route, Entry? entry)
    {
        if (entry is null || string.IsNullOrEmpty(entry.Id)) return false;
        if (route == DropboxProtocol.Upload)
        {
            if ((item.Digest ?? item.Upload!.ContentHash) is not {} digest) return false;
            try { DropboxEntries.ValidateUploadResult(entry, item.Member.Path, item.Upload!.Total, digest); }
            catch (ItemFailedException) { return false; }
        }
        return route switch
        {
            DropboxProtocol.Delete => entry.Id == item.Member.Id,
            DropboxProtocol.Move => entry.Id == item.Member.Id && PathNames.Same(entry.Path, item.Member.Destination!),
            DropboxProtocol.CreateFolder => entry.IsFolder && PathNames.Same(entry.Path, item.Member.Path),
            _ => item.Member.Id is null || item.Member.Id == entry.Id
        };
    }

    private void Finish(Pending item, string route, (Entry? Entry, TextKey? Cause, FailureDisposition? Failure) receipt, bool absent, string? refusal)
    {
        bool settled = receipt.Cause is null && receipt.Failure is null;
        if (settled && route == DropboxProtocol.Upload) api?.TransferFinished(true);
        item.Done.TrySetResult((null, new JobReply.Terminal([receipt]) { AbsentOrdinals = absent ? SingletonAbsent : System.Collections.Frozen.FrozenSet<int>.Empty,
            Refusal = settled ? null : refusal }));
    }

    internal static ItemFailedException ItemFailure(string path, DropboxErrors.Classified failure, TimeSpan? wait, long started, string? provider = null) => new(path, failure.Cause, null)
    {
        Disposition=failure.Disposition, ProviderWait=wait, ProviderWaitStarted=wait is null ? null : started, Provider=provider
    };

    private sealed class Pending(JobMember member, string? revision, DropboxStaged? upload)
    {
        internal readonly JobMember Member = member;
        internal readonly string? Revision = revision;
        internal DropboxStaged? Upload = upload;
        internal string? Digest;
        internal (UploadContent.Body? Body, ContentHash? Hash)? Single; // set only for a group of one: what its one request sent
        internal readonly TaskCompletionSource<(AcceptedJob?, JobReply)> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
