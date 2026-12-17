; FindHistory installer script (Inno Setup 6.3+).

#ifndef AppVersion
  #error AppVersion must be defined (for example /DAppVersion=1.6.0).
#endif

#ifndef PayloadDir
  #error PayloadDir must be defined.
#endif

#ifndef OutputDir
  #define OutputDir "."
#endif

#ifndef OutputBaseFilename
  #define OutputBaseFilename "FindHistory-Setup-v" + AppVersion
#endif

#ifndef RuntimeIdentifier
  #define RuntimeIdentifier "win-x64"
#endif

#ifdef TestMode
  #define MyAppId "{{9E6D4D52-0E1B-4A7A-8B5E-6F2B7C9D0A11}"
  #define MyAppName "FindHistory Installer Test"
  #define ShortcutName "FindHistory Installer Test"
  #define AutoStartValueName "FindHistoryInstallerTest"
  #define MyAppMutex "FindHistory.InstallerTest.SingleInstance"
#else
  #define MyAppId "{{8C4B741F-3F7E-4E36-9B61-2A7E0B8B6D51}"
  #define MyAppName "FindHistory"
  #define ShortcutName "FindHistory"
  #define AutoStartValueName "FindHistory"
  #define MyAppMutex "FindHistory.SingleInstance"
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#AppVersion}
AppVerName={#MyAppName} {#AppVersion}
AppPublisher=Code2731
AppPublisherURL=https://github.com/Code2731/FindHistory
AppSupportURL=https://github.com/Code2731/FindHistory/issues
AppUpdatesURL=https://github.com/Code2731/FindHistory/releases
VersionInfoCompany=Code2731
VersionInfoDescription={#MyAppName} Setup
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\FindHistory
DefaultGroupName={#ShortcutName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
AppMutex={#MyAppMutex}
MinVersion=10.0
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=auto
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
SetupIconFile=..\Assets\findhistory.ico
UninstallDisplayIcon={app}\FindHistory.exe
UninstallDisplayName={#MyAppName} {#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

#ifdef SignToolName
SignTool={#SignToolName}
SignedUninstaller=yes
#endif

#ifdef Arm64
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible and not arm64
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Files]
#include "FindHistory-payload-files.inc"

[Dirs]
#include "FindHistory-payload-dirs.inc"

[Icons]
Name: "{autoprograms}\{#ShortcutName}"; Filename: "{app}\FindHistory.exe"; WorkingDir: "{app}"; IconFilename: "{app}\FindHistory.exe"; Comment: "{#MyAppName}"

[Run]
Filename: "{app}\FindHistory.exe"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  AutoStartValueName = '{#AutoStartValueName}';

function GetInstalledAutoStartCommand: String;
begin
  Result := '"' + ExpandConstant('{app}\FindHistory.exe') + '" --background';
end;

function IsFindHistoryCommand(const Value: String): Boolean;
var
  I: Integer;
  PathPart: String;
begin
  Result := False;
  if (Length(Value) < 3) or (Value[1] <> '"') then
    Exit;
  I := 2;
  while (I <= Length(Value)) and (Value[I] <> '"') do
    Inc(I);
  if (I > Length(Value)) or (I <= 2) then
    Exit;
  PathPart := Copy(Value, 2, I - 2);
  Result := CompareText(ExtractFileName(PathPart), 'FindHistory.exe') = 0;
end;

function MoveAutoStartToInstallDirectory(const Value: String): String;
var
  I: Integer;
  Suffix: String;
begin
  Result := Value;
  if not IsFindHistoryCommand(Value) then
    Exit;
  I := 2;
  while (I <= Length(Value)) and (Value[I] <> '"') do
    Inc(I);
  Suffix := Copy(Value, I + 1, Length(Value) - I);
  if (Suffix <> ' --background') and (Suffix <> '') then
    Exit;
  Result := '"' + ExpandConstant('{app}\FindHistory.exe') + '"' + Suffix;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Value: String;
begin
  if CurStep = ssPostInstall then
  begin
    if RegQueryStringValue(HKCU, RunKey, AutoStartValueName, Value) then
      RegWriteStringValue(HKCU, RunKey, AutoStartValueName,
        MoveAutoStartToInstallDirectory(Value));
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Value: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    if RegQueryStringValue(HKCU, RunKey, AutoStartValueName, Value) then
    begin
      if CompareText(Value, GetInstalledAutoStartCommand) = 0 then
        RegDeleteValue(HKCU, RunKey, AutoStartValueName);
    end;
  end;
end;
