# Update only from a reviewed local commit. Normal builds use the checked-in snapshot.
param([string]$Repository = (Join-Path $PSScriptRoot '..\..\NS2ProCore'),
      [string]$Revision = 'HEAD', [switch]$Check)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot '..\native\NS2ProCore'
$lock = "$root.lock.json"

function Get-CoreInventory {
    if (-not (Test-Path -LiteralPath $root)) { return }
    $prefix = (Resolve-Path -LiteralPath $root).Path + '\'
    Get-ChildItem -LiteralPath $root -Recurse -Force -File | ForEach-Object {
        $relative = $_.FullName.Substring($prefix.Length).Replace('\','/')
        if (-not $relative.StartsWith('target/')) {
            "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)  $relative"
        }
    } | Sort-Object
}

$inventory = @(Get-CoreInventory)
if (Test-Path -LiteralPath $lock) {
    $pinned = Get-Content -LiteralPath $lock -Raw | ConvertFrom-Json
    if (Compare-Object $inventory $pinned.files -CaseSensitive) {
        throw 'Rust snapshot differs from its lock. Keep core edits in NS2ProCore and sync the reviewed commit.'
    }
    if ($Check) { Write-Output "Verified NS2ProCore $($pinned.commit)"; return }
} elseif ($Check -or $inventory.Count) { throw 'Missing Rust snapshot lock' }

$commit = git -C $Repository rev-parse --verify --end-of-options "$Revision^{commit}"
if ($LASTEXITCODE -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Unknown core commit' }
$archive = [IO.Path]::GetTempFileName()
try {
    git -C $Repository archive --format=zip "--output=$archive" $commit -- .gitignore .gitattributes Cargo.toml Cargo.lock LICENSE README.md src tests include
    if ($LASTEXITCODE) { throw 'Cannot export NS2ProCore' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $files = @($zip.Entries | Where-Object { $_.Name })
        if ('Cargo.toml' -notin $files.FullName -or 'src/lib.rs' -notin $files.FullName) { throw 'Unexpected core tree' }
        $dest = [IO.Path]::GetFullPath($root) + '\'
        foreach ($entry in $files) {
            $path = [IO.Path]::GetFullPath((Join-Path $dest $entry.FullName))
            if (-not $path.StartsWith($dest, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid archive path' }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path, $true)
            # Cargo checks timestamps. An intentional rollback can carry an older date.
            [IO.File]::SetLastWriteTimeUtc($path, [DateTime]::UtcNow)
        }
        # Remove only previously pinned, unmodified files absent from the new tree.
        foreach ($line in $inventory) {
            $relative = $line.Substring(66)
            if ($relative -cnotin $files.FullName) { Remove-Item -LiteralPath (Join-Path $dest $relative) }
        }
    } finally { $zip.Dispose() }
    $json = [ordered]@{commit=$commit; files=@(Get-CoreInventory)} | ConvertTo-Json
    [IO.File]::WriteAllText($lock, $json.Replace("`r`n","`n") + [char]10)
    Write-Output "Synced NS2ProCore $commit"
} finally { Remove-Item -LiteralPath $archive }
