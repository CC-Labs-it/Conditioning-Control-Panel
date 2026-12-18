; Conditioning Control Panel PREVIEW - Inno Setup script for the Avalonia head installed BESIDE the WPF app.
;
; Owner call (2026-11-26, Linux parity plan): the Windows preview never upgrades, closes, uninstalls or edits the
; WPF install. Everything that names the install is its own: AppId, folder, Start menu and uninstall name, registry
; key, exe (CCP.Avalonia.exe, never ConditioningControlPanel.exe), single-instance mutex and Setup file name. No
; file associations (they would repoint WPF's CCPanel.* ProgIDs) and no self-update (the release feed's Setup is WPF's).
; The app knows it is the preview by ccp-preview.ini beside the exe (CCP.Core/PreviewProfile.cs): it keeps its data
; in %LOCALAPPDATA%\ConditioningControlPanelPreview and copies the WPF profile there once, on its first start.
;
; installer-avalonia.iss stays the in-place upgrade for the v8 cutover; this file is only the side-by-side preview.
;
; Build: dotnet publish CCP.Avalonia/CCP.Avalonia.csproj -c Release -p:PublishProfile=win-x64 (.NET 10 SDK), stage the
; publish to a short path, then ISCC /DPublishDir=<stage> installer-preview.iss (a release cut adds /DSignRelease and
; /Sccpsign=..., see handoff-1207/linux-candidate/CUT.md).

#define MyAppName "Conditioning Control Panel Preview"
#define MyAppVersion "7.4.10"
#define MyAppPreviewBuild "1220"
#define MyAppPublisher "CodeBambi"
#define MyAppURL "https://github.com/CC-Labs-it/Conditioning-Control-Panel"
#define MyAppExeName "CCP.Avalonia.exe"
; SingleInstance.MutexName + SingleInstance.PreviewSuffix (CCP.Avalonia/Platform/SingleInstance.cs).
#define MyAppMutex "ConditioningControlPanel_SingleInstance_Mutex_Preview"
#define WpfExeName "ConditioningControlPanel.exe"
#define PreviewMarker "ccp-preview.ini"
#define PreviewDataFolder "ConditioningControlPanelPreview"

#ifndef PublishDir
  #define PublishDir "CCP.Avalonia\bin\publish\win-x64"
#endif

[Setup]
; Never WPF's {A7B9C3D1-...}: a shared AppId would make this an upgrade of the WPF install.
AppId={{976F1EAC-905E-4FC6-8739-178C80F75054}
AppName={#MyAppName}
AppVersion={#MyAppVersion}.{#MyAppPreviewBuild}
AppVerName={#MyAppName} {#MyAppVersion} (preview {#MyAppPreviewBuild})
VersionInfoVersion={#MyAppVersion}.{#MyAppPreviewBuild}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableDirPage=no
DirExistsWarning=auto
UsePreviousAppDir=yes
UsePreviousPrivileges=yes
OutputDir=.\installer-output
OutputBaseFilename=ConditioningControlPanel-Preview-{#MyAppVersion}-{#MyAppPreviewBuild}-Setup
SetupIconFile=Assets\app.ico

; Code signing, as installer.iss (ccp-bugs #1714): a release cut passes /DSignRelease and defines the "ccpsign" Sign Tool.
#ifdef SignRelease
SignTool=ccpsign
SignedUninstaller=yes
#endif

; Speech model (AGENTS.md SPEECH MODEL): a release cut refuses to compile without it in the publish.
#define VoskModelProbe AddBackslash(PublishDir) + "Resources\Models\vosk\vosk-model-small-en-us-0.15\am\final.mdl"
#ifdef SignRelease
  #if !FileExists(VoskModelProbe) && !FileExists(AddBackslash(SourcePath) + VoskModelProbe)
    #error Release cut without the Vosk model: copy vosk-model-small-en-us-0.15 into Assets\Models\vosk and publish again
  #endif
#endif

Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
WizardStyle=modern
WizardSizePercent=120
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
; Only the preview's own mutex: Setup never waits on, closes or restarts the WPF app.
AppMutex={#MyAppMutex}
CloseApplications=yes
RestartApplications=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
AllowNoIcons=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This installs [name/ver] beside your Conditioning Control Panel. The app you have now stays installed and keeps working.%n%nOn its first start the preview copies your settings and progress into its own folder, so nothing it does reaches the original. Websites opened inside the preview ask you to sign in again.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "redist\VC_redist.x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: VCRedistNeeded
Source: "redist\MicrosoftEdgeWebview2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: WebView2RuntimeNeeded
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,cs\*,de\*,es\*,fr\*,it\*,ja\*,ko\*,pl\*,pt-BR\*,ru\*,tr\*,zh-Hans\*,zh-Hant\*"

[INI]
; The marker PreviewProfile looks for beside the exe. Removed on uninstall.
Filename: "{app}\{#PreviewMarker}"; Section: "preview"; Key: "build"; String: "{#MyAppVersion}.{#MyAppPreviewBuild}"; Flags: uninsdeletesection

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\{#MyAppPublisher}\{#MyAppName}"; ValueType: string; ValueName: "InstallPath"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\{#MyAppPublisher}\{#MyAppName}"; ValueType: string; ValueName: "Version"; ValueData: "{#MyAppVersion}.{#MyAppPreviewBuild}"; Flags: uninsdeletekey

[Run]
Filename: "{tmp}\VC_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installing Microsoft Visual C++ Runtime (required for webcam features)..."; Check: VCRedistNeeded
Filename: "{tmp}\MicrosoftEdgeWebview2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 Runtime (required for video and web features)..."; Check: WebView2RuntimeNeeded
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\{#MyAppExeName}.WebView2"
Type: filesandordirs; Name: "{app}\logs"

[Code]
// WPF's helpers, verbatim. Only VCRedistNeeded and WebView2RuntimeNeeded are called here; the Velopack and
// assets-page helpers in the same excerpt are never called by this script.
#include "installer-avalonia-code-1.iss"

// Never over the WPF app: a folder that holds its exe is refused, in the wizard and in a silent /DIR= install.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\{#WpfExeName}')) then
    Result := 'This folder holds the Conditioning Control Panel app (' + ExpandConstant('{app}') + '). ' +
              'The preview installs beside it, never over it: go back and pick another folder.';
end;

// Offer to remove the preview's own data folder only. The WPF folder is never named here.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  PreviewData: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    PreviewData := ExpandConstant('{localappdata}\{#PreviewDataFolder}');
    if DirExists(PreviewData) then
      if SuppressibleMsgBox('Remove the preview''s own data (its copy of your settings, progress and logs)?' + #13#10 + #13#10 +
                'Location: ' + PreviewData + #13#10 + #13#10 +
                'Your Conditioning Control Panel data is a separate folder and stays as it is.',
                mbConfirmation, MB_YESNO, IDNO) = IDYES then
        DelTree(PreviewData, True, True, True);
  end;
end;
