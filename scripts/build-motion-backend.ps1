param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$changes = Join-Path $root 'third_party/viiper-ns2pro'
$base = 'b78e31e93e84b4cb7c4b4c15b8aace10749106d2'
$checkout = Join-Path $root '.tools/viiper-src'
$work = Join-Path $root '.tools/viiper-build'
$output = [IO.Path]::GetFullPath($OutputDirectory)
$null = New-Item -ItemType Directory -Path $output, $work -Force
if (Test-Path -LiteralPath "$root/.tools/go/bin/go.exe") {
    $env:PATH = "$root\.tools\go\bin;$env:PATH"
    $env:GOPATH = "$root\.tools\go-work"
    $env:GOCACHE = "$root\.tools\go-cache"
}
$env:GOWORK = 'off'
$env:GOTOOLCHAIN = 'local'
if ((& go env GOVERSION) -ne 'go1.26.12') { throw 'Install Go 1.26.12 for Windows x64 before publishing.' }
if (!(Test-Path -LiteralPath "$checkout/.git")) {
    & git clone --depth=1 --branch v0.1.9-rc4.6.6 https://github.com/hbashton/VIIPER.git $checkout
    if ($LASTEXITCODE) { throw 'Cannot obtain VIIPER sources' }
}
# Export only the pinned tree. Never build local edits from the research checkout.
$stage = Join-Path $work ([guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $stage
& git -C $checkout -c core.autocrlf=false archive --format=tar "--output=$work/upstream.tar" $base
if ($LASTEXITCODE) { throw 'Pinned VIIPER revision not found' }
& tar.exe -xf "$work/upstream.tar" -C $stage
if ($LASTEXITCODE) { throw 'Cannot extract VIIPER' }
Push-Location $stage
try {
    & git init -q
    if ($LASTEXITCODE) { throw 'Cannot isolate patch directory' }
    & git -c core.autocrlf=false apply "$changes/motion.patch"
    if ($LASTEXITCODE) { throw 'VIIPER motion patch failed' }
    Copy-Item -LiteralPath "$changes/pro_motion.go" -Destination device/ns2pro
    if (Test-Path -LiteralPath "$changes/pro_motion_test.go") {
        Copy-Item -LiteralPath "$changes/pro_motion_test.go" -Destination device/ns2pro
    }
    Copy-Item -LiteralPath "$changes/rebuild.ps1" -Destination .
    & go mod vendor
    if ($LASTEXITCODE) { throw 'Cannot vendor VIIPER dependencies' }
    & go mod verify
    if ($LASTEXITCODE) { throw 'VIIPER module verification failed' }
    & go test -mod=vendor ./device/ns2pro
    if ($LASTEXITCODE) { throw 'VIIPER motion tests failed' }
    & tar.exe -a -cf "$output/source.zip" --exclude=.git .
    if ($LASTEXITCODE) { throw 'Cannot package corresponding source' }
    & ./rebuild.ps1
    $sha = (Get-FileHash -LiteralPath viiper.exe -Algorithm SHA256).Hash
    $components = Get-Content -LiteralPath "$root/src/NS2Pro.App/Services/EnhancementComponents.cs" -Raw
    if (!$components.Contains('MotionBackendHash = "' + $sha + '"')) { throw "Unexpected VIIPER motion binary hash $sha" }
    Copy-Item -LiteralPath 'viiper.exe', 'LICENSE.txt', "$changes/README.md" -Destination $output -Force
    Write-Output "Verified VIIPER motion backend $sha"
} finally {
    Pop-Location
    $parent = (Resolve-Path -LiteralPath $work).Path
    $actual = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path -Parent $actual) -eq $parent -and (Split-Path -Leaf $actual) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
