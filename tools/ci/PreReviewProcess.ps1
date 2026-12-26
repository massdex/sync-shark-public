# Requires: PowerShell 7 and git; the caller defines $script:Utf8.
# Child processes, git and the changed-file list of the pre-review gate.
function Invoke-Native {
    param(
        [Parameter(Mandatory)][string]$FileName,
        [Parameter(Mandatory)][string]$Arguments,
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [hashtable]$Environment,
        [int]$TimeoutSeconds = 0
    )
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $FileName
    $psi.Arguments = $Arguments
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = $script:Utf8
    $psi.StandardErrorEncoding = $script:Utf8
    if ($Environment) { foreach ($key in $Environment.Keys) { $psi.Environment[$key] = $Environment[$key] } }
    $process = [System.Diagnostics.Process]::Start($psi)
    try { Wait-NativeProcess $process $TimeoutSeconds }
    finally { $process.Dispose() }
}

function Wait-NativeProcess {
    param([System.Diagnostics.Process]$process, [int]$TimeoutSeconds)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $done = [Threading.Tasks.Task]::WhenAll([Threading.Tasks.Task[]]@($process.WaitForExitAsync(), $stdout, $stderr))
    if ($TimeoutSeconds -gt 0 -and -not $done.Wait([TimeSpan]::FromSeconds($TimeoutSeconds))) {
        if (-not $process.HasExited) {
            try { $process.Kill($true) } catch [InvalidOperationException] { if (-not $process.HasExited) { throw } }
        }
        return [pscustomobject]@{ ExitCode = -1; Output = 'Process or redirected output timed out'; TimedOut = $true }
    }
    $done.GetAwaiter().GetResult() | Out-Null
    [pscustomobject]@{ ExitCode = $process.ExitCode; Output = ($stdout.Result + $stderr.Result); TimedOut = $false }
}

function Invoke-Git {
    param([string]$Root, [string[]]$ArgumentList)
    $result = Invoke-Native -FileName 'git' -Arguments (($ArgumentList | ForEach-Object { '"' + $_ + '"' }) -join ' ') -WorkingDirectory $Root
    if ($result.ExitCode -ne 0) { throw "git $($ArgumentList -join ' ') failed: $($result.Output.Trim())" }
    $result.Output
}

function ConvertFrom-NameStatus([string]$Text) {
    foreach ($line in $Text -split "`n") {
        if (-not $line.Trim()) { continue }
        $parts = $line.TrimEnd("`r") -split "`t"
        [pscustomobject]@{ Status = $parts[0]; Path = ($parts[1..($parts.Count - 1)] -join "`t") }
    }
}

function Get-ChangedFiles {
    param([string]$Root, [string]$BaseCommit, [string]$HeadCommit)
    # --no-renames keeps a rename as its delete and add, which is what the
    # consumers below need; it also avoids parsing status scores.
    $text = Invoke-Git -Root $Root -ArgumentList @('diff', '--name-status', '--no-renames', "$BaseCommit..$HeadCommit")
    ConvertFrom-NameStatus -Text $text
}

function Get-HeadFileText {
    param([string]$Root, [string]$Commit, [string]$Path)
    $result = Invoke-Native -FileName 'git' -Arguments ('show "' + $Commit + ':' + $Path + '"') -WorkingDirectory $Root
    if ($result.ExitCode -ne 0) { return $null }
    $result.Output
}
