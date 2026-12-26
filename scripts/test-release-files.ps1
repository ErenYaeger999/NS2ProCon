# Synthetic payload only. No signing, installers, downloads or shortcut changes.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'release-files.ps1')

function Assert-ReleaseRejection([scriptblock]$Operation, [string]$Expected) {
    try { & $Operation | Out-Null }
    catch {
        if ($_.Exception.Message -notlike "$Expected*") { throw }
        return
    }
    throw "Expected release guard did not run: $Expected"
}

$parent = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\checks'))
$name = 'release-fixture-' + [guid]::NewGuid().ToString('N')
$fixture = Join-Path $parent $name
New-Item -ItemType Directory -Path $fixture | Out-Null
try {
    $payload = Join-Path $fixture 'payload'
    Assert-EmptyReleaseDirectory $payload
    New-Item -ItemType Directory -Path $payload | Out-Null
    Assert-EmptyReleaseDirectory $payload
    Assert-ReleaseRejection { Assert-OutsideReleaseDirectory $payload (Join-Path $payload 'reports') } 'Reports and packages'
    Assert-OutsideReleaseDirectory $payload (Join-Path $fixture 'payload-reports')
    $nested = Join-Path $payload 'nested'
    New-Item -ItemType Directory -Path $nested | Out-Null
    $file = Join-Path $nested '说明.txt'
    Set-Content -LiteralPath $file -Value 'original' -Encoding utf8
    Assert-ReleaseRejection { Assert-EmptyReleaseDirectory $payload } 'Choose a new or empty'
    $inventory = @(Get-ReleaseInventory $payload)
    $manifest = Join-Path $payload 'release-manifest.json'
    @{ Files = $inventory } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifest -Encoding utf8
    $files = (Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).Files
    Assert-ReleaseInventory $payload $files
    Assert-ReleaseRejection { New-ReleaseArchive $payload (Join-Path $payload 'test.zip') } 'Reports and packages'
    $zip = Join-Path $fixture 'test.zip'
    New-ReleaseArchive $payload $zip
    $extracted = Join-Path $fixture 'extracted'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extracted)
    Assert-ReleaseInventory $extracted $files
    if ((Get-FileHash -LiteralPath "$extracted\release-manifest.json").Hash -ne (Get-FileHash -LiteralPath $manifest).Hash) {
        throw 'Portable release manifest mismatch'
    }
    Assert-ReleaseRejection { Assert-ReleaseInventory $payload ($files + $files) } 'Missing, invalid or duplicate'
    Assert-ReleaseRejection { Assert-ReleaseInventory $payload @(@{ Path = '../outside.txt' }) } 'Missing, invalid or duplicate'
    Set-Content -LiteralPath $file -Value 'modified' -Encoding utf8
    Assert-ReleaseRejection { Assert-ReleaseInventory $payload $files } 'Release file size or checksum mismatch'
    Remove-Item -LiteralPath $file
    Assert-ReleaseRejection { Assert-ReleaseInventory $payload $files } 'Missing, invalid or duplicate'
    Set-Content -LiteralPath $file -Value 'original' -Encoding utf8
    $extra = Join-Path $nested 'harmless-extra.txt'
    Set-Content -LiteralPath $extra -Value 'must not ship'
    Assert-ReleaseRejection { & (Join-Path $PSScriptRoot 'check-release.ps1') -PublishDirectory $payload } 'Unlisted files'
    Remove-Item -LiteralPath $extra
    foreach ($forbidden in @('settings.json', 'session.log', 'Start-PC.cmd', '.env.local', 'Release-Manifest.json', 'debug.pdb')) {
        $bad = Join-Path $nested $forbidden
        Set-Content -LiteralPath $bad -Value 'fixture'
        Assert-ReleaseRejection { Get-ReleaseInventory $payload } 'Personal or development file'
        Remove-Item -LiteralPath $bad
    }
    Assert-ReleaseInventory $payload $files
    Write-Output 'PASS: fresh output, isolated reports, exact inventory and recursive release exclusions.'
} finally {
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    if ((Split-Path -Parent $resolved) -ne $parent -or (Split-Path -Leaf $resolved) -ne $name) {
        throw "Unexpected release fixture path: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
