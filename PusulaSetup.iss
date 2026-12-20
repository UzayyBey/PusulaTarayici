[Setup]
AppName=Pusula Tarayıcı
AppVersion=1.0.1
AppPublisher=Pusula
DefaultDirName={autopf}\Pusula Tarayıcı
DefaultGroupName=Pusula Tarayıcı
UninstallDisplayIcon={app}\Pusula.exe
SetupIconFile=pusula.ico
OutputDir=Release
OutputBaseFilename=Pusula_Kurulum_v1.0.1
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstüne kısayol oluştur"; GroupDescription: "Ek Kısayollar:"

[Files]
Source: "Release\App\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Pusula Tarayıcı"; Filename: "{app}\Pusula.exe"
Name: "{autodesktop}\Pusula Tarayıcı"; Filename: "{app}\Pusula.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Pusula.exe"; Description: "Pusula Tarayıcı'yı şimdi başlat"; Flags: nowait postinstall skipifsilent

