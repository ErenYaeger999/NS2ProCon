#ifndef PublishDir
  #error PublishDir must point at the verified publish folder
#endif
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef AppDisplayName
  #error AppDisplayName is required
#endif
#ifndef AppGuid
  #define AppGuid "C9638C50-B604-4185-A798-2B034C74847D"
#endif

[Setup]
AppId={{{#AppGuid}}
AppName={#AppDisplayName}
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}.0
AppPublisher={#AppDisplayName}
AppSupportURL=mailto:945558278@qq.com
AppContact=945558278@qq.com
DefaultDirName={autopf}\{#AppDisplayName}
DefaultGroupName={#AppDisplayName}
DisableProgramGroupPage=yes
ShowLanguageDialog=no
; Stable AppId + these options update an existing installation in place.
UsePreviousAppDir=yes
DisableDirPage=auto
AlwaysShowDirOnReadyPage=yes
UsePreviousGroup=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19041
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
UsePreviousPrivileges=yes
OutputDir={#SourcePath}..\artifacts\release
OutputBaseFilename=NS2Pro-{#AppVersion}-win-x64-setup
SetupIconFile={#PublishDir}\Assets\App.ico
UninstallDisplayIcon={app}\NS2Pro.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\NS2Pro.NativeApp
SetupMutex=Local\NS2Pro.Installer
Uninstallable=not PortableUpdate
CreateUninstallRegKey=not PortableUpdate
CloseApplications=no
RestartApplications=no
UsePreviousTasks=yes
UninstallDisplayName={#AppDisplayName}
DisableReadyPage=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "xboxdriver"; Description: "安装 Xbox 360 驱动（ViGEmBus，推荐）"; GroupDescription: "手柄支持（仅使用 Nintendo 或 PlayStation 时可跳过）"; Check: OfferXboxDriver
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "快捷方式："

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PublishDir}\Prerequisites\ViGEmBus_1.22.0_x64_x86_arm64.exe"; Flags: dontcopy

[Icons]
Name: "{autoprograms}\{#AppDisplayName}"; Check: not PortableUpdate; Filename: "{app}\NS2Pro.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppDisplayName}"; Check: not PortableUpdate; Filename: "{app}\NS2Pro.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[InstallDelete]
#include "obsolete-files.iss"
Type: files; Check: not PortableUpdate; Name: "{autoprograms}\NS2 Pro.lnk"
Type: files; Check: not PortableUpdate; Name: "{autodesktop}\NS2 Pro 无线连接 PC.lnk"

[Run]
Filename: "{app}\NS2Pro.exe"; Description: "打开{#AppDisplayName}，开始连接手柄"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: CanLaunch
Filename: "{app}\NS2Pro.exe"; Flags: nowait runasoriginaluser; Check: RestartAfterUpdate

[Code]
var
  DriverNeedsRestart: Boolean;
  UpdatingExistingInstall: Boolean;
  PreviousInstallDir: String;

function PortableUpdate: Boolean;
begin
  Result := ExpandConstant('{param:NS2PORTABLE|0}') = '1';
end;

function ClientUpdate: Boolean;
begin
  Result := ExpandConstant('{param:NS2UPDATE|}') <> '';
end;

function RestartAfterUpdate: Boolean;
begin
  Result := ClientUpdate and WizardSilent and not DriverNeedsRestart;
end;

procedure InitializeWizard;
var
  UninstallKey: String;
  RootKey: Integer;
begin
  UninstallKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
  if IsAdminInstallMode then RootKey := HKLM64 else RootKey := HKCU64;
  UpdatingExistingInstall := not PortableUpdate and RegKeyExists(RootKey, UninstallKey);
  if UpdatingExistingInstall then
    RegQueryStringValue(RootKey, UninstallKey, 'InstallLocation', PreviousInstallDir);
end;

{ Never remove similarly named runtime DLLs in a new destination or a portable folder. }
function CanRemoveOldPayload: Boolean;
begin
  Result := UpdatingExistingInstall and (PreviousInstallDir <> '') and
    (CompareText(RemoveBackslashUnlessRoot(PreviousInstallDir),
                 RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) = 0) and
    FileExists(ExpandConstant('{app}\NS2Pro.exe'));
end;

{ Shared runtime names alone do not identify a file as ours. }
function CanRemoveRuntime(FileName, ExpectedHash: String): Boolean;
var
  Path: String;
begin
  Result := False;
  if not CanRemoveOldPayload then exit;
  Path := AddBackslash(ExpandConstant('{app}')) + FileName;
  if not FileExists(Path) then exit;
  try
    Result := CompareText(GetSHA256OfFile(Path), ExpectedHash) = 0;
  except
    Log('Keeping unreadable runtime file: ' + FileName);
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := UpdatingExistingInstall and ((PageID = wpInfoBefore) or (PageID = wpSelectDir) or (PageID = wpSelectTasks));
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if UpdatingExistingInstall and (CurPageID = wpReady) then begin
    WizardForm.ReadyLabel.Caption := '检测到已安装的{#AppDisplayName}，将更新到 v{#AppVersion}。沿用原安装位置、快捷方式和用户设置。';
    WizardForm.NextButton.Caption := '更新(&U)';
  end;
end;

function CanLaunch: Boolean;
begin
  Result := not DriverNeedsRestart;
end;

function HasNewerVersion(RootKey: Integer; var PreviousVersion: String): Boolean;
var
  VersionKey: String;
  InstalledCode, IncomingCode: Int64;
begin
  VersionKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
  Result := RegQueryStringValue(RootKey, VersionKey, 'DisplayVersion', PreviousVersion) and
    StrToVersion(PreviousVersion, InstalledCode) and StrToVersion('{#AppVersion}', IncomingCode) and
    (InstalledCode > IncomingCode);
end;

function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function OpenProcess(Access: Cardinal; Inherit: Boolean; Id: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Timeout: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

{ Notify only the requesting client. Never terminate it or install while its DLLs are in use. }
function WaitForClient: Boolean;
var
  Request, Dir, Key: String;
  Pid, RootKey: Integer;
  Ready, Parent: THandle;
begin
  Result := False;
  Request := ExpandConstant('{param:NS2UPDATE|}');
  Pid := StrToIntDef(ExpandConstant('{param:NS2PID|0}'), 0);
  if not WizardSilent or (Length(Request) <> 32) or (Pid <= 0) or
     CheckForMutexes('Local\NS2Pro.Installer') then exit;
  if PortableUpdate then begin
    Dir := ExpandConstant('{param:DIR|}');
    if IsAdminInstallMode or (Dir = '') or not FileExists(AddBackslash(Dir) + 'release-manifest.json') or
       not FileExists(AddBackslash(Dir) + 'NS2Pro.exe') or FileExists(AddBackslash(Dir) + 'unins000.dat') then exit;
  end else begin
    Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
    if IsAdminInstallMode then RootKey := HKLM64 else RootKey := HKCU64;
    if not RegQueryStringValue(RootKey, Key, 'InstallLocation', Dir) or
       not FileExists(AddBackslash(Dir) + 'NS2Pro.exe') then exit;
  end;
  Parent := OpenProcess($00100000, False, Pid);
  if Parent = 0 then exit;
  try
    Ready := OpenEvent($0002, False, 'Local\NS2Pro.Update.' + Request);
    if Ready = 0 then exit;
    try
      if not SetEvent(Ready) then exit;
      Result := WaitForSingleObject(Parent, 60000) = 0;
    finally
      CloseHandle(Ready);
    end;
  finally
    CloseHandle(Parent);
  end;
end;

function InitializeSetup: Boolean;
var
  PreviousVersion: String;
begin
  Result := False;
  if PortableUpdate and not ClientUpdate then exit;
  if not PortableUpdate and (HasNewerVersion(HKLM64, PreviousVersion) or HasNewerVersion(HKCU64, PreviousVersion)) then begin
    Result := False;
    SuppressibleMsgBox('已安装更高版本 v' + PreviousVersion + '，本安装包不会降级覆盖。若确需回退，请先卸载当前版本；个人设置会保留。', mbInformation, MB_OK, IDOK);
    exit;
  end;
  if ClientUpdate and not WaitForClient then exit;
  Result := not CheckForMutexes('Local\NS2Pro.NativeApp');
  if not Result then
    SuppressibleMsgBox('请先退出{#AppDisplayName}，再运行安装包。如果关闭窗口后仍在后台运行，请从右下角托盘菜单选择「断开并退出」。', mbInformation, MB_OK, IDOK);
end;

function OfferXboxDriver: Boolean;
begin
  { Updates skip the task page. Never add a shared driver without a visible choice. }
  Result := not ClientUpdate and not UpdatingExistingInstall and not RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\ViGEmBus');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExitCode: Integer;
  DriverPath: String;
  Started: Boolean;
begin
  Result := '';
  if ClientUpdate then begin
    if PortableUpdate and (CompareText(RemoveBackslashUnlessRoot(ExpandConstant('{app}')),
        RemoveBackslashUnlessRoot(ExpandConstant('{param:DIR|}'))) <> 0) then Result := '便携版更新目录不匹配。';
    if not PortableUpdate and not UpdatingExistingInstall then Result := '未找到原安装目录。';
    exit;
  end;
  if not OfferXboxDriver or not WizardIsTaskSelected('xboxdriver') then exit;
  WizardForm.PreparingLabel.Caption := '正在安装 Xbox 360 驱动，请稍候…';
  ExtractTemporaryFile('ViGEmBus_1.22.0_x64_x86_arm64.exe');
  DriverPath := ExpandConstant('{tmp}\ViGEmBus_1.22.0_x64_x86_arm64.exe');
  if IsAdminInstallMode then
    Started := Exec(DriverPath, '/exenoui /qn /norestart', '', SW_HIDE, ewWaitUntilTerminated, ExitCode)
  else
    Started := ShellExec('runas', DriverPath, '/exenoui /qn /norestart', '', SW_HIDE, ewWaitUntilTerminated, ExitCode);
  if not Started then begin
    Result := '无法启动 Xbox 360 驱动安装程序。请允许管理员权限，或返回取消勾选该驱动，稍后在连接指南中安装。';
    exit;
  end;
  case ExitCode of
    0: Log('ViGEmBus installed successfully.');
    3010, 1641: begin DriverNeedsRestart := True; NeedsRestart := True; end;
  else
    Result := 'Xbox 360 驱动安装未完成，错误码 ' + IntToStr(ExitCode) + '。可返回取消勾选该驱动，稍后在连接指南中安装。';
  end;
end;

function NeedRestart: Boolean;
begin
  Result := DriverNeedsRestart;
end;
