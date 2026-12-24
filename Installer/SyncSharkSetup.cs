using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Massdex.SyncShark;

// Embedded-resource setup shell adapted from LiminalInstaller; no UI or elevation.
internal static class SyncSharkSetup
{
    private const ushort ImageFileMachineArm64 = 0xaa64;
    private const ushort ImageFileMachineAmd64 = 0x8664;

    private const string X64 = "x64";
    private const string Arm64 = "arm64";
    private const string ExtractionPrefix = "SyncShark-Setup-";
    private const string PayloadPrefix = "payload-";
    private const string ZipExtension = ".zip";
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
            "-File", "\"" + Path.Combine(root, "setup.ps1") + "\"", "-Payload", "\"" + Path.Combine(root, "payload.zip") + "\"");
        return start;
    }

    private static void ExtractVerifiedResources(string root, string payload, List<SetupFileSystem> held, Dictionary<SetupFileSystem, string> resources)
    {
        foreach (string name in new[] { "payload.zip", "setup.ps1", "HostPipeAdmission.cs", "SetupFileSystem.cs", "SetupMessages.cs", "setup-strings.xml" })
        {
            using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name == "payload.zip" ? payload : name))
            {
                if (input == null) throw new InvalidDataException(SetupMessages.Text("shell.payload"));
                string path = Path.Combine(root, name);
                SetupFileSystem member;
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    input.CopyTo(output);
                    member = SetupFileSystem.HoldResource(output);
                    held.Add(member);
                }
                var guard = SetupFileSystem.OpenFile(path);
                held.Add(guard);
                input.Position = 0;
                using (var sha = SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
                    if (guard.Identity != member.Identity || guard.Hash() != hash) throw new InvalidDataException(SetupMessages.Text("recovery.changed", path));
                    resources.Add(member, hash);
                }
            }
        }
    }

    // Whole-object deletion would erase foreign NTFS streams, even on the original file or empty directory.
    private static void ReleaseResourceBytes(List<SetupFileSystem> held, Dictionary<SetupFileSystem, string> resources)
    {
        foreach (var item in held)
            if (!resources.ContainsKey(item)) item.Dispose();
        foreach (var entry in resources)
        {
            try
            {
                using (var writer = entry.Key.OpenResourceWriter())
                    if (entry.Key.Hash() == entry.Value) writer.SetLength(0);
            }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
        }
    }

    // Extracts the embedded setup into a fresh temporary folder and returns the Windows PowerShell setup's exit code.
    // The wait is synchronous: this console shell has no work of its own and no cancellation source besides process exit.
    private static int Main(string[] args)
    {
        var held = new List<SetupFileSystem>();
        var resources = new Dictionary<SetupFileSystem, string>();
        try
        {
            if (args.Length != 0) throw new ArgumentException(SetupMessages.Text("shell.arguments"));
            string payload = PayloadName();
            string root = Path.Combine(Path.GetTempPath(), ExtractionPrefix + Guid.NewGuid().ToString("N"));
            held.AddRange(SetupFileSystem.OpenAncestry(Path.GetDirectoryName(root), false));
            if (!CreateDirectory(root, IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
            Console.Error.WriteLine(SetupMessages.Text("preparation.retained", root));
            held.Add(SetupFileSystem.OpenDirectory(root));
            ExtractVerifiedResources(root, payload, held, resources);
            bool interactive = Environment.UserInteractive && !Console.IsInputRedirected && !Console.IsOutputRedirected && !Console.IsErrorRedirected;
            var start = SetupStartInfo(root, interactive);
            // Only a refused native launch or a completed wait rules out a live reader.
            var pending = resources;
            resources = null;
            Process process;
            try { process = Process.Start(start); }
            catch (System.ComponentModel.Win32Exception) { resources = pending; throw; }
            using (process)
            {
                process.WaitForExit();
                resources = pending;
                return process.ExitCode;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            try { if (resources != null) ReleaseResourceBytes(held, resources); }
            finally { foreach (var item in held) item.Dispose(); }
        }
    }
}
