# Exercise the shipped apphost manifest and Core DLL, without entering the production Host.Main.
param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Checks, [Parameter(Mandatory)][string]$Scratch)
$ErrorActionPreference = 'Stop'
$probe = New-Item -ItemType Directory -Path (Join-Path $Scratch ([guid]::NewGuid()))
Copy-Item -LiteralPath (Join-Path $Package 'Sync Shark.exe') -Destination $probe.FullName
foreach ($suffix in 'dll','runtimeconfig.json','deps.json') {
    Copy-Item -LiteralPath (Join-Path $Checks "SyncShark.Core.Tests.$suffix") -Destination (Join-Path $probe.FullName "Sync Shark.$suffix")
}
foreach ($dll in 'SyncShark.Core.dll','SyncShark.Dropbox.dll') {
    Copy-Item -LiteralPath (Join-Path $Package $dll) -Destination $probe.FullName
}
$p = Start-Process -FilePath (Join-Path $probe.FullName 'Sync Shark.exe') -ArgumentList '--packaged-long-path' -WorkingDirectory $probe.FullName -RedirectStandardOutput (Join-Path $probe.FullName 'stdout.txt') -RedirectStandardError (Join-Path $probe.FullName 'stderr.txt') -PassThru -Wait
Get-Content -LiteralPath (Join-Path $probe.FullName 'stdout.txt'), (Join-Path $probe.FullName 'stderr.txt')
if ($p.ExitCode -ne 0) { throw "Packaged long-path check failed: $($p.ExitCode)" }
