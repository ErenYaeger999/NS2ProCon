# Shared by the release build, standalone verifier and isolated inventory tests.
function Assert-EmptyReleaseDirectory([string]$Directory) {
    if (-not (Test-Path -LiteralPath $Directory)) { return }
    $item = Get-Item -LiteralPath $Directory -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-ChildItem -LiteralPath $Directory -Force | Select-Object -First 1)) {
        throw "Choose a new or empty release directory. Existing files were left untouched: $Directory"
    }
}

function Assert-OutsideReleaseDirectory([string]$Directory, [string]$Destination) {
    $root = [IO.Path]::GetFullPath($Directory).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $target = [IO.Path]::GetFullPath($Destination).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if ($target.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Reports and packages must be written outside the release directory: $Destination"
    }
}

function New-ReleaseArchive([string]$Directory, [string]$Destination) {
    Assert-OutsideReleaseDirectory $Directory $Destination
    # Keep standard ZIP/Deflate and publish only a complete archive.
    $level = [IO.Compression.CompressionLevel]::Optimal
    if ([Enum]::IsDefined([IO.Compression.CompressionLevel], 'SmallestSize')) {
        $level = [IO.Compression.CompressionLevel]::SmallestSize
    }
    $temp = "$Destination.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        [IO.Compression.ZipFile]::CreateFromDirectory($Directory, $temp, $level, $false)
        [IO.File]::Move($temp, $Destination, $true)
    } finally {
        if (Test-Path -LiteralPath $temp -PathType Leaf) { Remove-Item -LiteralPath $temp }
    }
}

function Get-ReleaseInventory([string]$Directory) {
    $root = (Get-Item -LiteralPath $Directory -Force).FullName
    $forbidden = @('settings.json', 'session.log.previous', '.env', 'Start-PC.cmd', 'backend.key',
                   'driver-restart.json', 'vigem-restart.json', 'bridge-last-session.json', 'release-manifest.json')
    foreach ($item in Get-ChildItem -LiteralPath $root -Recurse -Force) {
        $relative = [IO.Path]::GetRelativePath($root, $item.FullName).Replace('\', '/')
        # Both packages must contain the same payload, without hidden files or links.
        if ($item.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Hidden)) {
            throw "Hidden file or link in release: $relative"
        }
        if ($item.PSIsContainer -or $relative -eq 'release-manifest.json') { continue }
        if ($item.Name -in $forbidden -or $item.Name -like '.env.*' -or
            $item.Extension -in @('.log', '.pdb', '.tmp', '.part', '.invalid')) {
            throw "Personal or development file in release: $relative"
        }
        [pscustomobject]@{
            Path = $relative
            Size = $item.Length
            Sha256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
        }
    }
}

function Assert-ReleaseInventory([string]$Directory, [object[]]$Files) {
    # Never read a path from the manifest directly. Only files discovered inside
    # the actual publish tree are eligible, and each must appear exactly once.
    $actual = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in Get-ReleaseInventory $Directory) { $actual.Add($entry.Path, $entry) }
    foreach ($entry in $Files) {
        $path = ([string]$entry.Path).Replace('\', '/')
        if (-not $actual.ContainsKey($path)) { throw "Missing, invalid or duplicate release file: $path" }
        $file = $actual[$path]
        if ($null -eq $entry.Size -or $file.Size -ne $entry.Size -or $file.Sha256 -ne $entry.Sha256) {
            throw "Release file size or checksum mismatch: $path"
        }
        [void]$actual.Remove($path)
    }
    if ($actual.Count) { throw "Unlisted files in release: $($actual.Keys -join ', ')" }
}
