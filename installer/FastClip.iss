; Установщик FastClip. Сборка: package.ps1
#ifndef AppVer
  #define AppVer "1.0.0"
#endif
[Setup]
AppId={{6B0E7C52-3C1D-4B57-9E55-7A1F0C6D2F18}
AppName=FastClip
AppVersion={#AppVer}
AppVerName=FastClip {#AppVer}
AppPublisher=FastClip
DefaultDirName={localappdata}\Programs\FastClip
DisableProgramGroupPage=yes
DisableDirPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\dist
OutputBaseFilename=FastClip-{#AppVer}-setup
SetupIconFile=..\assets\FastClip.ico
UninstallDisplayIcon={app}\FastClip.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.Autostart=Запускать вместе с Windows
en.Autostart=Start with Windows
ru.CloseFirst=FastClip не закрылся. Закройте его: значок в трее, «Выход», и повторите установку.
en.CloseFirst=FastClip is still running. Exit it from the tray icon and try again.

[Tasks]
Name: "autostart"; Description: "{cm:Autostart}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "..\dist\stage\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\FastClip"; Filename: "{app}\FastClip.exe"
Name: "{autodesktop}\FastClip"; Filename: "{app}\FastClip.exe"; Tasks: desktopicon; Check: not Updating

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "FastClip"; ValueData: """{app}\FastClip.exe"""; Tasks: autostart; Check: not Updating

[Run]
Filename: "{app}\FastClip.exe"; Description: "{cm:LaunchProgram,FastClip}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\FastClip.exe"; Parameters: "--quit"; RunOnceId: "quit"

[Code]
var Closed: String;

{ Программа обновляет сама себя: установщик работает молча, автозапуск и значки не трогает, а в конце запускает её снова. }
function Updating: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

function DataArg: String;
begin
  Result := ExpandConstant('{param:data|}');
  if Result <> '' then Result := ' --data "' + Result + '"';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Exe: String; Code: Integer;
begin
  Exe := ExpandConstant('{app}\FastClip.exe');
  if FileExists(Exe) then
    if not Exec(Exe, '--quit' + DataArg, '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      Result := CustomMessage('CloseFirst')
    else
      Closed := Exe;
end;

{ Вызывается и после неудачи: тогда снова запустится прежняя версия. }
procedure DeinitializeSetup;
var Code: Integer; Args: String;
begin
  if Updating and (Closed <> '') then begin
    Args := DataArg;
    if ExpandConstant('{param:noui|0}') = '1' then Args := Args + ' --no-ui';
    Exec(Closed, Trim(Args), '', SW_SHOWNORMAL, ewNoWait, Code);
  end;
end;

{ Автозапуск убираем, только если он ведёт на удаляемую копию. История остаётся на месте. }
procedure CurUninstallStepChanged(Step: TUninstallStep);
var V: String;
begin
  if Step = usPostUninstall then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'FastClip', V) then
      if Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(V)) > 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'FastClip');
end;
