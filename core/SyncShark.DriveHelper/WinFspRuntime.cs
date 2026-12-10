#if WINDOWS
using Microsoft.Win32;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SyncShark.DriveHelper;

// Do not initialize winfsp-msil before installation: a failed CLR type initializer cannot be retried in this host.
internal static class WinFspRuntime
{
    // Use the strong identity the compiler bound to the pinned winfsp.net reference, without loading it.
    private static readonly AssemblyName ManagedReference = typeof(WinFspRuntime).Assembly.GetReferencedAssemblies().Single(a=>a.Name=="winfsp-msil");
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int GetVersion(out uint version);
    private const int AbiMajor=2,MinimumAbiMinor=2,MinorBits=16; // FspVersion packs two WORDs in a DWORD.
    internal static bool Ready()
    {
        var suffix = RuntimeInformation.ProcessArchitecture switch { Architecture.X64=>"x64",Architecture.Arm64=>"a64",_=>null };
        if(suffix==null) return false;
        using var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry32);
        using var key=hive.OpenSubKey(@"SOFTWARE\WinFsp");
        if(key?.GetValue("InstallDir") is not string root || !Path.IsPathFullyQualified(root) || !NativeLibrary.TryLoad(Path.Combine(root,"bin",$"winfsp-{suffix}.dll"),out var module)) return false;
        try {
            if(!NativeLibrary.TryGetExport(module,"FspVersion",out var entry) || Marshal.GetDelegateForFunctionPointer<GetVersion>(entry)(out uint version)<0 || (version>>MinorBits)!=AbiMajor || (version & ushort.MaxValue)<MinimumAbiMinor) return false;
            var managed=Path.Combine(root,"bin","winfsp-msil.dll");
            // Both official v2.2 reference assets have this strong name; the installed runtime supplies the implementation.
            if(AssemblyName.GetAssemblyName(managed).FullName!=ManagedReference.FullName) return false;
            AssemblyLoadContext.Default.LoadFromAssemblyPath(managed);
            return ManagedVersion()==new Version((int)(version>>MinorBits),(int)(version&ushort.MaxValue));
        } catch(Exception e) when(e is IOException or BadImageFormatException or TypeLoadException or TypeInitializationException or EntryPointNotFoundException or DllNotFoundException) { return false; }
        finally { NativeLibrary.Free(module); }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Version ManagedVersion() => Fsp.FileSystemHost.Version();
}
#endif
