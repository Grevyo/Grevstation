; Inno Setup script for Grevstation.
;
; This does not build the app - run build-installer.ps1 first (or run the two
; commands it contains by hand). It only packages whatever is already sitting
; in publish\ into one downloadable Setup .exe.
;
; Compile with Inno Setup's ISCC.exe, e.g.:
;   ISCC.exe installer\Grevstation.iss

#define MyAppName "Grevstation"
#define MyAppDirName "Grevstation"
#define MyAppVersion "0.29.0"
#define MyAppPublisher "Grevstation"
#define MyAppExeName "Grevstation.exe"
#ifndef MyPublishDir
#define MyPublishDir "..\publish"
#endif
#ifndef MyWebViewBootstrapper
#define MyWebViewBootstrapper "MicrosoftEdgeWebview2Setup.exe"
#endif
#ifndef MyOutputDir
#define MyOutputDir "..\dist"
#endif
#ifndef MyOutputBaseFilename
#define MyOutputBaseFilename "GrevstationSetup"
#endif

[Setup]
; Never change this AppId. It is the same one Grev Home used, which is what makes Grevstation
; install as an upgrade of an existing Grev Home rather than a second app beside it.
AppId={{EA4D6CAE-5909-4557-9BC2-0C9B89151999}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
; C:\GrevCo is the shared home for Grev software. Grevstation's binaries and
; Grev-owned data now both live under this same Grevstation root by default.
DefaultDirName=C:\GrevCo\{#MyAppDirName}
DefaultGroupName={#MyAppName}
; An upgrade from Grev Home would otherwise keep its old "Grev Home" Start menu folder.
UsePreviousGroup=no
DisableProgramGroupPage=yes
; Grevstation already enforces one running instance itself via this named mutex
; (see App.xaml.cs). Reusing it here means Setup asks the user to close a
; running Grevstation before it overwrites its files, instead of failing partway.
; The second name is the mutex used by builds from before the rename (Grev Home).
AppMutex=Local\Grevstation.Shell.Instance,Local\GrevHome.Shell.Instance
OutputDir={#MyOutputDir}
OutputBaseFilename={#MyOutputBaseFilename}
SetupIconFile=..\src\Grevstation\Assets\Brand\Grevstation.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma
SolidCompression=yes
WizardStyle=modern
; Installing outside Program Files does not require elevation, and Grevstation's
; default writable root is the same C:\GrevCo\Grevstation folder.
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible
; Setup removes only files it installed. Runtime-created Profiles, Data, Games,
; BIOS, Packages and other Grevstation content under {app} are not installer-owned
; files and are deliberately preserved unless the user removes them separately.
UninstallDisplayName={#MyAppName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"

[InstallDelete]
; Leftovers from builds made before the rename to Grevstation: the old GrevHome.exe and its
; companion files, and shortcuts that point at it. User data is never touched here.
Type: files; Name: "{app}\GrevHome.*"
Type: files; Name: "{autodesktop}\Grev Home.lnk"
Type: filesandordirs; Name: "{autoprograms}\Grev Home"

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#MyWebViewBootstrapper}"; DestDir: "{tmp}"; Flags: deleteafterinstall

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing the Microsoft WebView2 browser runtime…"; Flags: waituntilterminated runhidden; Check: not IsWebView2Installed
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Grevstation's uninstaller runs unelevated, so it asks the Install Helper service to remove
; itself (the helper's files go at the next restart). Exits quietly if it was never registered.
Filename: "{app}\InstallHelper\GrevstationInstallHelper.exe"; Parameters: "--remove-request"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "RemoveInstallHelper"

[Code]
const
  WebViewClient = 'Software\Microsoft\EdgeUpdate\Clients\{F1E7E5A1-5B7F-4A69-BE3B-22BBE6D17F7B}';

var
  UsagePage: TInputOptionWizardPage;
  ConsolePage: TInputOptionWizardPage;
  GamesPage: TInputOptionWizardPage;
  GamesFolderPage: TInputDirWizardPage;
  BiosPage: TInputOptionWizardPage;
  BiosFolderPage: TInputDirWizardPage;

function EmulatorSetupSelected(): Boolean;
begin
  Result := UsagePage.Values[2];
end;

function ParamIsEnabled(Name: String; DefaultValue: String): Boolean;
begin
  Result := CompareText(ExpandConstant('{param:' + Name + '|' + DefaultValue + '}'), '1') = 0;
end;

function IsUpdateMode(): Boolean;
begin
  Result := ParamIsEnabled('UPDATE', '0');
end;

function ConsoleWasSelected(ConsoleName: String): Boolean;
var
  Selection: String;
begin
  Selection := '|' + ExpandConstant('{param:CONSOLES|}') + '|';
  Result := Pos('|' + ConsoleName + '|', Selection) > 0;
end;

function GamesSetupSelected(): Boolean;
begin
  Result := UsagePage.Values[0] or EmulatorSetupSelected();
end;

function AnyConsoleSelected(): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 0 to ConsolePage.CheckListBox.Items.Count - 1 do
    if ConsolePage.Values[Index] then
    begin
      Result := True;
      Exit;
    end;
end;

procedure InitializeWizard();
begin
  UsagePage := CreateInputOptionPage(wpWelcome,
    'How will you use Grevstation?',
    'Choose whether this PC needs emulator setup.',
    'Grevstation will use this to prepare the right folders and first-launch steps.',
    False, False);
  UsagePage.Add('PC games');
  UsagePage.Add('Apps');
  UsagePage.Add('Emulators and console games');
  UsagePage.Values[0] := ParamIsEnabled('PCGAMES', '1');
  UsagePage.Values[1] := ParamIsEnabled('APPS', '1');
  UsagePage.Values[2] := ParamIsEnabled('EMULATORS', '1');

  ConsolePage := CreateInputOptionPage(UsagePage.ID,
    'Which consoles will you use?',
    'Select every console you want Grevstation to prepare for.',
    'You can change or add systems later inside Grevstation.',
    False, False);
  ConsolePage.Add('PlayStation');
  ConsolePage.Add('PlayStation 2');
  ConsolePage.Add('PlayStation 3');
  ConsolePage.Add('Nintendo DS');
  ConsolePage.Add('Nintendo Switch');
  ConsolePage.Add('Nintendo 3DS');
  ConsolePage.Add('Original Xbox');
  ConsolePage.Values[0] := ConsoleWasSelected('PlayStation');
  ConsolePage.Values[1] := ConsoleWasSelected('PlayStation 2');
  ConsolePage.Values[2] := ConsoleWasSelected('PlayStation 3');
  ConsolePage.Values[3] := ConsoleWasSelected('Nintendo DS');
  ConsolePage.Values[4] := ConsoleWasSelected('Nintendo Switch');
  ConsolePage.Values[5] := ConsoleWasSelected('Nintendo 3DS');
  ConsolePage.Values[6] := ConsoleWasSelected('Original Xbox');

  GamesPage := CreateInputOptionPage(ConsolePage.ID,
    'Do you already have a Games folder?',
    'Grevstation can use an existing library or create its standard folder.',
    'If you use the standard folder, move your legally obtained ROMs and ISOs into C:\GrevCo\Grevstation\Games after setup. Grevstation does not provide game files.',
    True, False);
  GamesPage.Add('Use my existing Games folder (Browse to directory)');
  GamesPage.Add('Use the Grevstation standard (C:\GrevCo\Grevstation\Games)');
  GamesPage.SelectedValueIndex := 1;

  GamesFolderPage := CreateInputDirPage(GamesPage.ID,
    'Choose the Games folder',
    'Select your existing folder or keep the standard Grevstation location.',
    'Grevstation will use this as the default location for scanning and emulator configuration.',
    False, '');
  GamesFolderPage.Add('Games folder:');
  GamesFolderPage.Values[0] := ExpandConstant('{param:GAMESROOT|C:\GrevCo\Grevstation\Games}');

  BiosPage := CreateInputOptionPage(GamesFolderPage.ID,
    'Do you already have a BIOS folder?',
    'Selected console emulators may require BIOS or firmware files that you legally provide.',
    'If you use the standard folder, move legally obtained BIOS or firmware files from hardware you own into C:\GrevCo\Grevstation\bios after setup. Grevstation does not provide BIOS files.',
    True, False);
  BiosPage.Add('Use my existing BIOS folder (Browse to directory)');
  BiosPage.Add('Use the Grevstation standard (C:\GrevCo\Grevstation\bios)');
  BiosPage.SelectedValueIndex := 1;

  BiosFolderPage := CreateInputDirPage(BiosPage.ID,
    'Choose the BIOS folder',
    'Select your existing folder or keep the standard Grevstation location.',
    'This shared location will be supplied to supported emulators during setup.',
    False, '');
  BiosFolderPage.Add('BIOS folder:');
  BiosFolderPage.Values[0] := ExpandConstant('{param:BIOSROOT|C:\GrevCo\Grevstation\bios}');
end;

function IsGrevstationSetupPage(PageID: Integer): Boolean;
begin
  Result := (PageID = UsagePage.ID) or (PageID = ConsolePage.ID) or
    (PageID = GamesPage.ID) or (PageID = GamesFolderPage.ID) or
    (PageID = BiosPage.ID) or (PageID = BiosFolderPage.ID);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  { An update keeps the choices made at first install, so it never asks again. }
  if IsUpdateMode() and IsGrevstationSetupPage(PageID) then
  begin
    Result := True;
    Exit;
  end;
  Result :=
    ((PageID = ConsolePage.ID) and not EmulatorSetupSelected()) or
    (((PageID = GamesPage.ID) or (PageID = GamesFolderPage.ID)) and not GamesSetupSelected()) or
    (((PageID = BiosPage.ID) or (PageID = BiosFolderPage.ID)) and
      (not EmulatorSetupSelected() or not AnyConsoleSelected()));
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  { Silent setup cannot answer a prompt: refusing Next there makes Setup retry the same page
    forever (the hidden message box is dismissed each time), which is how silent updates hung.
    A silent install takes its choices from the command line; anything left unset falls back to
    the standard folders in CurStepChanged. }
  if WizardSilent() or IsUpdateMode() then Exit;
  if (CurPageID = UsagePage.ID) and
     not (UsagePage.Values[0] or UsagePage.Values[1] or UsagePage.Values[2]) then
  begin
    MsgBox('Select at least one way you plan to use Grevstation.', mbInformation, MB_OK);
    Result := False;
  end;
  if (CurPageID = ConsolePage.ID) and EmulatorSetupSelected() and not AnyConsoleSelected() then
  begin
    MsgBox('Select at least one console, or go back and choose PC games and apps only.', mbInformation, MB_OK);
    Result := False;
  end;
end;

function SelectedConsoleList(): String;
var
  Index: Integer;
begin
  Result := '';
  for Index := 0 to ConsolePage.CheckListBox.Items.Count - 1 do
    if ConsolePage.Values[Index] then
    begin
      if Result <> '' then Result := Result + '|';
      Result := Result + ConsolePage.CheckListBox.Items[Index];
    end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  PreferencesFile: String;
  BiosFolder: String;
begin
  if CurStep <> ssPostInstall then Exit;
  { An in-app update must not replace the user's original first-run folder and
    emulator choices with the update launcher's defaults. }
  if IsUpdateMode() then Exit;
  ForceDirectories(GamesFolderPage.Values[0]);
  if EmulatorSetupSelected() and AnyConsoleSelected() then
  begin
    BiosFolder := BiosFolderPage.Values[0];
    ForceDirectories(BiosFolder);
  end
  else
    BiosFolder := ExpandConstant('{app}\bios');

  ForceDirectories(ExpandConstant('{app}\Data'));
  PreferencesFile := ExpandConstant('{app}\Data\installer-first-run.ini');
  SetIniString('Setup', 'GamesRoot', GamesFolderPage.Values[0], PreferencesFile);
  SetIniString('Setup', 'BiosRoot', BiosFolder, PreferencesFile);
  if EmulatorSetupSelected() then
    SetIniString('Setup', 'EmulatorSetup', 'True', PreferencesFile)
  else
  SetIniString('Setup', 'EmulatorSetup', 'False', PreferencesFile);
  if UsagePage.Values[0] then
    SetIniString('Setup', 'PCGames', 'True', PreferencesFile)
  else
    SetIniString('Setup', 'PCGames', 'False', PreferencesFile);
  if UsagePage.Values[1] then
    SetIniString('Setup', 'Apps', 'True', PreferencesFile)
  else
    SetIniString('Setup', 'Apps', 'False', PreferencesFile);
  SetIniString('Setup', 'Consoles', SelectedConsoleList(), PreferencesFile);
end;

function HasWebViewVersion(RootKey: Integer; SubKey: String): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(RootKey, SubKey, 'pv', Version) and
            (Version <> '') and (Version <> '0.0.0.0');
end;

function IsWebView2Installed(): Boolean;
begin
  Result := HasWebViewVersion(HKCU, WebViewClient) or
            HasWebViewVersion(HKLM, WebViewClient) or
            HasWebViewVersion(HKLM32, WebViewClient) or
            HasWebViewVersion(HKLM64, WebViewClient);
end;

// "Start Grevstation when Windows starts" is a per-user Run entry written by the app itself
// (Settings → Power, or first-run setup). Remove it on uninstall so Windows does not try to start
// a program that is gone.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Grevstation');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'Grevstation');
    { The entry name used before the rename to Grevstation. }
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'GrevHome');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'GrevHome');
  end;
end;
