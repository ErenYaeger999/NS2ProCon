# Compile tiny isolated fixtures from the real installer. No live app, settings, driver or shortcut is touched.
param([string]$Compiler)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Compiler) {
    $version = (Get-Content -Raw -LiteralPath (Join-Path $root 'installer\toolchain.json') | ConvertFrom-Json).version
    $Compiler = Join-Path $root ".tools\innosetup-$version\tools\ISCC.exe"
}
$guid = [Guid]::NewGuid().ToString().ToUpperInvariant()
$work = Join-Path $root "artifacts\checks\update-$guid"
$payload = Join-Path $work 'payload'
$installed = Join-Path $work '安装版 App'
$portable = Join-Path $work '便携版 App'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{' + $guid + '}_is1'
if ((Test-Path -LiteralPath $work) -or (Test-Path -LiteralPath $key)) { throw 'Expected a fresh test location' }
New-Item -ItemType Directory -Path "$payload\Assets","$payload\Prerequisites",$portable | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'src\NS2Pro.App\Assets\App.ico') -Destination "$payload\Assets"
Copy-Item -LiteralPath (Join-Path $root 'installer\ChineseSimplified.isl'),(Join-Path $root 'installer\obsolete-files.iss') -Destination $work
# Register a known fixture digest in the isolated copy of the migration table.
Set-Content -LiteralPath "$work\old-runtime.dll" -Value 'Old runtime assembly'
$digest = (Get-FileHash -LiteralPath "$work\old-runtime.dll" -Algorithm SHA256).Hash
Add-Content -LiteralPath "$work\obsolete-files.iss" -Value "#emit OldRuntime(""ObsoleteFixture.dll"", ""$digest"")"
Set-Content -LiteralPath "$payload\Prerequisites\ViGEmBus_1.22.0_x64_x86_arm64.exe" -Value 'Not executable'
Set-Content -LiteralPath "$payload\release-manifest.json" -Value '{}'
$script = Get-Content -Raw -LiteralPath (Join-Path $root 'installer\NS2Pro.iss')
$script = $script.Replace('{autodesktop}', "$work\desktop").Replace('{autoprograms}', "$work\menu").
    Replace('Local\NS2Pro.NativeApp', "Local\NS2Pro.Test.$guid").Replace('Local\NS2Pro.Installer', "Local\NS2Pro.SetupTest.$guid")
[IO.File]::WriteAllText("$work\fixture.iss", $script, [Text.UTF8Encoding]::new($true))
# A fake client follows the same readiness protocol and records the post-update launch.
@'
using System;
using System.IO;
using System.Threading;
static class Probe {
    static int Main(string[] args) {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        if (args.Length == 0) { File.WriteAllText(Path.Combine(dir,"reopened"),"yes"); return 0; }
        using (var ready = EventWaitHandle.OpenExisting(@"Local\NS2Pro.Update." + args[0]))
            return ready.WaitOne(30000) ? 0 : 1;
    }
}
'@ | Set-Content -LiteralPath "$work\probe.cs" -Encoding ascii
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$payload\NS2Pro.exe" "$work\probe.cs"
if ($LASTEXITCODE) { throw 'Probe compilation failed' }
$common = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NORESTARTAPPLICATIONS /CURRENTUSER'
function Invoke-IsolatedSetup([string]$Path, [string]$Options, [bool]$Reject = $false) {
    $process = Start-Process -FilePath $Path -ArgumentList $Options -WindowStyle Hidden -PassThru
    if (-not $process.WaitForExit(60000)) { throw "Timeout in $Path" }
    if (($process.ExitCode -ne 0) -ne $Reject) { throw "Unexpected exit $($process.ExitCode) in $Path. Logs in $work" }
}
function Test-ClientUpdate([string]$Folder, [string]$Kind, [string]$Options) {
    $token = [guid]::NewGuid().ToString('N')
    $event = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, "Local\NS2Pro.Update.$token")
    try {
        $client = Start-Process -FilePath "$Folder\NS2Pro.exe" -ArgumentList $token -WindowStyle Hidden -PassThru
        Invoke-IsolatedSetup "$work\new.exe" "$common /NS2UPDATE=$token /NS2PID=$($client.Id) $Options /LOG=""$work\$Kind.log"""
        if (-not $client.WaitForExit(1000) -or $client.ExitCode) { throw "Client handshake failed for $Kind" }
        for ($i = 0; $i -lt 80 -and -not (Test-Path -LiteralPath "$Folder\reopened"); $i++) { Start-Sleep -Milliseconds 100 }
        if (-not (Test-Path -LiteralPath "$Folder\reopened") -or (Get-Content -LiteralPath "$Folder\version.txt") -ne '1.2.0') {
            throw "Update failed to replace and reopen $Kind"
        }
    } finally { $event.Dispose() }
}
try {
    foreach ($stage in @(@('old','1.1.0'), @('new','1.2.0'))) {
        Set-Content -LiteralPath "$payload\version.txt" -Value $stage[1]
        & $Compiler '/Q' "/O$work" "/F$($stage[0])" "/DPublishDir=$payload" "/DAppVersion=$($stage[1])" "/DAppDisplayName=NS2Pro QA $guid" "/DAppGuid=$guid" "$work\fixture.iss"
        if ($LASTEXITCODE) { throw 'Installer compilation failed' }
    }
    # A fresh install must not delete unrelated files in the selected directory.
    New-Item -ItemType Directory -Path $installed | Out-Null
    Copy-Item -LiteralPath "$work\old-runtime.dll" -Destination "$installed\ObsoleteFixture.dll"
    Invoke-IsolatedSetup "$work\old.exe" "$common /TASKS="""" /DIR=""$installed"" /LOG=""$work\first.log"""
    if ((Get-ItemProperty -LiteralPath $key).DisplayVersion -ne '1.1.0') { throw 'Fresh installation failed' }
    if (-not (Test-Path -LiteralPath "$installed\ObsoleteFixture.dll")) { throw 'Fresh installation deleted a pre-existing runtime file' }
    foreach ($name in 'NS2Pro.exe','release-manifest.json','version.txt') {
        Copy-Item -LiteralPath (Join-Path $installed $name) -Destination $portable
    }
    Set-Content -LiteralPath "$portable\DirectML.dll" -Value 'Keep this unrelated file'
    Copy-Item -LiteralPath "$work\old-runtime.dll" -Destination "$portable\ObsoleteFixture.dll"
    Test-ClientUpdate $portable 'portable' "/NS2PORTABLE=1 /DIR=""$portable"""
    if ((Test-Path "$portable\unins*.dat") -or -not (Test-Path -LiteralPath "$portable\DirectML.dll") -or
        -not (Test-Path -LiteralPath "$portable\ObsoleteFixture.dll") -or
        (Get-ItemProperty -LiteralPath $key).DisplayVersion -ne '1.1.0') { throw 'Portable update affected the local installation or other files' }
    Set-Content -LiteralPath "$installed\System.Data.dll" -Value 'Different content with the same name'
    Test-ClientUpdate $installed 'installed' ''
    if ((Test-Path -LiteralPath "$installed\ObsoleteFixture.dll") -or -not (Test-Path -LiteralPath "$installed\System.Data.dll")) {
        throw 'Runtime migration must remove only the obsolete files from the installed copy'
    }
    $record = Get-ItemProperty -LiteralPath $key
    if ($record.DisplayVersion -ne '1.2.0' -or $record.InstallLocation.TrimEnd('\') -ne $installed) { throw 'Update did not retain the installed path and scope' }
    Invoke-IsolatedSetup "$work\old.exe" "$common /LOG=""$work\downgrade.log""" $true
    Invoke-IsolatedSetup "$work\new.exe" "$common /NS2UPDATE=invalid /LOG=""$work\incomplete.log""" $true
    Write-Output 'PASS: per-user installation, portable and installed update, handshake, relaunch, downgrade and incomplete-request rejection.'
} finally {
    if (Test-Path -LiteralPath "$installed\unins000.exe") {
        Invoke-IsolatedSetup "$installed\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    }
    if (Test-Path -LiteralPath $key) { throw 'Isolated uninstall record remained' }
}
