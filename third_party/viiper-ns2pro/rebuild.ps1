$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $env:GOOS = 'windows'
    $env:GOARCH = 'amd64'
    $env:GOAMD64 = 'v1'
    $env:CGO_ENABLED = '0'
    $env:GOWORK = 'off'
    $env:GOTOOLCHAIN = 'local'
    $env:GOFLAGS = ''
    if ((& go env GOVERSION) -ne 'go1.26.12') { throw 'Requires Go 1.26.12' }
    $version = 'v0.1.9-rc4.6.6-ns2pro.motion1'
    $base = 'b78e31e93e84b4cb7c4b4c15b8aace10749106d2'
    $flags = "-s -w -X main.Version=$version -X main.Commit=$base -X github.com/Alia5/VIIPER/internal/codegen/common.Version=$version"
    & go build -mod=vendor -buildvcs=false -tags release -trimpath -ldflags $flags -o viiper.exe ./cmd/viiper
    if ($LASTEXITCODE) { throw 'VIIPER build failed' }
} finally { Pop-Location }
