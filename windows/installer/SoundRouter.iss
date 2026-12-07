; Inno Setup script: SoundRouter-Setup.exe
; Installs SoundRouter and, when it is missing, downloads and installs VB-Cable (the virtual microphone) from vb-audio.com.
; Build (CI does this): ISCC /DAppVersion=0.2.0 /DSourceExe=C:\path\SoundRouter.exe SoundRouter.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\..\out\SoundRouter.exe"
#endif
#ifndef OutDir
  #define OutDir "..\..\installer-out"
#endif

; VB-Audio's official package. The hash is checked after the download: if VB-Audio ever replaces the file,
; the download is refused and the installer tells the user to get VB-Cable from the website instead.
#define CableUrl "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip"
#define CableSha256 "bc44e8974191a5a2427d6c979e2dab08dbb09925f3f435dfa2f0ba3e45b6eb90"

[Setup]
AppId={{9CCF035E-D3F0-4EF2-88AF-70057DAB27B0}
AppName=SoundRouter
AppVersion={#AppVersion}
AppPublisher=SoundRouter
AppPublisherURL=https://github.com/mharits-s/SoundRouter
AppSupportURL=https://github.com/mharits-s/SoundRouter/issues
DefaultDirName={autopf}\SoundRouter
DefaultGroupName=SoundRouter
DisableProgramGroupPage=yes
OutputDir={#OutDir}
OutputBaseFilename=SoundRouter-Setup
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
PrivilegesRequired=admin
WizardStyle=modern
UninstallDisplayIcon={app}\SoundRouter.exe
CloseApplications=yes

[Tasks]
Name: "vbcable"; Description: "Install the VB-Cable virtual microphone (needed to use SoundRouter; free, downloaded from vb-audio.com)"; Check: NeedsCable
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\SoundRouter"; Filename: "{app}\SoundRouter.exe"
Name: "{autodesktop}\SoundRouter"; Filename: "{app}\SoundRouter.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\SoundRouter.exe"; Description: "Start SoundRouter"; Flags: nowait postinstall skipifsilent

[Code]
var
  DownloadPage: TDownloadWizardPage;
  CableFetched, CableInstalledNow, CableFailed: Boolean;

// The driver file VB-Cable copies into System32\drivers.
function CableDriverPresent: Boolean;
begin
  Result := FileExists(ExpandConstant('{sys}\drivers\vbaudio_cable64_win10.sys'));
end;

function NeedsCable: Boolean;
begin
  Result := not CableDriverPresent;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;   // a failed VB-Cable download never blocks installing SoundRouter itself
  if (CurPageID = wpReady) and WizardIsTaskSelected('vbcable') then
  begin
    DownloadPage.Clear;
    DownloadPage.Add('{#CableUrl}', 'VBCABLE.zip', '{#CableSha256}');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        CableFetched := True;
      except
        CableFailed := True;
        Log('VB-Cable download failed: ' + GetExceptionMessage);
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Dir, Zip, Ps: String;
  Rc: Integer;
begin
  if (CurStep = ssPostInstall) and CableFetched then
  begin
    Zip := ExpandConstant('{tmp}\VBCABLE.zip');
    Dir := ExpandConstant('{tmp}\vbcable');
    Ps := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
    WizardForm.StatusLabel.Caption := 'Installing VB-Cable virtual audio device...';
    if Exec(Ps, '-NoProfile -ExecutionPolicy Bypass -Command "Expand-Archive -LiteralPath ''' + Zip +
            ''' -DestinationPath ''' + Dir + ''' -Force"', '', SW_HIDE, ewWaitUntilTerminated, Rc) and (Rc = 0) then
    begin
      Exec(Dir + '\VBCABLE_Setup_x64.exe', '-i -h', Dir, SW_SHOWNORMAL, ewWaitUntilTerminated, Rc);
      CableInstalledNow := CableDriverPresent;
    end;
    if not CableInstalledNow then CableFailed := True;
  end;
end;

// VB-Audio recommends a restart after installing the driver.
function NeedRestart: Boolean;
begin
  Result := CableInstalledNow;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and CableFailed then
    WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10#13#10 +
      'VB-Cable could not be installed automatically. SoundRouter needs it: download it from https://vb-audio.com/Cable/ ' +
      'and run VBCABLE_Setup_x64.exe as administrator.';
end;
