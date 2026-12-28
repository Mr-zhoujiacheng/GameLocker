; Game Locker 安装包脚本（Inno Setup 6）
; 用法：ISCC.exe GameLocker.iss
; 源目录 = dotnet build 的 Release 产物；产物落在仓库外的 ..\dist\ 下
; 说明：publish 目录（dotnet publish 产物）不含 GameLocker.pri，运行时无法加载 XAML，
;       故打包统一取 build 产物，并排除 publish 与 *.pdb

#define AppName "Game Locker"
#define AppVersion "4.1.2"
#define AppPublisher "Mr-zhoujiacheng"
#define AppUrl "https://github.com/Mr-zhoujiacheng/GameLocker"
#ifndef SrcDir
#define SrcDir "bin\Release\net8.0-windows10.0.19041.0\win-x64"
#endif
#ifndef OutputTag
#define OutputTag "v" + AppVersion
#endif

[Setup]
AppId={{A7F3C4E2-9B21-4E7D-8C5A-6D4E3F1B2A90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
; 每用户安装（无需管理员）：默认落到 %LOCALAPPDATA%\Programs\GameLocker
PrivilegesRequired=lowest
DefaultDirName={autopf}\GameLocker
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=GameLocker-Setup-{#OutputTag}
SetupIconFile=Assets\GameLocker.ico
UninstallDisplayIcon={app}\GameLocker.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; 覆盖安装时自动结束正在运行的 Game Locker（Restart Manager）
CloseApplications=yes

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "{#SrcDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "publish,publish\*,*.pdb"

[InstallDelete]
; 小黄鸭的 XeSS/FSR/FSR4 接管后端已下线，升级安装时清掉旧版本残留
Type: filesandordirs; Name: "{app}\XeSSFG"
Type: filesandordirs; Name: "{app}\Mako"
; 升级安装时清理旧版 Xbox FSE 同步的 resources.pri，防止加载过期 XBF 资源
Type: files; Name: "{app}\resources.pri"

[Registry]
Root: HKCU; Subkey: "Software\GameLocker"; ValueType: string; ValueName: "InstallPath"; ValueData: "{app}\GameLocker.exe"; Flags: uninsdeletevalue uninsdeletekeyifempty

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\GameLocker.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\GameLocker.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\GameLocker.exe"; Description: "立即启动 {#AppName}"; Flags: nowait postinstall skipifsilent
; 内置更新器走静默安装（/VERYSILENT），RestartApplications 在静默模式下不生效，
; 这里补一条只在静默安装后执行的启动项，保证升级完自动重新打开
Filename: "{app}\GameLocker.exe"; Flags: nowait skipifnotsilent

[Code]
const
  Key = 'Software\Microsoft\Windows\CurrentVersion\GamingConfiguration';

procedure RestoreGamingHome;
var
  DirectHome, CurrentHome, OriginalHome: string;
  OriginalValue: Cardinal;
begin
  if not RegQueryStringValue(HKCU, Key, 'GameLocker.DirectHomeAttempt', DirectHome) then
    Exit;
  if RegQueryStringValue(HKCU, Key, 'GamingHomeApp', CurrentHome) and
     (CompareText(CurrentHome, DirectHome) = 0) and
     RegQueryStringValue(HKCU, Key, 'GameLocker.OriginalGamingHomeApp', OriginalHome) then
  begin
    RegWriteStringValue(HKCU, Key, 'GamingHomeApp', OriginalHome);
    if RegQueryDWordValue(HKCU, Key, 'GameLocker.OriginalStartupToGamingHome', OriginalValue) then
      RegWriteDWordValue(HKCU, Key, 'StartupToGamingHome', OriginalValue);
    if RegQueryDWordValue(HKCU, Key, 'GameLocker.OriginalShowOnDesktopSwitcher', OriginalValue) then
      RegWriteDWordValue(HKCU, Key, 'ShowOnDesktopSwitcher', OriginalValue);
    RegDeleteValue(HKCU, Key, 'GameLocker.OriginalGamingHomeApp');
    RegDeleteValue(HKCU, Key, 'GameLocker.OriginalStartupToGamingHome');
    RegDeleteValue(HKCU, Key, 'GameLocker.OriginalShowOnDesktopSwitcher');
  end;
  RegDeleteValue(HKCU, Key, 'GameLocker.DirectHomeAttempt');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command, InstalledExe: string;
begin
  if CurUninstallStep <> usUninstall then
    Exit;
  InstalledExe := ExpandConstant('{app}\GameLocker.exe');
  if RegQueryStringValue(HKCU, 'Software\GameLocker', 'InstallPath', Command) and
     (CompareText(InstalledExe, Command) = 0) then
    RestoreGamingHome;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'GameLocker', Command) and
     ((CompareText(Trim(Command), '"' + InstalledExe + '"') = 0) or
      (CompareText(Trim(Command), '"' + InstalledExe + '" --autostart') = 0) or
      (CompareText(Trim(Command), InstalledExe) = 0)) then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'GameLocker');
end;
