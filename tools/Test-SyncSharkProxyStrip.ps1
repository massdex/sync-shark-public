$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# B-16: on PowerShell 7.6 [Environment]::SetEnvironmentVariable($name, $null, 'Process') stores ''
# instead of deleting the variable. Proxy stripping must use Remove-Item Env:<name>.
$scripts = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1' -File -Recurse |
    Where-Object { $_.FullName -ne $PSCommandPath })
$bad = @($scripts | Where-Object {
    (Get-Content -LiteralPath $_.FullName -Raw) -match '\[Environment\]::SetEnvironmentVariable\([^,]+,\s*\$null\s*,'
})
if ($bad.Count) {
    throw ('B-16: use Remove-Item Env:<name>; null SetEnvironmentVariable in: ' + (($bad | ForEach-Object FullName) -join ', '))
}
# The replacement must delete the variable on this host: an empty value still counts as present (B-16).
# Save the caller's values so the probe leaves the process as it found it.
$names = @('HTTPS_PROXY', 'HTTP_PROXY', 'ALL_PROXY')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, 'b16-probe', 'Process') }
    foreach ($name in $names) { Remove-Item "env:$name" -ErrorAction SilentlyContinue }
    foreach ($name in $names) {
        if ($null -ne [Environment]::GetEnvironmentVariable($name, 'Process')) {
            throw "B-16: proxy variable survived the strip: $name"
        }
    }
} finally {
    foreach ($name in $names) {
        if ($null -eq $saved[$name]) { Remove-Item "env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    }
}
[pscustomobject]@{ ok = $true; scanned = $scripts.Count; stripped = $names } | ConvertTo-Json -Compress
