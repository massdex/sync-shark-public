# Windows; shell/interpreter: PowerShell 7+ (pwsh). Live tools: adb, authorized Android device, Dropbox desktop client.
function Assert-LocalChain($path) {
    for ($p=[IO.DirectoryInfo]::new($path); $p; $p=$p.Parent) {
        if ([IO.Path]::Exists($p.FullName) -and ([IO.File]::GetAttributes($p.FullName) -band [IO.FileAttributes]::ReparsePoint)) { throw 'linked path refused' }
    }
}
function Assert-PhoneChain($path) {
    $path=$path.TrimEnd('/'); $part=''; $paths=foreach ($s in $path.Trim('/').Split('/')) { $part+="/$s"; $part }
    Assert-PhoneNotLinked $paths
}
function Initialize-Roots {
    if ($DropboxRoot.IndexOfAny([char[]]'*?[]') -ge 0 -or ($DropboxRoot.Replace([char]92,[char]47).Split('/') | Where-Object { $_ -in '.','..' }) -or $PhoneRoot -cnotmatch '^/storage/emulated/0/(?:[A-Za-z0-9_-]+/)*sync-shark-live\z' -or ![IO.Path]::IsPathFullyQualified($DropboxRoot) -or [IO.Path]::GetFileName($DropboxRoot) -cne 'sync-shark-live') { throw 'invalid dedicated roots' }
    Assert-LocalChain $DropboxRoot; Assert-PhoneChain $PhoneRoot
    $marker='sync-shark-live.marker'; $local=Join-Path $DropboxRoot $marker; $phone="$PhoneRoot/$marker"
    if ($Setup) {
        # New directories only; never adopt a pre-existing folder. Start with the app idle and this pair not configured.
        if ([IO.Path]::Exists($DropboxRoot) -or (Test-PhonePathExists $PhoneRoot)) { throw 'setup requires both roots absent' }
        New-PhoneDirectory $PhoneRoot; New-Item -ItemType Directory -Path $DropboxRoot -ErrorAction Stop | Out-Null
        $token='sync-shark-live-v1 '+[guid]::NewGuid().ToString('N'); [IO.File]::WriteAllText($local,$token)
        Write-PhoneMarker $phone $token
    }
    Assert-LocalChain $local; Assert-PhoneChain $phone; $token=[IO.File]::ReadAllText($local)
    if ($token -cnotmatch '^sync-shark-live-v1 [0-9a-f]{32}$' -or (Read-PhoneFile $phone) -cne $token) {throw 'missing or mismatched markers'}
}
function Get-Snapshot($side) {
    $tree=[hashtable]::new([StringComparer]::Ordinal)
    if ($side -eq 'Phone') {
        Assert-PhoneChain $pr
        foreach ($line in (Get-PhoneEntries $pr)) { if ($line -cnotmatch '^\./(?:[a-z0-9-]+/)*[a-z0-9.-]+$' -or $line.EndsWith('/..')) {throw 'unexpected phone name'}
            $key=$line.Substring(2); $path="$pr/$key"; Assert-PhoneChain $path
            $entry=Get-PhoneEntry $path
            if ($entry.Kind -eq 'dir') { $tree.Add($key,'dir') } else { $tree.Add($key,$entry.Hash) }
        }
    } else {
        Assert-LocalChain $dr
        $stack=[Collections.Generic.Stack[string]]::new(); $stack.Push($dr)
        while ($stack.Count) { foreach ($item in Get-ChildItem -LiteralPath $stack.Pop() -Force) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'linked fixture entry refused' }
            $key=[IO.Path]::GetRelativePath($dr,$item.FullName).Replace('\','/')
            if ($item.PSIsContainer) { $tree.Add($key,'dir'); $stack.Push($item.FullName) }
            else { $tree.Add($key,(Get-FileHash -LiteralPath $item.FullName).Hash.ToLowerInvariant()) }
        } }
    }; $tree
}
function Invoke-Step($side,$step,$payload) {
    if ($side -eq 'Phone') {
        $p="$pr/$($step.Path)"; $q="$pr/$($step.To)"; Assert-PhoneChain $p; Assert-PhoneChain $q
        switch ($step.Op) {
            mkdir { New-PhoneDirectory $p }; {$_ -in 'add','edit'} { Push-PhoneFile $payload $p }
            {$_ -in 'rename','move'} { Move-PhonePath $p $q }; delete {Remove-PhoneFile $p}; rmdir {Remove-PhoneDirectory $p}
        }
    } else {
        $p=Join-Path $dr $step.Path; Assert-LocalChain $p
        switch ($step.Op) {
            mkdir { $null=[IO.Directory]::CreateDirectory($p) }; {$_ -in 'add','edit'} {[IO.File]::Copy($payload,$p,($_ -eq 'edit'))}
            {$_ -in 'rename','move'} { $q=Join-Path $dr $step.To; Assert-LocalChain $q; if ([IO.Directory]::Exists($p)) {[IO.Directory]::Move($p,$q)} else {[IO.File]::Move($p,$q)} }
            delete {[IO.File]::Delete($p)}; rmdir {[IO.Directory]::Delete($p,$false)}
        }
    }
}
function New-Payload($file,$n,$seed) {
    $stream=[IO.File]::Open($file,'CreateNew'); try {
        # 1 MiB is the fixture format's block at cc597d571 (keeps payload digests identical) and bounds the write buffer.
        $block=[Math]::Min(1MB,$n); $buf=[byte[]]::new($block); [Random]::new($seed).NextBytes($buf)
        for ($left=$n;$left -gt 0;$left-=$buf.Length) { $stream.Write($buf,0,[Math]::Min($buf.Length,$left)) }
    } finally {$stream.Dispose()}; (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant()
}
