# Requires PowerShell 7.6 or later. Checks the versions and hashes a release is prepared from; changes nothing.
function New-SyncSharkReleaseMetadata {
    param([string]$Version,[string]$SourceRevision,[string]$PreviousVersion,[string]$PreviousTreeSha256)
    $semver='(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)'
    if($Version -cnotmatch ('^'+$semver+'$') -or $SourceRevision -cnotmatch '^[0-9a-f]{40}$' -or
       $PreviousVersion -cnotmatch ('^'+$semver+'\+[0-9a-f]{40}$') -or $PreviousTreeSha256 -cnotmatch '^[0-9a-f]{64}$') {
        throw 'Release metadata must bind exact canonical versions, source and predecessor tree.'
    }
    $previous=$PreviousVersion.Split('+')[0]
    if(@(([version]$Version).Major,([version]$Version).Minor,([version]$Version).Build,([version]$previous).Major,([version]$previous).Minor,([version]$previous).Build | Where-Object {$_ -gt [uint16]::MaxValue}).Count){throw 'Release version component exceeds the native package bound.'}
    if([version]$Version -le [version]$previous){throw 'The successor must be newer than its exact predecessor.'}
    [pscustomobject]@{Version=$Version;SourceRevision=$SourceRevision;ProductVersion=($Version+'+'+$SourceRevision);
        PreviousVersion=$PreviousVersion;PreviousReleaseVersion=$previous;PreviousTreeSha256=$PreviousTreeSha256}
}
