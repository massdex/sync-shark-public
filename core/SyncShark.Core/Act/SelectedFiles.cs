#if WINDOWS
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Act;

/// <summary>Windows file-picker targets: pin each physical directory through the operation, never follow a reparse-point substitution.</summary>
public static partial class SelectedFiles
{
    // Picker targets may include resident cloud directories; private mount paths must be ordinary directories.
    internal static void CheckPickerDirectory(SafeFileHandle h,string path) {
        if (LocalNative.Facts(h) is not {IsFolder:true,Size:>=0}) throw new ChangedUnderneathException(path);
    }

    /// <summary>Create one non-replacing child and retain its identity for inline rename.</summary>
    public static LocalFacts CreateChild(string directory,string name) {
        if(!WindowsNames.IsWindowsName(name)) throw new ArgumentException(nameof(name));
        using var parent=new DirectoryChain(directory,CheckPickerDirectory);
        var path=Path.Combine(directory,name);
        LocalWrites.CreateDirectory(path);
        return LocalStat.Read(path) is {IsFolder:true,Size:>=0} facts ? facts : throw new ChangedUnderneathException(path);
    }

    /// <summary>Rename only the just-created directory without replacing an occupied sibling.</summary>
    public static void RenameChild(string directory,string oldName,string name,LocalFacts expected) {
        if(!WindowsNames.IsWindowsName(oldName) || !WindowsNames.IsWindowsName(name)) throw new ArgumentException(nameof(name));
        using var parent=new DirectoryChain(directory,CheckPickerDirectory);
        using var child=LocalWrites.Hold(Path.Combine(directory,oldName),LocalNative.ReadAttributes|LocalNative.DeleteAccess,expected);
        NativeWrites.Rename(child,parent.Last,name);
    }

    /// <summary>Publish only a completed fill, beside rather than over any existing file. With a folder for <paramref name="notes"/> the next start deletes what a stop leaves.</summary>
    public static async Task<string> Export(string directory,string name,Func<FileStream,Task> fill,CancellationToken ct,string? notes=null,ILog? log=null)
    {
        if(!WindowsNames.IsWindowsName(name) || StageNames.IsStage(name)) throw new ArgumentException(Text.Get(TextKey.RequestFailed));
        using var parent=new DirectoryChain(directory,CheckPickerDirectory);
        var piece=StageNames.ForExport(directory);
        using var note=DownloadNote.Write(notes,piece,log);
        using var stage=new DownloadStage(piece,FileAccess.Write);
        await fill(stage.File);
        return Path.Combine(directory,StageNames.PublishFree(name,leaf=>{
            try
            {
                stage.Publish(parent.Last,leaf);
                return true;
            }
            catch(IOException e) when((e.HResult & ushort.MaxValue) is LocalErrors.ErrorFileExists or LocalErrors.ErrorAlreadyExists) { return false; }
        },ct));
    }

    /// <summary>The item with its facts now; the file is opened, and checked against them, only when it is read.</summary>
    internal static (LocalFacts Facts,LocalReadStream? Body)? Read(string path)
    {
        if(LocalStat.Read(path) is not {} facts) return null;
        return (facts,facts is {IsFolder:false,Size:>=0} ? new LocalReadStream(()=>LocalWrites.SourceFile(path,facts),facts.Size) : null);
    }

    /// <summary>Holds the directory with its parents, or the one folder with these facts.</summary>
    internal static IDisposable Hold(string folder,LocalFacts? expected) => expected==null
        ? new DirectoryChain(folder,CheckPickerDirectory)
        : LocalWrites.Hold(folder,LocalNative.ReadAttributes|LocalNative.Traverse,expected,FileShare.ReadWrite);

    internal static LocalReadStream Source(string path, out long size)
    {
        if (LocalStat.Read(path) is not { IsFolder:false, Size:>=0 } facts)
            throw new InvalidDataException();
        size = facts.Size;
        return LocalWrites.SourceFile(path,facts);
    }
}
#endif
