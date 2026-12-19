param([switch]$Test, [string]$TargetDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$localBin = Join-Path $root '.tools\rust\bin'
$oldPath = $env:PATH
$oldCargoHome = $env:CARGO_HOME
Push-Location (Join-Path $root 'native\NS2ProCore')
try {
    if (Test-Path -LiteralPath (Join-Path $localBin 'cargo.exe')) {
        $env:PATH = "$localBin;$oldPath"
        $env:CARGO_HOME = Join-Path $root '.tools\cargo-home'
    }
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw 'Install stable Rust for Windows x64 with Cargo.' }
    $hostLine = rustc -vV | Where-Object { $_ -like 'host:*' }
    if ($LASTEXITCODE -or $hostLine -notmatch '^host: (x86_64-pc-windows-(msvc|gnu))$') {
        throw 'NS2Pro requires an x86_64 Windows Rust toolchain.'
    }
    $target = $Matches[1]
    if (-not $TargetDirectory) { $TargetDirectory = Join-Path $root 'src\NS2Pro.Core\obj\rust' }
    $options = @('--locked','--offline','--target',$target,'--target-dir',$TargetDirectory)
    if ($Test) {
        cargo test @options
        if ($LASTEXITCODE) { throw 'Rust protocol tests failed' }
    } else {
        cargo build --release @options
        if ($LASTEXITCODE) { throw 'Rust core build failed' }
        Copy-Item -LiteralPath (Join-Path $TargetDirectory "$target\release\ns2pro_core.dll") -Destination $TargetDirectory -Force
    }
} finally {
    Pop-Location
    $env:PATH = $oldPath
    $env:CARGO_HOME = $oldCargoHome
}
