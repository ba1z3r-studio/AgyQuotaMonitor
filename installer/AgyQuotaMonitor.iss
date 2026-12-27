#ifndef MyAppVersion
  #define MyAppVersion "1.3.1"
#endif
#ifndef PublishDir
  #define PublishDir "..\release\_stage_bin"
#endif
#ifndef OutputDir
  #define OutputDir "..\release"
#endif

[Setup]
AppId={{7C8B5D9E-4B12-4A9E-9A4F-1F2A8D6E3B10}
AppName=Antigravity Quota Monitor
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
AppPublisher=ba1z3r-studio
AppPublisherURL=https://github.com/ba1z3r-studio/AgyQuotaMonitor
AppSupportURL=https://github.com/ba1z3r-studio/AgyQuotaMonitor/issues
PrivilegesRequired=lowest
DefaultDirName={autopf}\AgyQuotaMonitor
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
CloseApplicationsFilter=AgyQuotaMonitor.exe
RestartApplications=yes
OutputDir={#OutputDir}
OutputBaseFilename=AgyQuotaMonitor-Setup-v{#MyAppVersion}
SetupIconFile=..\src\AgyQuotaMonitor.App\Assets\app.ico
UninstallDisplayIcon={app}\AgyQuotaMonitor.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "autostart"; Description: "Start Antigravity Quota Monitor automatically when Windows starts"; GroupDescription: "Startup:"

[Files]
Source: "{#PublishDir}\AgyQuotaMonitor.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Antigravity Quota Monitor"; Filename: "{app}\AgyQuotaMonitor.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AgyQuotaMonitor"; ValueData: """{app}\AgyQuotaMonitor.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\AgyQuotaMonitor.exe"; Description: "Launch Antigravity Quota Monitor in background tray"; Flags: nowait postinstall skipifsilent

[Code]
function InitializeUninstall(): Boolean;
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM AgyQuotaMonitor.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(400);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM AgyQuotaMonitor.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AgyQuotaMonitor');
  end;
end;
