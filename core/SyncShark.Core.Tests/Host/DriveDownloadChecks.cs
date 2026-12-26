using System.Diagnostics;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;
using SyncShark.Host;
using Server = SyncShark.Host.Host;

namespace SyncShark.Core.Tests.Host;

internal static class DriveDownloadChecks
{
    public static async Task Run() {
        var run=Directory.CreateTempSubdirectory();
        try {
            var target=DriveImages.NewBody(run.FullName);
            byte[] content=[4,2]; using var hash=new ContentHash(); hash.Append(content);
            var metadata=JsonSerializer.Serialize(new Dictionary<string,object> { [".tag"]="file",["id"]="id:file",["rev"]="first",["path_display"]="/doc",["size"]=content.Length,["client_modified"]=DateTimeOffset.UnixEpoch,["content_hash"]=hash.Finish() });
            using var http=new HttpClient(new DropboxProviderChecks.ReplyWire((request,_)=>{
                if(Routes.NameOf(request.RequestUri)==DropboxProtocol.GetMetadata) return DropboxProviderChecks.Json(metadata);
                Check.Require(Routes.NameOf(request.RequestUri)==DropboxProtocol.Download,"Unexpected download route");
                try {Directory.Move(target,target+"-moved"); throw new InvalidDataException("A mounted download allowed its target to move");}
                catch(IOException e) when(e.HResult==LocalErrors.SharingViolationHResult) { }
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(content),Headers={{"Dropbox-API-Result",metadata}}});
            }));
            var scope=DropboxProviderChecks.BoundApi(http,TimeProvider.System); var provider=new DropboxProvider(scope,new Dispatcher(scope));
            // The body lies in this test's own image root, as that of a mounted drive does, so it gets no note.
            var notes=ResourceNames.DownloadNotes(Path.Combine(run.FullName,"unused"));
            var files=new LocalWrites { DriveImageRoot=run.FullName, DownloadNotes=notes, RecoveryRoot=Convergence.PcUser.Bin };
            var host=new Server(_=>Task.FromResult<(IRemoteReader, IRemoteWriter, IAccountFiles?)>((provider,provider,provider)), files, HostContractChecks.Fixture.Observe){PublishTopology=_=>{}};
            var root=run.FullName; var commands=new Commands(root,scope,new CredentialStoreChecks.Vault().Store());
            var account=Connections.CreateConnectionId("fixture-account"); commands.Connections.SetConnected(root,ref root,account,true);
            host.Attach(null,null,Path.Combine(root,"unused"),Path.Combine(root,"logs"),()=>{});
            var slot=host.Drives.DriveSlot(account);
            try {
                await host.StartAsync(default); var api=new HostApi(host,commands);
                using var process=Process.GetCurrentProcess(); using var lifetime=new MemoryStream(); using var work=new MemoryStream();
                slot.Child=new HostDrives.Child(account,new('X',"Test"),run.FullName){Process=process,Lifetime=lifetime};
                var peer=new HostApi.DrivePeer(api,(await api.MatchDrive(process))!,work);
                var rows=new List<ItemOutcome>();
                Task<ApiResult> Call(string method,object input)=>peer.Call(ApiWire.CallFrame(method,input,api.instance),default,row=>{rows.Add((ItemOutcome)row!);return Task.CompletedTask;});
                Check.Require((await Call("host.get",new Empty())).IsOk(),"Work pipe not admitted");
                using var app=LogFiles.OpenApp(root);
                var result=await Call("item.download",new ItemDownload(account,[new("doc","first")],target));
                Check.Require(result.IsOk() && rows is [{Status:ApiResult.Ok,Value:string path}] && path==Path.Combine(target,"doc") && File.ReadAllBytes(path).SequenceEqual(content),"Download did not publish the verified bytes into the held body: "+(rows.FirstOrDefault()?.Reason ?? result.Reason));
                Check.Require(!Directory.Exists(notes),"A file of a mounted drive got a note");
                var logged = RunLogChecks.ProcessLines(root);
                Check.Require(logged.Single().EndsWith(LogLine.Of("Issue",nameof(ItemDownload),"doc","",ApiResult.Ok),StringComparison.Ordinal),"Download did not log exactly one row or exposed the local result");
                metadata="""{".tag":"file","id":"id:unknown","path_display":"/unknown","size":1,"client_modified":"1970-01-01T00:00:07Z"}""";
                var stat=await Call("item.stat",new ItemStat(account,Path:"unknown"));
                Check.Require(stat.IsOk() && stat.Value is ItemMetadata {Id:"id:unknown",IsFolder:false,Rev:null,Size:null},"Missing revision hid the file identity from the drive");
            } finally {slot.Child=null; await HostWaits.Comes("the host stopped",host.StopAsync(default));}
        } finally {run.Delete(true);}
    }
}
