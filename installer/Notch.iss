; Installer Notch (Inno Setup 6) — dibuat otomatis oleh GitHub Actions
#ifndef MyAppVersion
  #define MyAppVersion "1.8.0"
#endif

[Setup]
AppId={{8E3C2D41-6B7A-4F1E-9C55-2A7D0B9E4F11}
AppName=Notch
AppVersion={#MyAppVersion}
AppVerName=Notch {#MyAppVersion}
AppPublisher=Yudha Prastyo
AppCopyright=©2026 Yudha Prastyo
DefaultDirName={localappdata}\Programs\Notch
DefaultGroupName=Notch
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
OutputDir=..\out
OutputBaseFilename=Notch-Setup-{#MyAppVersion}
SetupIconFile=..\NotchApp\notch.ico
UninstallDisplayIcon={app}\Notch.exe
UninstallDisplayName=Notch
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
AppMutex=NotchApp_YudhaPrastyo_SingleInstance
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "autostart"; Description: "Jalankan Notch otomatis saat Windows mulai"
Name: "desktopicon"; Description: "Buat ikon di Desktop"; Flags: unchecked

[Files]
Source: "..\out\Notch.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Notch"; Filename: "{app}\Notch.exe"
Name: "{autodesktop}\Notch"; Filename: "{app}\Notch.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Notch"; ValueData: """{app}\Notch.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Notch.exe"; Description: "Jalankan Notch sekarang"; Flags: nowait postinstall skipifsilent
; Update otomatis (mode diam): buka Notch lagi setelah selesai
Filename: "{app}\Notch.exe"; Flags: nowait runasoriginaluser; Check: WizardSilent

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""Notch (admin)"" /F"; Flags: runhidden; RunOnceId: "DelNotchTask"
