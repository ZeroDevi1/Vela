; Vela for Windows Inno Setup 安装程序脚本（生成 Vela-{version}-win-x64-Setup.exe）
; 默认按当前用户安装到 %LocalAppData%\Programs\Vela（免 UAC 提权），安装时也允许切换为所有用户。

#ifndef AppVersion
  #define AppVersion "1.3.44"
#endif

#ifndef AppPublishDir
  #define AppPublishDir "..\artifacts\Vela-win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "bin\Release"
#endif

[Setup]
AppId={{8C73F9C2-4D9E-4F31-9B10-7A82F05E3E21}
AppName=Vela
AppVersion={#AppVersion}
AppVerName=Vela {#AppVersion}
AppPublisher=ZeroDevi1
AppPublisherURL=https://github.com/ZeroDevi1/Vela
AppSupportURL=https://github.com/ZeroDevi1/Vela/issues
AppUpdatesURL=https://github.com/ZeroDevi1/Vela/releases
DefaultDirName={autopf}\Vela
DefaultGroupName=Vela
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=Vela-{#AppVersion}-win-x64-Setup
SetupIconFile=..\src\Vela.App\Assets\vela-app.ico
UninstallDisplayIcon={app}\Vela.App.exe
UninstallDisplayName=Vela
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
MinVersion=10.0.19041

[Languages]
Name: "default"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut / 创建桌面快捷方式"; GroupDescription: "Additional shortcuts / 附加快捷方式:"

[Files]
Source: "{#AppPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Vela"; Filename: "{app}\Vela.App.exe"; IconFilename: "{app}\Assets\vela-app.ico"
Name: "{autodesktop}\Vela"; Filename: "{app}\Vela.App.exe"; IconFilename: "{app}\Assets\vela-app.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\Vela.App.exe"; Description: "Launch Vela / 立即启动 Vela"; Flags: nowait postinstall skipifsilent
