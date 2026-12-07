# Requires Windows PowerShell 5.1. Exercises the actual installer claim against a disposable reader.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot) 'Installer/setup.ps1') -FunctionsOnly
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
public static class OverlappingSetupProbe
{
    public static void Check(string path, Action acquire)
    {
        using (File.Open(path, FileMode.CreateNew)) { }
        using (var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            bool collided = false;
            // Release only after the actual exclusive open collides, independent of scheduling speed.
            EventHandler<FirstChanceExceptionEventArgs> release = delegate(object sender, FirstChanceExceptionEventArgs e) {
                var error = e.Exception as Win32Exception;
                if (error != null && error.NativeErrorCode == 32) { collided = true; probe.Dispose(); }
            };
            AppDomain.CurrentDomain.FirstChanceException += release;
            try { acquire(); }
            finally { AppDomain.CurrentDomain.FirstChanceException -= release; }
            if (!collided) throw new InvalidOperationException("The probe did not overlap the exclusive open.");
        }
    }
}
'@
$path = Join-Path $Root ([guid]::NewGuid().ToString('N'))
[OverlappingSetupProbe]::Check($path, { $claim = [SetupFileSystem]::OpenClaim($path, [int][TimeSpan]::FromSeconds(1).TotalMilliseconds); $claim.Dispose() })
'PASS overlapping probe releases the exclusive claim to setup'
