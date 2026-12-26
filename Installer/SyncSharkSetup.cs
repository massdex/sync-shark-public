using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Massdex.SyncShark;

// The setup executable: unpacks its embedded setup, runs it with Windows PowerShell and removes it again. Asks for no elevation.
internal static class SyncSharkSetup
{
    private const ushort ImageFileMachineArm64 = 0xaa64;
    private const ushort ImageFileMachineAmd64 = 0x8664;

    private const string X64 = "x64";
    private const string Arm64 = "arm64";
    private const string ExtractionPrefix = "SyncShark-Setup-";
    private const string PayloadPrefix = "payload-";
    private const string ZipExtension = ".zip";
    private const string PayloadFile = "payload.zip";
    private const string SetupScript = "setup.ps1";
    private const string NoProfileSwitch = "-NoProfile";
    private const string ExecutionPolicySwitch = "-ExecutionPolicy";
    private const string NonInteractiveSwitch = "-NonInteractive";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, IntPtr attributes);

    // Native machine, not the architecture of an emulated setup process.
    private static string PayloadName()
    {
        ushort processMachine, nativeMachine;
        if (!IsWow64Process2(new IntPtr(-1), out processMachine, out nativeMachine)) throw new System.ComponentModel.Win32Exception();
        string pc = nativeMachine == ImageFileMachineArm64 ? Arm64 : nativeMachine == ImageFileMachineAmd64 ? X64 : null;
        if (pc == null) throw new PlatformNotSupportedException(SetupMessages.Text("shell.unsupported"));
        foreach (string architecture in new[] { X64, Arm64 })
        {
            string name = PayloadPrefix + architecture + ZipExtension;
            if (Assembly.GetExecutingAssembly().GetManifestResourceInfo(name) == null) continue;
            if (architecture != pc) throw new PlatformNotSupportedException(SetupMessages.Text("shell.architecture", architecture, pc));
            return name;
        }
        throw new InvalidDataException(SetupMessages.Text("shell.payload"));
    }

    private static ProcessStartInfo SetupStartInfo(string root, bool interactive)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe"));
        start.UseShellExecute = false;
        // A PowerShell 7 parent would leak its module path into Windows PowerShell and load the wrong Archive module.
        start.EnvironmentVariables.Remove("PSModulePath");
        start.Arguments = (interactive ? "" : NonInteractiveSwitch + " ") + string.Join(" ", NoProfileSwitch, ExecutionPolicySwitch, "Bypass",
            "-File", "\"" + Path.Combine(root, SetupScript) + "\"", "-Payload", "\"" + Path.Combine(root, PayloadFile) + "\"");
        return start;
    }

    // Everything embedded is part of setup; only the payload gets a name without its architecture.
    // Holds each written file read-only, so nobody can change it before Windows PowerShell has read it.
    private static void ExtractResources(string root, string payload, List<SetupFileSystem> files)
    {
        foreach (string name in Assembly.GetExecutingAssembly().GetManifestResourceNames())
        {
            using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                string path = Path.Combine(root, name == payload ? PayloadFile : name);
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) input.CopyTo(output);
                var file = SetupFileSystem.OpenFile(path);
                files.Add(file);
                input.Position = 0;
                if (file.Hash() != SetupFileSystem.Hash(input)) throw new InvalidDataException(SetupMessages.Text("recovery.changed", path));
            }
        }
    }

    // Deletes exactly the files this run wrote and its folder. A folder with anything else in it stays and is named.
    private static void RemoveResources(string root, List<SetupFileSystem> files, bool interactive)
    {
        try
        {
            foreach (var file in files)
            {
                file.Dispose();
                using (var own = SetupFileSystem.OpenMutableFile(file.Path))
                    if (own.Identity == file.Identity) own.Delete();
            }
            using (var folder = SetupFileSystem.OpenMutableDirectory(root)) folder.Delete();
        }
        catch (Exception error)
        {
            Report(error.Message + Environment.NewLine + SetupMessages.Text("preparation.retained", root), interactive, MessageBoxIcon.Warning);
        }
    }

    // The console closes with this process, so an interactive user could not read the text there.
    private static void Report(string text, bool interactive, MessageBoxIcon icon)
    {
        Console.Error.WriteLine(text);
        if (interactive) MessageBox.Show(text, AppDomain.CurrentDomain.FriendlyName, MessageBoxButtons.OK, icon);
    }

    // Extracts the embedded setup into a fresh temporary folder and returns the Windows PowerShell setup's exit code.
    // The wait is synchronous: this console shell has no work of its own and no cancellation source besides process exit.
    private static int Main(string[] args)
    {
        bool interactive = Environment.UserInteractive && !Console.IsInputRedirected && !Console.IsOutputRedirected && !Console.IsErrorRedirected;
        try
        {
            if (args.Length != 0) throw new ArgumentException(SetupMessages.Text("shell.arguments"));
            return RunSetup(PayloadName(), interactive);
        }
        catch (Exception error)
        {
            Report(error.Message, interactive, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static int RunSetup(string payload, bool interactive)
    {
        string root = Path.Combine(Path.GetTempPath(), ExtractionPrefix + Guid.NewGuid().ToString("N"));
        var folders = SetupFileSystem.OpenAncestry(Path.GetDirectoryName(root), false);
        var files = new List<SetupFileSystem>();
        try
        {
            if (!CreateDirectory(root, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
            try
            {
                using (SetupFileSystem.OpenDirectory(root))
                {
                    ExtractResources(root, payload, files);
                    using (var process = Process.Start(SetupStartInfo(root, interactive)))
                    {
                        process.WaitForExit();
                        return process.ExitCode;
                    }
                }
            }
            finally { RemoveResources(root, files, interactive); }
        }
        finally { foreach (var folder in folders) folder.Dispose(); }
    }
}
