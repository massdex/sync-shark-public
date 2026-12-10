using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;

// Small build-only adapter over the Windows packaging API. It does not register a
// package, install trust, select a certificate, or execute an external build tool.
public static class SyncSharkIdentityPackage
{
    /// <summary>File name of the packaged activation target the Explorer command starts.</summary>
    public const string LauncherName = "ExplorerTarget.exe";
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
    public static void Create(string output, string logo, string explorer, string version, string ownerAllocation, string packageSubject, string appName, string contract, Func<string, object[], string> text, string architecture)
    {
        var facts = Read(contract);
        string commandDll = facts["CommandDll"];
        Version parsed;
        if (!Version.TryParse(version, out parsed) || parsed.Build < 0 || parsed.Revision < 0 ||
            parsed.Major > 65535 || parsed.Minor > 65535 || parsed.Build > 65535 || parsed.Revision > 65535)
            throw new ArgumentException("explorer.package.version");
        output = Path.GetFullPath(output); logo = Path.GetFullPath(logo); explorer = Path.GetFullPath(explorer);
        FileInfo launcher = Inputs(output, logo, explorer, ownerAllocation, commandDll);
        Write(output, logo, explorer, launcher, commandDll, Manifest(parsed.ToString(), packageSubject, appName, facts, text, architecture), text);
    }
    // Refuses an existing output and any input outside the owner build allocation or behind a reparse point; returns the launcher.
    private static FileInfo Inputs(string output, string logo, string explorer, string ownerAllocation, string commandDll)
    {
        string allocation = Path.GetFullPath(ownerAllocation).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!output.StartsWith(allocation, StringComparison.OrdinalIgnoreCase) || Path.GetExtension(output) != ".msix")
            throw new InvalidOperationException("explorer.package.allocation");
        if (File.Exists(output)) throw new IOException("explorer.package.fresh");
        if (!File.Exists(logo)) throw new InvalidDataException("explorer.package.logo");
        if (!explorer.StartsWith(allocation, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(explorer) != commandDll ||
            !File.Exists(explorer) || new FileInfo(explorer).Length < 1)
            throw new InvalidDataException("explorer.package.payload");
        for (var entry = new FileInfo(explorer) as FileSystemInfo; entry != null; entry = entry is FileInfo ? ((FileInfo)entry).Directory : ((DirectoryInfo)entry).Parent)
            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) throw new IOException("explorer.package.offline");
        for (var parent = new DirectoryInfo(Path.GetDirectoryName(output)); parent != null; parent = parent.Parent)
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("explorer.package.reparse");
        var launcher = new FileInfo(Path.Combine(Path.GetDirectoryName(explorer), LauncherName));
        if (!launcher.Exists || (launcher.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
            throw new InvalidDataException("explorer.package.launcher");
        return launcher;
    }
    // Writes the package through the Windows packaging API and reads it back; a failure names the phase it stopped in.
    private static void Write(string output, string logo, string explorer, FileInfo launcher, string commandDll, string xml, Func<string, object[], string> text)
    {
        Factory factory = null; Writer writer = null; IStream target = null, picture = null, command = null, activation = null, manifest = null, readback = null; object reader = null;
        IntPtr hash = IntPtr.Zero; string phase = "explorer.package.factory";
        try
        {
            factory = (Factory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("5842a140-ff9f-4166-8f5c-62f5b7b0c781"), true));
            SHCreateStreamOnFileEx(output, 0x00001012, 0x80, true, IntPtr.Zero, out target);
            phase = "explorer.package.hash";
            CreateUri("http://www.w3.org/2001/04/xmlenc#sha256", 0x100, UIntPtr.Zero, out hash);
            var settings = new Settings { ForceZip32 = 1, HashMethod = hash };
            phase = "explorer.package.writer";
            factory.CreatePackageWriter(target, ref settings, out writer);
            phase = "explorer.package.picture";
            SHCreateStreamOnFileEx(logo, 0x20, 0x80, false, IntPtr.Zero, out picture);
            writer.AddPayloadFile("Assets\\SyncShark-64.png", "image/png", 1, picture);
            phase = "explorer.package.command";
            SHCreateStreamOnFileEx(explorer, 0x20, 0x80, false, IntPtr.Zero, out command);
            writer.AddPayloadFile(commandDll, "application/octet-stream", 1, command);
            phase = "explorer.package.activation";
            SHCreateStreamOnFileEx(launcher.FullName, 0x20, 0x80, false, IntPtr.Zero, out activation);
            writer.AddPayloadFile(launcher.Name, "application/octet-stream", 1, activation);
            CreateStreamOnHGlobal(IntPtr.Zero, true, out manifest);
            var bytes = new UTF8Encoding(false).GetBytes(xml); manifest.Write(bytes, bytes.Length, IntPtr.Zero); manifest.Seek(0, 0, IntPtr.Zero);
            phase = "explorer.package.finalize";
            writer.Close(manifest); target.Commit(0);
            Marshal.FinalReleaseComObject(writer); writer = null; Marshal.FinalReleaseComObject(target); target = null;
            SHCreateStreamOnFileEx(output, 0x20, 0x80, false, IntPtr.Zero, out readback);
            phase = "explorer.package.read"; factory.CreatePackageReader(readback, out reader);
        }
        catch (Exception error) { throw new IOException(text("explorer.package.failure", new object[] { text(phase, new object[0]), error.HResult.ToString("X8"), error.Message }), error); }
        finally
        {
            foreach (object item in new object[] { reader, readback, manifest, activation, picture, command, writer, target, factory })
                if (item != null && Marshal.IsComObject(item)) Marshal.FinalReleaseComObject(item);
            if (hash != IntPtr.Zero) Marshal.Release(hash);
        }
    }
    // The Explorer identity facts (package, app, COM class and DLL names) are owned by ExplorerMenu/contract.json.
    // C# 5 and .NET Framework only: Windows PowerShell 5.1 compiles this file too. The contract is one flat object of strings.
    // Refusals throw an Installer/setup-strings.xml key (explorer.*) as their message; the PowerShell caller shows its wording.
    private static Dictionary<string, string> Read(string contract)
    {
        string text = File.ReadAllText(contract).Trim();
        var pair = new Regex(@"\G\s*[{,]\s*""([A-Za-z]+)""\s*:\s*""((?:[^""\\]|\\.)*)""");
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        int at = 0;
        for (Match match = pair.Match(text); match.Success; match = pair.Match(text, at))
        {
            facts.Add(match.Groups[1].Value, Regex.Unescape(match.Groups[2].Value));
            at = match.Index + match.Length;
        }
        if (!Regex.IsMatch(text.Substring(at), @"^\s*}$")) throw new InvalidDataException("explorer.contract.flat");
        return facts;
    }
    /// <summary>The exact AppxManifest.xml text for this version, signer subject and display name; writes nothing.</summary>
    public static string Manifest(string version, string packageSubject, string appName, string contract, Func<string, object[], string> text, string architecture)
    {
        return Manifest(version, packageSubject, appName, Read(contract), text, architecture);
    }
    private static string Manifest(string version, string packageSubject, string appName, Dictionary<string, string> facts, Func<string, object[], string> text, string architecture)
    {
        if (architecture != "x64" && architecture != "arm64") throw new ArgumentOutOfRangeException("architecture");
        string title = System.Security.SecurityElement.Escape(appName);
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\" " +
            "xmlns:uap=\"http://schemas.microsoft.com/appx/manifest/uap/windows10\" xmlns:uap10=\"http://schemas.microsoft.com/appx/manifest/uap/windows10/10\" " +
            "xmlns:desktop4=\"http://schemas.microsoft.com/appx/manifest/desktop/windows10/4\" xmlns:desktop5=\"http://schemas.microsoft.com/appx/manifest/desktop/windows10/5\" " +
            "xmlns:com=\"http://schemas.microsoft.com/appx/manifest/com/windows10\" xmlns:rescap=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities\" IgnorableNamespaces=\"uap uap10 desktop4 desktop5 com rescap\">" +
            "<Identity Name=\"" + facts["PackageName"] + "\" Publisher=\"" + System.Security.SecurityElement.Escape(packageSubject) + "\" Version=\"" + version + "\" ProcessorArchitecture=\"" + architecture + "\"/>" +
            "<Properties><DisplayName>" + title + "</DisplayName><PublisherDisplayName>Massdex</PublisherDisplayName><Logo>Assets\\SyncShark-64.png</Logo></Properties>" +
            "<Resources><Resource Language=\"en-us\"/></Resources><Dependencies><TargetDeviceFamily Name=\"Windows.Desktop\" MinVersion=\"10.0.19041.0\" MaxVersionTested=\"10.0.26100.0\"/></Dependencies>" +
            "<Applications><Application Id=\"" + facts["AppId"] + "\" Executable=\"" + LauncherName + "\" uap10:TrustLevel=\"mediumIL\" uap10:RuntimeBehavior=\"packagedClassicApp\">" +
            "<uap:VisualElements AppListEntry=\"none\" DisplayName=\"" + title + "\" Description=\"" + System.Security.SecurityElement.Escape(text("explorer.package.description", new object[] { appName })) + "\" BackgroundColor=\"transparent\" Square150x150Logo=\"Assets\\SyncShark-64.png\" Square44x44Logo=\"Assets\\SyncShark-64.png\"/>" +
            "<Extensions><com:Extension Category=\"windows.comServer\" uap10:RuntimeBehavior=\"packagedClassicApp\" uap10:TrustLevel=\"mediumIL\"><com:ComServer><com:SurrogateServer DisplayName=\"" + title + "\"><com:Class Id=\"" + facts["ClassId"] + "\" Path=\"" + facts["CommandDll"] + "\" ThreadingModel=\"STA\"/></com:SurrogateServer></com:ComServer></com:Extension>" +
            "<desktop4:Extension Category=\"windows.fileExplorerContextMenus\"><desktop4:FileExplorerContextMenus>" +
            "<desktop5:ItemType Type=\"*\"><desktop5:Verb Id=\"SyncShark\" Clsid=\"" + facts["ClassId"] + "\"/></desktop5:ItemType>" +
            "<desktop5:ItemType Type=\"Directory\"><desktop5:Verb Id=\"SyncShark\" Clsid=\"" + facts["ClassId"] + "\"/></desktop5:ItemType>" +
            "</desktop4:FileExplorerContextMenus></desktop4:Extension></Extensions></Application></Applications>" +
            "<Capabilities><rescap:Capability Name=\"runFullTrust\"/><rescap:Capability Name=\"unvirtualizedResources\"/></Capabilities></Package>";
    }
}
