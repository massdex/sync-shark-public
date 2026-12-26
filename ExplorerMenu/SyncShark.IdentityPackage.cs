using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

/// <summary>Build-only adapter over the Windows packaging API: writes the unsigned Explorer package. It registers no package and installs no trust.</summary>
public static class SyncSharkIdentityPackage
{
    /// <summary>File name of the packaged activation target the Explorer command starts.</summary>
    public const string LauncherName = "ExplorerTarget.exe";
    /// <summary>File name of the manifest template beside this source.</summary>
    public const string ManifestTemplateName = "AppxManifest.template.xml";
    private static readonly object[] NoValues = new object[0];
    private const uint WriteNewFile = 0x00001012; // STGM_READWRITE | STGM_SHARE_EXCLUSIVE | STGM_CREATE, coml2api.h
    private const uint ReadFile = 0x00000020; // STGM_READ | STGM_SHARE_DENY_WRITE, coml2api.h
    private const uint OrdinaryFile = 0x80; // FILE_ATTRIBUTE_NORMAL, winnt.h
    private const uint CanonicalizeUri = 0x100; // Uri_CREATE_CANONICALIZE, urlmon.h
    private const int NormalCompression = 1; // APPX_COMPRESSION_OPTION_NORMAL, AppxPackaging.h
    private const string Sha256Method = "http://www.w3.org/2001/04/xmlenc#sha256";
    private static readonly Guid AppxFactory = new Guid("5842a140-ff9f-4166-8f5c-62f5b7b0c781"); // CLSID_AppxFactory, AppxPackaging.h
    [StructLayout(LayoutKind.Sequential)] private struct Settings { public int ForceZip32; public IntPtr HashMethod; }
    [ComImport, Guid("beb94909-e451-438b-b5a7-d79e767b75d8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Factory
    {
        void CreatePackageWriter(IStream output, ref Settings settings, out Writer writer);
        void CreatePackageReader(IStream input, [MarshalAs(UnmanagedType.Interface)] out object reader);
    }
    [ComImport, Guid("9099e33b-246f-41e4-881a-008eb613f858"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Writer
    {
        void AddPayloadFile([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string contentType, int compression, IStream input);
        void Close(IStream manifest);
    }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateStreamOnFileEx(string path, uint mode, uint attributes, [MarshalAs(UnmanagedType.Bool)] bool create, IntPtr template, out IStream stream);
    [DllImport("ole32.dll", PreserveSig = false)]
    private static extern void CreateStreamOnHGlobal(IntPtr memory, [MarshalAs(UnmanagedType.Bool)] bool deleteOnRelease, out IStream stream);
    [DllImport("urlmon.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void CreateUri(string value, uint flags, UIntPtr reserved, out IntPtr uri);
    /// <summary>
    /// Writes a new unsigned MSIX at output from the logo, the Explorer DLL and its launcher, then reopens it with the
    /// packaging reader to prove it is well formed. Synchronous: the Windows packaging API (IAppxFactory) has no
    /// asynchronous or cancellable form. Refuses an existing output or any input outside the owner build allocation.
    /// </summary>
    public static void Create(string output, string logo, string explorer, string version, string ownerAllocation, string packageSubject, string appName, string template, Dictionary<string, string> facts, Func<string, object[], string> text, string architecture)
    {
        string commandDll = facts["CommandDll"];
        Version parsed;
        if (!Version.TryParse(version, out parsed) || parsed.Build < 0 || parsed.Revision < 0 ||
            parsed.Major > ushort.MaxValue || parsed.Minor > ushort.MaxValue || parsed.Build > ushort.MaxValue || parsed.Revision > ushort.MaxValue)
            throw new ArgumentException(text("explorer.package.version", NoValues));
        output = Path.GetFullPath(output); logo = Path.GetFullPath(logo); explorer = Path.GetFullPath(explorer);
        FileInfo launcher = Inputs(output, logo, explorer, ownerAllocation, commandDll, text);
        Write(output, logo, explorer, launcher, commandDll, Manifest(parsed.ToString(), packageSubject, appName, template, facts, text, architecture), text);
    }
    // Refuses an existing output and any input outside the owner build allocation or behind a reparse point; returns the launcher.
    private static FileInfo Inputs(string output, string logo, string explorer, string ownerAllocation, string commandDll, Func<string, object[], string> text)
    {
        string allocation = Path.GetFullPath(ownerAllocation).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!output.StartsWith(allocation, StringComparison.OrdinalIgnoreCase) || Path.GetExtension(output) != ".msix")
            throw new InvalidOperationException(text("explorer.package.allocation", NoValues));
        if (File.Exists(output)) throw new IOException(text("explorer.package.fresh", NoValues));
        if (!File.Exists(logo)) throw new InvalidDataException(text("explorer.package.logo", NoValues));
        if (!explorer.StartsWith(allocation, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(explorer) != commandDll ||
            !File.Exists(explorer) || new FileInfo(explorer).Length < 1)
            throw new InvalidDataException(text("explorer.package.payload", NoValues));
        for (var entry = new FileInfo(explorer) as FileSystemInfo; entry != null; entry = entry is FileInfo ? ((FileInfo)entry).Directory : ((DirectoryInfo)entry).Parent)
            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) throw new IOException(text("explorer.package.offline", NoValues));
        for (var parent = new DirectoryInfo(Path.GetDirectoryName(output)); parent != null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(text("explorer.package.reparse", NoValues));
        var launcher = new FileInfo(Path.Combine(Path.GetDirectoryName(explorer), LauncherName));
        if (!launcher.Exists || (launcher.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
            throw new InvalidDataException(text("explorer.package.launcher", NoValues));
        return launcher;
    }
    // Writes the package through the Windows packaging API and reads it back; a failure names the phase it stopped in.
    private static void Write(string output, string logo, string explorer, FileInfo launcher, string commandDll, string xml, Func<string, object[], string> text)
    {
        Factory factory = null; Writer writer = null; IStream target = null, picture = null, command = null, activation = null, manifest = null, readback = null; object reader = null;
        IntPtr hash = IntPtr.Zero; string phase = "explorer.package.factory";
        try
        {
            factory = (Factory)Activator.CreateInstance(Type.GetTypeFromCLSID(AppxFactory, true));
            SHCreateStreamOnFileEx(output, WriteNewFile, OrdinaryFile, true, IntPtr.Zero, out target);
            phase = "explorer.package.hash";
            CreateUri(Sha256Method, CanonicalizeUri, UIntPtr.Zero, out hash);
            var settings = new Settings { ForceZip32 = 1, HashMethod = hash };
            phase = "explorer.package.writer";
            factory.CreatePackageWriter(target, ref settings, out writer);
            phase = "explorer.package.picture";
            SHCreateStreamOnFileEx(logo, ReadFile, OrdinaryFile, false, IntPtr.Zero, out picture);
            writer.AddPayloadFile("Assets\\SyncShark-64.png", "image/png", NormalCompression, picture);
            phase = "explorer.package.command";
            SHCreateStreamOnFileEx(explorer, ReadFile, OrdinaryFile, false, IntPtr.Zero, out command);
            writer.AddPayloadFile(commandDll, "application/octet-stream", NormalCompression, command);
            phase = "explorer.package.activation";
            SHCreateStreamOnFileEx(launcher.FullName, ReadFile, OrdinaryFile, false, IntPtr.Zero, out activation);
            writer.AddPayloadFile(launcher.Name, "application/octet-stream", NormalCompression, activation);
            CreateStreamOnHGlobal(IntPtr.Zero, true, out manifest);
            var bytes = new UTF8Encoding(false).GetBytes(xml); manifest.Write(bytes, bytes.Length, IntPtr.Zero); manifest.Seek(0, 0, IntPtr.Zero);
            phase = "explorer.package.finalize";
            writer.Close(manifest); target.Commit(0);
            Marshal.FinalReleaseComObject(writer); writer = null; Marshal.FinalReleaseComObject(target); target = null;
            SHCreateStreamOnFileEx(output, ReadFile, OrdinaryFile, false, IntPtr.Zero, out readback);
            phase = "explorer.package.read"; factory.CreatePackageReader(readback, out reader);
        }
        catch (Exception error) { throw new IOException(text("explorer.package.failure", new object[] { text(phase, NoValues), error.HResult.ToString("X8"), error.Message }), error); }
        finally
        {
            foreach (object item in new object[] { reader, readback, manifest, activation, picture, command, writer, target, factory })
                if (item != null && Marshal.IsComObject(item)) Marshal.FinalReleaseComObject(item);
            if (hash != IntPtr.Zero) Marshal.Release(hash);
        }
    }
    /// <summary>The exact AppxManifest.xml text for this version, signer subject and display name; writes nothing.</summary>
    public static string Manifest(string version, string packageSubject, string appName, string template, Dictionary<string, string> facts, Func<string, object[], string> text, string architecture)
    {
        if (architecture != "x64" && architecture != "arm64") throw new ArgumentException(text("explorer.package.architecture", NoValues));
        string title = System.Security.SecurityElement.Escape(appName);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, File.ReadAllText(template),
            facts["PackageName"], System.Security.SecurityElement.Escape(packageSubject), version, architecture, title,
            facts["AppId"], LauncherName, System.Security.SecurityElement.Escape(text("explorer.package.description", new object[] { appName })),
            facts["ClassId"], facts["CommandDll"]);
    }
}
