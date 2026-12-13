# Windows; shell/interpreter: PowerShell 7+ (pwsh). Offline: no adb or Dropbox client required.
# A label is an existing case family, not certification of all its witnesses.
function Get-Steps {
    foreach ($row in @(
        'A02 mkdir box', 'A02 mkdir target', 'A02 add box/item.bin',
        'A05 edit box/item.bin', 'A18 rename box/item.bin box/name.bin',
        'A18 move box/name.bin target/name.bin', 'A18 rename target renamed',
        'A18 move renamed box/nested', 'A10 delete box/nested/name.bin',
        'A10 rmdir box/nested', 'A10 rmdir box')) {
        $v = $row.Split(' ')
        [pscustomobject]@{Case=$v[0]; Op=$v[1]; Path=$v[2]; To=$v[3]}
    }
}
function Get-Matrix {
    foreach ($s in $State) { foreach ($n in $Size) { foreach ($side in 'Phone','Dropbox') {
        [pscustomobject]@{State=$s; Size=$n; Side=$side}
    } } }
}
function Get-NextTree($old,$step,$hash) {
    $new = $old.Clone(); $key = $step.Path
    switch ($step.Op) {
        mkdir { $new.Add($key,'dir') }
        add { $new.Add($key,$hash) }
        edit { $new[$key]=$hash }
        { $_ -in 'rename','move' } {
            foreach ($k in $old.Keys) { if ($k -ceq $key -or $k.StartsWith("$key/",'Ordinal')) {
                $new.Remove($k); $new.Add($step.To+$k.Substring($key.Length),$old[$k])
            } }
        }
        { $_ -in 'delete','rmdir' } { $new.Remove($key) }
    }
    $new
}
function Test-SameTree($a,$b) {
    if ($a.Count -ne $b.Count) { return $false }
    foreach ($k in $a.Keys) { if (!$b.ContainsKey($k) -or $a[$k] -cne $b[$k]) { return $false } }; $true
}
