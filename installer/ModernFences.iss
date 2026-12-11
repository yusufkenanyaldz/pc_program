; Modern Fences kurulum sihirbazi (Inno Setup 6)
; Derleme: ISCC.exe installer\ModernFences.iss
; Onkosul: depo kokunde "publish" klasoru (dotnet publish ciktisi)

#define AppName    "Modern Fences"
#define AppVersion "1.4.2"
#define AppExe     "ModernFences.exe"
#define AppPub     "Modern Fences"

[Setup]
AppId={{7C4E1B20-5A93-4C6F-9E18-2D7B6A0F3C41}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPub}
DefaultDirName={autopf}\Modern Fences
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Yonetici gerektirmeden kurulabilsin: uygulama zaten yonetici olarak
; calismamali (Explorer'dan surukle-birak UIPI yuzunden engellenir).
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
OutputDir=Output
OutputBaseFilename=ModernFences-Setup-x64
SetupIconFile=..\ModernFences\app.ico
UninstallDisplayIcon={app}\{#AppExe}
; Uygulama calisiyorsa kurulum once kapatilmasini ister
AppMutex=ModernFences.SingleInstance

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup";     Description: "Windows açılışında başlat"; GroupDescription: "Ek seçenekler:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}";        Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}";  Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; \
  ValueType: string; ValueName: "ModernFences"; ValueData: """{app}\{#AppExe}"""; \
  Flags: uninsdeletevalue; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; \
  Flags: nowait postinstall skipifsilent

[Code]
// Kaldirirken kullanici verisi SILINMEZ; citlerdeki dosyalar orada durur.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{userappdata}\ModernFences');
    if DirExists(DataDir) then
      MsgBox('Modern Fences kaldırıldı.' + #13#10 + #13#10 +
             'Çitlerin içindeki dosyalarınız silinmedi, hâlâ burada:' + #13#10 +
             DataDir + #13#10 + #13#10 +
             'Dosyalarınızı oradan alabilirsiniz; klasörü siz silmedikçe durur.',
             mbInformation, MB_OK);
  end;
end;
