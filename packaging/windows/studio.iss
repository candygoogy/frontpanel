#define AppTitle "Frontpanel Studio"
#define Launcher "Frontpanel Studio.exe"

[Setup]
AppId=FrontpanelStudio
AppName={#AppTitle}
AppVersion={#ReleaseVersion}
VersionInfoVersion={#ReleaseVersion}.0
AppPublisher=Frontpanel
DefaultDirName={userpf}\{#AppTitle}
DefaultGroupName={#AppTitle}
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern dynamic
SetupIconFile=..\..\src\Frontpanel.Desktop\Assets\Frontpanel.ico
UninstallDisplayIcon={app}\{#Launcher}
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=no
RestartApplications=no

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\{#AppTitle}"; Filename: "{app}\{#Launcher}"; WorkingDir: "{app}"; Check: not WizardNoIcons

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Existing, Incoming: Int64;
  Entry: TFindRec;
  RegisteredDir: String;
begin
  Result := '';
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\FrontpanelStudio_is1',
       'InstallLocation', RegisteredDir) and
     (CompareText(RemoveBackslashUnlessRoot(RegisteredDir), ExpandConstant('{app}')) = 0) and
     FileExists(ExpandConstant('{app}\Frontpanel.Desktop.dll')) and
     FileExists(ExpandConstant('{app}\unins000.exe')) and
     FileExists(ExpandConstant('{app}\unins000.dat')) then
  begin
    if not GetPackedVersion(ExpandConstant('{app}\{#Launcher}'), Existing) or
       not StrToVersion('{#ReleaseVersion}.0', Incoming) then
      Result := 'Cannot verify the installed version. Choose an empty folder.'
    else if ComparePackedVersion(Existing, Incoming) > 0 then
      Result := 'A newer version of Frontpanel Studio is already installed.';
    Exit;
  end;

  if FindFirst(ExpandConstant('{app}\*'), Entry) then
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then
      begin
        Result := 'Choose an empty folder or the existing Frontpanel Studio installation.';
        Exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;
