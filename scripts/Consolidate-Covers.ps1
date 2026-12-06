[CmdletBinding()]
param([switch]$Apply)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$source = Join-Path $repo 'wwwroot\images\media\covers'
$target = Join-Path $repo 'wwwroot\media\covers'

if (-not (Test-Path -LiteralPath $source -PathType Container)) {
    Write-Host "No legacy artwork directory: $source"
    return
}
if ((Get-Item -LiteralPath $source).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Legacy directory is a link; inspect it manually.'
}
if ((Test-Path -LiteralPath $target) -and
    ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Canonical directory is a link; inspect it manually.'
}

# Covers are flat files. Do not traverse links or guess how to flatten nested folders.
$children = @(Get-ChildItem -LiteralPath $source -Force)
$unsupported = @($children | Where-Object {
    $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    $_.Extension.ToLowerInvariant() -notin @('.jpg','.jpeg','.png','.gif','.webp')
})
if ($unsupported.Count) {
    $unsupported | Select-Object Name, Attributes | Format-Table -AutoSize
    throw 'Unexpected folders, links or non-cover files. Inspect them manually; no changes made.'
}
$plan = foreach ($file in $children) {
    $destination = Join-Path $target $file.Name
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $action = 'Copy'
    if (Test-Path -LiteralPath $destination) {
        $existing = Get-Item -LiteralPath $destination -Force
        if ($existing.PSIsContainer -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            $action = 'Conflict'
        } elseif ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -eq $hash) {
            $action = 'Duplicate'
        } else {
            $action = 'Conflict'
        }
    }
    [pscustomobject]@{ Name=$file.Name; Source=$file.FullName; Destination=$destination; Hash=$hash; Action=$action }
}
$plan | Group-Object Action | Select-Object Name, Count | Format-Table -AutoSize
$conflicts = @($plan | Where-Object Action -eq 'Conflict')
if ($conflicts.Count) {
    $conflicts | Select-Object Name, Source, Destination | Format-Table -AutoSize
    throw 'Conflicting artwork found. Resolve manually; no files changed.'
}
if (-not $Apply) {
    Write-Host 'Dry run only. Re-run with -Apply after checking the inventory and making a backup.'
    return
}
New-Item -ItemType Directory -Path $target -Force | Out-Null
foreach ($entry in $plan) {
    if ((Get-FileHash -LiteralPath $entry.Source -Algorithm SHA256).Hash -ne $entry.Hash) {
        throw "Source changed during migration: $($entry.Name)"
    }
    if ($entry.Action -eq 'Copy') {
        # .NET Copy with overwrite=false fails if another process creates the destination.
        [IO.File]::Copy($entry.Source, $entry.Destination, $false)
    }
    if ((Get-FileHash -LiteralPath $entry.Destination -Algorithm SHA256).Hash -ne $entry.Hash) {
        throw "Destination verification failed: $($entry.Name). Source retained."
    }
    if ((Get-FileHash -LiteralPath $entry.Source -Algorithm SHA256).Hash -ne $entry.Hash) {
        throw "Source changed during migration: $($entry.Name)"
    }
    Remove-Item -LiteralPath $entry.Source
}
if (@(Get-ChildItem -LiteralPath $source -Force).Count -eq 0) {
    Remove-Item -LiteralPath $source
}
Write-Host "Artwork consolidation complete: $target"
