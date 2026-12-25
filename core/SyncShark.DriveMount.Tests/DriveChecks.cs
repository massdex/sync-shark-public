using SyncShark.Core.Act;
using System.Runtime.InteropServices;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.DriveMount.Tests;

internal static class DriveChecks
{
    internal static async Task Run() {
        using(var f=new DriveFixture()) {
            f.Files["doc"]=("d","before",[1,2,3]);
            var h=f.Open("doc",true);
            var reader=f.Open("doc");
            Check.Require(f.Volume.Open("\\doc",0,2,out _,out _,out _,out _)==Fsp.FileSystemBase.STATUS_SHARING_VIOLATION,"Second writer admitted");
            Check.Require(!f.Calls.Any(c=>c.Method=="item.download"),"Metadata open loaded the file");
            Check.Require(f.Volume.SetBasicInfo(h.Node,h.Descriptor,uint.MaxValue,0,0,1,0,out _)==Fsp.FileSystemBase.STATUS_NOT_SUPPORTED,"Clean timestamp update accepted");
            Write(f,h,1,[9]);
            Check.Require(Read(f,reader,0,4).SequenceEqual(new byte[]{1,9,3}),"Readers did not share completed writes");
            f.Volume.Flush(h.Node,h.Descriptor,out _);
            f.Close(h);
            f.Close(reader);
            Check.Require(f.Calls.Count(c=>c.Method=="item.download")==1 && f.Calls.Count(c=>c.Method=="item.upload")==1,"Repeated transfer");
            var zero=f.Open("zero",true,true);
            f.Close(zero);
            Check.Require(f.Files["zero"].Body is [],"Empty create was not published");
        }
        UnconfirmedOutcomes();
        await DrainCutoff();
        RetainedRows();
        UnplacedRows();
        RenamedWhileOpen();
        Disposition();
        FullFolder();
        ChangedFolder();
        Browse();
        DirectoryMarkers();
        ClosedDestinationConflict();
        foreach(var disposition in new[]{ApiResult.Ok,ApiResult.Conflict,ApiResult.Refused,ApiResult.Unknown,"delete failure"}) Replace(disposition);
        using(var f=new DriveFixture()) {
            using var app = Cli.Shared.LogFiles.OpenApp(f.Root.FullName);
            f.Files["doc"]=("d","before",[1]);
            var old=f.Open("doc",true);
            var r=f.Open("doc");
            Write(f,old,0,[7]);
            f.UploadError=ApiResult.Unknown;
            try {
                f.Volume.Flush(old.Node,old.Descriptor,out _);
                throw new InvalidDataException("Flush did not report failure");
            } catch(IOException) { }
            f.Close(old);
            var keep=f.Notices.Single().LocalPath;
            Check.Require(f.Calls.Count(c=>c.Method=="item.upload")==1,"Unconfirmed commit replayed");
            app.Dispose();
            var records = File.ReadAllLines(Directory.GetFiles(ResourceNames.LogDirectory(f.Root.FullName)).Single());
            Check.Require(records.Count(x=>x.Contains("\tSave\tdoc\t"))==1 && records.Count(x=>x.Contains("\tDetach\tdoc\t"))==1 && records.All(x=>!x.Contains(f.Root.FullName)),"Failed drive save did not retain a single save and detach result");
            f.UploadError=null;
            var next=f.Open("doc",true);
            f.Volume.SetFileSize(next.Node,next.Descriptor,0,false,out _);
            Write(f,next,0,[8]);
            f.Close(next);
            f.Volume.Stop();
            f.Close(r);
            Check.Require(File.ReadAllBytes(keep).SequenceEqual(new byte[]{7}) && f.Files["doc"].Body is [8],"Later save or stop damaged a failed save");
        }
        LoggedReasons();
    }
    // Windows gets no answer from a close, so the log is the only place for these reasons.
    private static void LoggedReasons() {
        using var f=new DriveFixture();
        var app=Cli.Shared.LogFiles.OpenApp(f.Root.FullName);
        f.Files["doc"]=("d","before",[1]);
        f.DeleteError=ApiResult.Failed;
        f.Report=row=>row with {Reason="refused by the account"};
        var refused=f.Open("doc");
        f.Volume.SetDelete(refused.Node,refused.Descriptor,"",true);
        f.Volume.Cleanup(refused.Node,refused.Descriptor,"",Fsp.FileSystemBase.CleanupDelete);
        f.Volume.Close(refused.Node,refused.Descriptor);
        f.Report=null;
        var full=f.Open("full",true,true);
        Write(f,full,0,[7]);
        f.UploadError=ApiResult.Unknown;
        f.KeepError=new("no space for the marker");
        f.Close(full);
        app.Dispose();
        var records=File.ReadAllLines(Directory.GetFiles(ResourceNames.LogDirectory(f.Root.FullName)).Single());
        Check.Require(records.Any(x=>x.Contains("\tCleanup\tdoc\t") && x.Contains("refused by the account")),"The reason of a refused delete was dropped");
        Check.Require(records.Any(x=>x.Contains("\tDetach\tfull\t") && x.Contains("no space for the marker") && x.Contains("image")),"A failed save without its marker was not named with its reason and file");
    }
    private static void UnconfirmedOutcomes() {
        foreach(var fault in new[]{"source","destination","identity","terminal"}) {
            using var f=new DriveFixture();
            var file=f.Open("doc",true,true);
            Write(f,file,0,[7]);
            f.Report=row=>fault switch {"source"=>row with {Path="other"},"destination"=>row with {Destination="other"},"identity"=>row with {Value=null},_=>row};
            if(fault=="terminal") f.AfterCommit=ApiResult.Unknown;
            bool refused=false;
            try {f.Volume.Flush(file.Node,file.Descriptor,out _);}
            catch(Exception e) when(e is IOException or InvalidOperationException) {refused=true;}
            Check.Require(refused,"Unconfirmed upload acknowledged");
            f.Close(file);
            Check.Require(f.Calls.Count(x=>x.Method=="item.upload")==1 && File.ReadAllBytes(f.Notices.Single().LocalPath).SequenceEqual(new byte[]{7}),"Replayed a committed upload or lost its retained bytes");
        }
    }
    private static async Task DrainCutoff() {
        using var f=new DriveFixture();
        var h=f.Open("open",true,true);
        Write(f,h,0,[7]);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settle=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.BeforeUpload=async ()=>{
            entered.SetResult();
            await settle.Task;
        };
        var stopped=Task.Run(f.Volume.Stop);
        try {
            if(await Task.WhenAny(entered.Task,stopped)==stopped) {
                await stopped;
                throw new InvalidDataException("Stop returned without entering the upload");
            }
            try {
                Write(f,h,0,[8]);
                throw new InvalidDataException("Late mutation succeeded after quiesce");
            }catch(IOException) { }
            Check.Require(!stopped.IsCompleted,"Stop did not wait for the terminal upload");
        }finally {settle.TrySetResult();}
        await stopped;
        Check.Require(f.Files["open"].Body is [7] && f.Calls.Count(c=>c.Method=="item.upload")==1,"Drain replayed or lost the last write");
    }
    private static void RetainedRows() {
        using var f=new DriveFixture();
        var run=f.Root.CreateSubdirectory(ResourceNames.NewId());
        var saves=new List<FailedSaveRow>();
        foreach(var reason in new[]{"lost reply","conflict"}) {
            var body=DriveImages.NewBody(run.FullName);
            var file=Path.Combine(body,"failed.json");
            File.WriteAllBytes(file,[1]);
            var save=new FailedSaveRow("account","doc",reason,file);
            saves.Add(save);
            DriveImages.KeepFailedSave(save);
        }
        var incomplete=DriveImages.NewBody(run.FullName);
        File.WriteAllBytes(Path.Combine(incomplete,"doc"),[2]);
        File.WriteAllText(Path.Combine(Directory.GetParent(incomplete)!.FullName,"failed.json"),"{");
        Check.Require(DriveImages.ReadFailedSaves(f.Root.FullName).ToHashSet().SetEquals(saves),"Restart lost distinct retained images or followed incomplete metadata");
        File.Move(saves[0].LocalPath,Path.Combine(f.Root.FullName,"recovered"));
        Check.Require(DriveImages.ReadFailedSaves(f.Root.FullName).SequenceEqual(saves.Skip(1)),"Removed image still reported");
    }
    // A label that could not be finished stays beside the image. Its save is listed; an image without any label is still in use.
    private static void UnplacedRows() {
        using var f=new DriveFixture();
        var run=f.Root.CreateSubdirectory(ResourceNames.NewId());
        string Image(byte content) {
            var file=Path.Combine(DriveImages.NewBody(run.FullName),"image");
            File.WriteAllBytes(file,[content]);
            return file;
        }
        string Beside(string image)=>Directory.GetParent(image)!.Parent!.FullName;
        var blocked=new FailedSaveRow("account","doc","lost reply",Image(1));
        Directory.CreateDirectory(Path.Combine(Beside(blocked.LocalPath),"failed.json"));
        bool refused=false;
        try { DriveImages.KeepFailedSave(blocked); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { refused=true; }
        Check.Require(refused,"The label was published over an occupied name");
        var expected=new List<FailedSaveRow> {blocked};
        foreach(var written in new[]{"","{\"account\":\"acc"}) { // What a full disk leaves of a label.
            var image=Image(2);
            File.WriteAllText(Path.Combine(Beside(image),ResourceNames.NewId()),written);
            expected.Add(new("","",Text.Get(TextKey.DriveSaveUnplaced),image));
        }
        Image(3);
        var rows=DriveImages.ReadFailedSaves(f.Root.FullName);
        Check.Require(rows.ToHashSet().SetEquals(expected) && rows.Length==expected.Count,"A kept save without its label is not listed, or a save in progress is: "+string.Join("; ",rows.Select(r=>r.ToString())));
        Check.Require(File.ReadAllBytes(blocked.LocalPath) is [1],"Listing changed the kept bytes");
    }
    private static void RenamedWhileOpen() {
        var failures=new List<string>();
        // Browsed: a reader opened from the folder's listing, which holds no hash, is there before the writer.
        foreach(bool browsed in new[]{false,true}) foreach(var state in new[]{"save","listed","delete","edited elsewhere","edited before"}) {
            using var f=new DriveFixture();
            f.Files["doc"]=("d","before",[1]);
            (object Node,object Descriptor)? reader=null;
            if(browsed) {
                var folder=f.Open("");
                object rows=null!;
                while(f.Volume.ReadDirectoryEntry(folder.Node,folder.Descriptor,null!,null!,ref rows,out _,out _)) { }
                reader=f.Open("doc");
                f.Close(folder);
                Check.Require(!f.Calls.Any(c=>c.Method=="item.stat" && c.Input.TryGetProperty("path",out var asked) && asked.GetString()=="doc"),"Setup: the reader was not opened from the listing");
            }
            var h=f.Open("doc",true);
            Write(f,h,0,[6]);
            if(state=="edited before") f.Files["doc"]=("d","other",[5]);
            Check.Require(f.Volume.Rename(h.Node,h.Descriptor,"\\doc","\\renamed",false)==0,"Rename of an open file refused");
            if(state=="listed") {
                var root=f.Open("");
                object context=null!;
                while(f.Volume.ReadDirectoryEntry(root.Node,root.Descriptor,null!,null!,ref context,out _,out _)) { }
                f.Close(f.Open("renamed"));
                f.Close(root);
            }
            if(state=="edited elsewhere") f.Files["renamed"]=("d","other",[5]);
            Write(f,h,0,[7]);
            if(state=="delete") {
                f.Volume.SetDelete(h.Node,h.Descriptor,"",true);
                f.Volume.Cleanup(h.Node,h.Descriptor,"",Fsp.FileSystemBase.CleanupDelete);
                f.Volume.Close(h.Node,h.Descriptor);
                if(f.Files.Count!=0) failures.Add($"delete, browsed {browsed}: the renamed file stayed");
            } else {
                f.Close(h);
                bool other=state is "edited elsewhere" or "edited before";
                if(f.Files["renamed"].Body is not [var now] || now!=(other ? 5 : 7) || f.Notices.Count!=(other ? 1 : 0)) failures.Add($"{state}, browsed {browsed}: the save was refused or replaced another version");
                if(other && (f.Notices is not [var kept] || File.ReadAllBytes(kept.LocalPath) is not [7])) failures.Add($"{state}, browsed {browsed}: the refused bytes were not kept");
            }
            if(reader is {} still) f.Close(still);
            f.Volume.Stop();
        }
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    }
    private static void ClosedDestinationConflict() {
        using var f=new DriveFixture();
        f.Files["doc"]=("d","fresh",[1]);
        f.Files["temp"]=("t","source",[2]);
        var source=f.Open("temp");
        f.BeforeUpload=()=>{
            f.Files["doc"]=("d","concurrent",[3]);
            return Task.CompletedTask;
        };
        try {
            f.Volume.Rename(source.Node,source.Descriptor,"\\temp","\\doc",true);
            throw new InvalidDataException("Replace did not report the conflict");
        }
        catch(IOException) { }
        f.Close(source);
        Check.Require(f.Calls.Single(c=>c.Method=="item.upload").Input.GetProperty("items")[0].GetProperty("ifRev").GetString()=="fresh","Closed destination revision was not used");
        Check.Require(!f.Calls.Any(c=>c.Method=="item.delete") && f.Files["doc"].Rev=="concurrent" && File.ReadAllBytes(f.Notices.Single().LocalPath).SequenceEqual(new byte[]{2}),"Conflicted replacement lost a version");
    }
    private static void Disposition() {
        using var f=new DriveFixture();
        var h=f.Open("unpublished",true,true);
        f.Volume.SetDelete(h.Node,h.Descriptor,"",true);
        f.Volume.Flush(h.Node,h.Descriptor,out _);
        f.Volume.Cleanup(h.Node,h.Descriptor,"",Fsp.FileSystemBase.CleanupDelete);
        f.Volume.Close(h.Node,h.Descriptor);
        Check.Require(!f.Calls.Any(c=>c.Method is "item.upload" or "item.delete"),"Deleting an unpublished file performed remote work");
        f.Files["doc"]=("d","old",[1]);
        h=f.Open("doc",true);
        Write(f,h,0,[2]);
        f.Volume.SetDelete(h.Node,h.Descriptor,"",true);
        f.Volume.SetDelete(h.Node,h.Descriptor,"",false);
        f.Close(h);
        Check.Require(f.Files["doc"].Body is [2],"Cancelling delete lost the pending write");
        foreach(bool onClose in new[]{true,false}) foreach(bool folder in new[]{true,false}) {
            using var drive=new DriveFixture();
            var name=folder ? "folder" : "file";
            var path="\\"+name;
            var id="id:"+name;
            byte[]? body=folder ? null : [];
            drive.Files.Add(name,(id,null,body));
            var volume=drive.Volume;
            var options=onClose ? Fsp.FileSystemBase.FILE_DELETE_ON_CLOSE : 0u;
            Check.Require(volume.Open(path,options,(uint)System.Security.AccessControl.FileSystemRights.Delete,out var node,out var desc,out var info,out _)==0 &&
                ((info.FileAttributes & (uint)FileAttributes.Directory)!=0)==folder,"Cold delete open failed or returned the wrong kind");
            if(!onClose) Check.Require(volume.SetDelete(node,desc,path,true)==0,"Delete disposition refused");
            volume.Cleanup(node,desc,path,Fsp.FileSystemBase.CleanupDelete);
            var item=drive.Calls.Single(c=>c.Method=="item.delete").Input.GetProperty("items").EnumerateArray().Single();
            Check.Require(item.GetProperty("path").GetString()==name && item.GetProperty("id").GetString()==id && !item.TryGetProperty("rev",out _),"Wrong revisionless delete selection");
            drive.Files.Add(name,(id,null,body));
            var restored=drive.Open(name);
            Check.Require(restored.Node!=node,"Deleted name or ID still held");
            drive.Close(restored);
            volume.Close(node,desc);
        }
    }
    // Explorer removes the contents first; a program that asks for a full folder in one go is refused, as on a normal drive.
    private static void FullFolder() {
        foreach(bool onClose in new[]{true,false}) {
            using var f=new DriveFixture();
            f.Files.Add("folder",("id:folder",null,null));
            f.Files.Add("folder/child",("id:child","1",[1]));
            const uint delete=(uint)System.Security.AccessControl.FileSystemRights.Delete;
            const int full=Fsp.FileSystemBase.STATUS_DIRECTORY_NOT_EMPTY;
            int Remove(string name) {
                var path="\\"+name.Replace('/','\\');
                int status=f.Volume.Open(path,onClose ? Fsp.FileSystemBase.FILE_DELETE_ON_CLOSE : 0u,delete,out var node,out var desc,out _,out _);
                if(status!=0) return status;
                if(!onClose) status=f.Volume.SetDelete(node,desc,path,true);
                f.Volume.Cleanup(node,desc,path,status==0 ? Fsp.FileSystemBase.CleanupDelete : 0);
                f.Volume.Close(node,desc);
                return status;
            }
            Check.Require(Remove("folder")==full && !f.Calls.Any(c=>c.Method=="item.delete") && f.Files.Count==2,"A full folder was removed in one go");
            Check.Require(Remove("folder/child")==0 && Remove("folder")==0 && f.Files.Count==0,"An emptied folder was not removed");
            f.Files.Add("folder",("id:folder",null,null));
            var pending=f.Open("folder/new",true,true);
            Check.Require(Remove("folder")==full,"A folder with an unsaved new file was removed");
            f.Close(pending);
            f.Volume.Stop();
        }
    }
    private const uint DeleteAccess=(uint)System.Security.AccessControl.FileSystemRights.Delete;
    private static int MarkDelete(DriveFixture f,bool onClose,out object node,out object desc) {
        int status=f.Volume.Open("\\folder",onClose ? Fsp.FileSystemBase.FILE_DELETE_ON_CLOSE : 0u,DeleteAccess,out node,out desc,out _,out _);
        return status==0 && !onClose ? f.Volume.SetDelete(node,desc,"\\folder",true) : status;
    }
    // The answer is for the folder that would go, at the moment it would go: Dropbox deletes it by ID with whatever it then holds.
    private static void ChangedFolder() {
        const int full=Fsp.FileSystemBase.STATUS_DIRECTORY_NOT_EMPTY;
        var failures=new List<string>();
        foreach(var state in new[]{"moved and replaced","warm empty listing","child before close","child while the deletion waits","unreadable"}) foreach(bool onClose in new[]{true,false}) {
            bool late=state.StartsWith("child ",StringComparison.Ordinal); // After the program was told yes.
            using var f=new DriveFixture();
            using var app=Cli.Shared.LogFiles.OpenApp(f.Root.FullName);
            f.Files.Add("folder",("id:folder",null,null));
            var held=f.Open("folder");
            object context=null!;
            if(state=="warm empty listing") Check.Require(!f.Volume.ReadDirectoryEntry(held.Node,held.Descriptor,null!,null!,ref context,out _,out _) && f.WatchCalls==1,"The empty listing was not kept");
            if(state=="moved and replaced") {
                f.Files.Remove("folder");
                f.Files.Add("elsewhere",("id:folder",null,null));
                f.Files.Add("elsewhere/child",("id:child","1",[1]));
                f.Files.Add("folder",("id:other",null,null));
            }
            if(state=="warm empty listing") f.Files.Add("folder/child",("id:child","1",[1]));
            if(state=="child while the deletion waits") f.WhileDeleteWaits=()=>f.Files.Add("folder/child",("id:child","1",[1]));
            f.FailListing=state=="unreadable";
            object? node=null,desc=null;
            int status;
            try { status=MarkDelete(f,onClose,out node!,out desc!); }
            catch(IOException) { status=Fsp.FileSystemBase.STATUS_UNEXPECTED_IO_ERROR; }
            if(late) {
                if(status!=0) failures.Add($"{state}, on close {onClose}: an empty folder was refused");
                if(state=="child before close") f.Files.Add("folder/child",("id:child","1",[1]));
            } else if(status!=(state=="unreadable" ? Fsp.FileSystemBase.STATUS_UNEXPECTED_IO_ERROR : full)) failures.Add($"{state}, on close {onClose}: status {status:X8}");
            if(node!=null) {
                f.Volume.Cleanup(node,desc!,"\\folder",status==0 ? Fsp.FileSystemBase.CleanupDelete : 0);
                f.Volume.Close(node,desc!);
            }
            f.Close(held);
            f.Volume.Stop();
            if(!f.Files.ContainsKey("folder") || f.Calls.Count(c=>c.Method=="item.delete")!=(late ? 1 : 0)) failures.Add($"{state}, on close {onClose}: the folder was removed");
            app.Dispose();
            var logs=ResourceNames.LogDirectory(f.Root.FullName);
            var reason=state=="unreadable" ? "incomplete listing" : late ? Text.Get(TextKey.InfoFolderKept) : new System.ComponentModel.Win32Exception(145).Message;
            var records=Directory.Exists(logs) ? File.ReadAllLines(Directory.GetFiles(logs).Single()).Count(x=>x.Contains("\tfolder\t") && x.Contains(reason)) : 0;
            if(records!=1) failures.Add($"{state}, on close {onClose}: {records} log lines name the refusal and its reason");
        }
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    }
    private static void BrowseContinuation(bool replay,bool deleteMarker,bool prefix=true) {
        using var f=new DriveFixture();
        if(prefix) f.Files.Add("prefix",("prefix","rev",[]));
        foreach(var name in new[]{"a","b","c"}) f.Files.Add(name,(name,"rev",[]));
        var root=f.Open("");
        object context=null!;
        bool Next(string? marker,out string name)=>f.Volume.ReadDirectoryEntry(root.Node,root.Descriptor,null!,marker!,ref context,out name,out _);
        while(Next(null,out _)) { }
        context=null!;
        if(prefix) Check.Require(Next(null,out var prior) && prior=="prefix","Missing prefix");
        Check.Require(Next(null,out var row) && row=="a" && f.ListCalls==1,"Continuation was not warm");
        if(replay) {
            Check.Require(Next(null,out row) && row=="b","Missing overflow row");
            context=null!;
        }
        f.Files.Remove(deleteMarker ? "a" : "b");
        var change=f.Change;
        f.Change=new();
        change.SetResult();
        var marker=replay ? "a" : null;
        if(deleteMarker) {
            Check.Require(Next(marker,out row) && row=="b","Deleted marker hid or replayed a directory entry");
            if(replay) {
                context=null!;
                Check.Require(Next(marker,out row) && row=="b","Tiny buffer lost its row after marker deletion");
            }
        }
        Check.Require(Next(marker,out row) && row=="c" && !Next(null,out _),"Invalidation returned a deleted row or lost its successor");
        f.Close(root);
        f.Volume.Stop();
    }
    private static void BrowseAcrossPages() {
        using var f=new DriveFixture {SingleRowPages=true};
        f.Files.Add("a",("a","rev",[]));
        f.Files.Add("b",("b","rev",[]));
        var root=f.Open("");
        object context=null!;
        bool Next(out string name)=>f.Volume.ReadDirectoryEntry(root.Node,root.Descriptor,null!,null!,ref context,out name,out _);
        Check.Require(Next(out var row) && row=="a" && Next(out row) && row=="b","Page boundary lost a child");
        var calls=f.Calls.Count;
        f.Close(f.Open("b"));
        Check.Require(f.Calls.Count==calls,"Current page not available to child lookups");
        f.Close(f.Open("a"));
        Check.Require(f.Calls.Count==calls+1,"Earlier page still retained");
        Check.Require(!Next(out _) && f.WatchCalls==0,"A partial cache was published as a complete view");
        context=null!;
        Check.Require(Next(out row) && row=="a" && f.ListCalls==2,"Large folder did not stream anew");
        f.Close(root);
        f.Volume.Stop();
    }
    // Only a change of the listed folder, or of a folder above it, starts its list again; a copy to another folder goes on beside it.
    private static void BrowseDuringChanges() {
        const int count=500, elsewhere=50;
        using var f=new DriveFixture();
        f.Files.Add("top",("top",null,null));
        f.Files.Add("top/big",("big",null,null));
        f.Files.Add("other",("other",null,null));
        for(int i=0;i<count;i++) f.Files.Add($"top/big/file{i}",($"id{i}","rev",[]));
        (int Rows,int Lists) List(Action<int> during) {
            var folder=f.Open("top/big");
            object context=null!;
            int before=f.ListCalls;
            var names=new HashSet<string>();
            try {
                while(f.Volume.ReadDirectoryEntry(folder.Node,folder.Descriptor,null!,null!,ref context,out var name,out _)) {
                    Check.Require(names.Add(name),"A row came twice");
                    during(names.Count);
                }
            } finally { f.Close(folder); }
            return (names.Count,f.ListCalls-before);
        }
        void Create(string path)=>f.Close(f.Open(path,true,true));
        var failures=new List<string>();
        var copy=List(row=>{ if(row<=elsewhere) Create($"other/new{row}"); });
        Console.WriteLine($"{count} children while {elsewhere} items change elsewhere: {copy.Lists} listings");
        if(copy!=(count,1)) failures.Add($"changes elsewhere: {copy}");
        Create("other/late");
        var kept=List(_=>{ });
        if(kept!=(count,0)) failures.Add($"a kept list after a change elsewhere: {kept}");
        Create("top/big/first"); // Ends the kept list.
        var inside=List(row=>{ if(row==1) Create("top/big/second"); });
        if(inside!=(count+2,2)) failures.Add($"a new child: {inside}");
        Create("top/big/third");
        var moved=List(row=>{
            if(row!=1) return;
            var above=f.Open("top");
            Check.Require(f.Volume.Rename(above.Node,above.Descriptor,"\\top","\\gone",false)==0,"The folder above could not be renamed");
            f.Close(above);
        });
        if(moved!=(1,2)) failures.Add($"a folder above renamed: {moved}");
        f.Volume.Stop();
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    }
    private static void Browse() {
        foreach(bool replay in new[]{false,true}) foreach(bool deleteMarker in new[]{false,true}) BrowseContinuation(replay,deleteMarker);
        BrowseContinuation(true,true,prefix:false);
        BrowseAcrossPages();
        BrowseDuringChanges();
        foreach(var count in new[]{2,29}) {
            using var f=new DriveFixture();
            for(int i=0;i<count;i++) f.Files.Add($"file{i}",($"id{i}","rev",[1]));
            int List() {
                var root=f.Open("");
                object context=null!;
                int seen=0;
                try {
                    while(f.Volume.ReadDirectoryEntry(root.Node,root.Descriptor,null!,null!,ref context,out var name,out _)) {
                        byte[] security=null!;
                        Check.Require(f.Volume.GetSecurityByName("\\"+name,out _,ref security)==0,"Listed child name missing");
                        var child=f.Open(name);
                        f.Close(child);
                        seen++;
                    }
                } finally { f.Close(root); }
                return seen;
            }
            Check.Require(List()==count && f.ListCalls==1 && f.Calls.Count==1 && f.Calls[0].Method=="item.stat","Cold browse must only stat the root and list once");
            Check.Require(List()==count && f.ListCalls==1 && f.Calls.Count==1 && f.WatchCalls==1,"Reopen made remote calls");
            f.Files.Add("new",("new","rev",[]));
            var change=f.Change;
            f.Change=new();
            change.SetResult();
            Check.Require(List()==count+1 && f.ListCalls==2 && f.WatchCalls==2,"Change did not invalidate the listing");
            Console.WriteLine($"{count} children: cold 1 list, 0 child stats; warm 0 calls; after change 1 list");
            var created=f.Open("local",true,true);
            f.Close(created);
            Check.Require(List()==count+2 && f.ListCalls==3,"Local upload did not invalidate the listing");
            var failed=f.Change;
            f.Change=new();
            failed.SetResult();
            f.FailListing=true;
            try {
                List();
                throw new InvalidDataException("Partial listing succeeded");
            } catch(IOException) { }
            f.FailListing=false;
            Check.Require(List()==count+2 && f.ListCalls==5,"Failed listing was cached");
            f.Volume.Stop();
        }
    }
    private static void DirectoryMarkers() {
        using var f=new DriveFixture();
        f.Files["a"]=("a","1",[1]);
        f.Files["b"]=("b","1",[2]);
        var root=f.Open("");
        object context=null!;
        bool Next(string? marker,out string name)=>f.Volume.ReadDirectoryEntry(root.Node,root.Descriptor,null!,marker!,ref context,out name,out _);
        Check.Require(Next(null,out var a) && a=="a" && Next(null,out var b) && b=="b","Directory listing did not yield both names");
        context=null!;
        Check.Require(Next("a",out b) && b=="b" && !Next("a",out _),"Tiny buffer lost its unreturned entry");
        var pending=f.Open("pending",true,true);
        var other=f.Open("other/child",true,true);
        context=null!;
        Check.Require(Next(null,out a) && a=="a" && Next(null,out b) && b=="b" && Next(null,out var child) && child=="pending" && !Next(null,out _),
            "Restart lost a pending child or included a different folder");
        f.Close(other);
        f.Close(pending);
        f.Close(root);
        f.Volume.Stop();
    }
    private static void Replace(string result) {
        using var f=new DriveFixture();
        f.Files["doc"]=("d","old",[1]);
        f.Files["temp"]=("t","source",[2]);
        var target=f.Open("doc");
        var source=f.Open("temp",true);
        Check.Require(Read(f,target,0,1) is [1] && Read(f,source,0,1) is [2],"Wrong initial image");
        Write(f,source,0,[9]);
        if(result==ApiResult.Conflict) f.Files["doc"]=("d","concurrent",[3]);
        if(result is ApiResult.Unknown or ApiResult.Refused)f.UploadError=result;
        if(result=="delete failure")f.DeleteError=ApiResult.Unknown;
        try {
            f.Volume.Rename(source.Node,source.Descriptor,"\\temp","\\doc",true);
            Check.Require(result==ApiResult.Ok,"Unexpected replace success");
        }
        catch(IOException) when(result is ApiResult.Conflict or ApiResult.Unknown or "delete failure") { }
        catch(UnauthorizedAccessException) when(result==ApiResult.Refused) { }
        var upload=f.Calls.Single(c=>c.Method=="item.upload");
        Check.Require(upload.Input.GetProperty("items")[0].GetProperty("ifRev").GetString()=="old","Replacement used a fresh revision");
        var deletion=f.Calls.Where(c=>c.Method=="item.delete").ToArray();
        bool confirmed=result is ApiResult.Ok or "delete failure";
        Check.Require(deletion.Length==(confirmed?1:0) && deletion.All(c=>c.Input.GetProperty("items")[0].GetProperty("id").GetString()=="t"),"Replacement deleted the wrong version");
        Check.Require(Read(f,source,0,1) is [9] && Read(f,target,0,1).Single()==(confirmed?9:1),"Replace split or lost a live image");
        Check.Require(f.Volume.SetFileSize(source.Node,source.Descriptor,0,false,out _)==Fsp.FileSystemBase.STATUS_ACCESS_DENIED &&
            f.Volume.SetFileSize(target.Node,target.Descriptor,0,false,out _)==Fsp.FileSystemBase.STATUS_ACCESS_DENIED,"Retired source or read-only target accepted a mutation");
        var reopened=f.Open("doc");
        Check.Require(reopened.Node==target.Node,"Destination no longer resolves to its open identity");
        f.Close(reopened);
        Check.Require(f.Files["doc"].Id=="d" && f.Files.ContainsKey("temp")== (result!=ApiResult.Ok),"Unexpected identity or source deletion");
        if(result==ApiResult.Ok) {
            f.Files.Add("temp",("t","restored",[4]));
            var restored=f.Open("temp");
            Check.Require(restored.Node!=source.Node && Read(f,restored,0,1) is [4],"Retired name or ID still held");
            f.Close(restored);
        }
        f.Close(source);
        f.Close(target);
        Check.Require(f.Calls.Count(c=>c.Method=="item.upload")==1 && f.Notices.Count==(confirmed?0:1),"Cleanup replayed or lost the save");
        if(!confirmed) Check.Require(File.ReadAllBytes(f.Notices.Single().LocalPath).SequenceEqual(new byte[]{9}),"Failed replacement lost the attempted image");
    }
    private static void Write(DriveFixture f,(object Node,object Descriptor) h,ulong offset,byte[] bytes) {
        var pinned=GCHandle.Alloc(bytes,GCHandleType.Pinned);
        try {Check.Require(f.Volume.Write(h.Node,h.Descriptor,pinned.AddrOfPinnedObject(),offset,(uint)bytes.Length,false,false,out var n,out _)==0 && n==bytes.Length,"Write failed");}
        finally{pinned.Free();}
    }
    private static byte[] Read(DriveFixture f,(object Node,object Descriptor) h,ulong offset,int length) {
        byte[] bytes=new byte[length];
        var pinned=GCHandle.Alloc(bytes,GCHandleType.Pinned);
        try {
            Check.Require(f.Volume.Read(h.Node,h.Descriptor,pinned.AddrOfPinnedObject(),offset,(uint)length,out var n)==0,"Read failed");
            return bytes[..(int)n];
        }
        finally{pinned.Free();}
    }
}
