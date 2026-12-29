; Defilade Mod Manager — Inno Setup 安装脚本
; 全部界面文案默认简体中文（支持免管理员权限用户级安装与覆盖升级）

#ifndef AppVersion
  #define AppVersion "0.3.0"
#endif
#ifndef SourceDir
  #define SourceDir "publish\self-contained"
#endif
#ifndef OutputDir
  #define OutputDir "publish\out"
#endif
#ifndef OutputBaseFilename
  #define OutputBaseFilename "DefiladeModManager-Setup"
#endif
#ifndef VariantSuffix
  #define VariantSuffix ""
#endif

[Setup]
AppId={{B3B8D172-7C8F-4A2E-9F6A-3D4F8E9B21A7}
AppName=Defilade Mod Manager
AppVersion={#AppVersion}
AppVerName=Defilade Mod Manager {#AppVersion}{#VariantSuffix}
AppPublisher=Defilade Mod Manager
AppPublisherURL=https://github.com/Polaris-Ye/DefiladeModManager
AppSupportURL=https://github.com/Polaris-Ye/DefiladeModManager/issues
AppUpdatesURL=https://github.com/Polaris-Ye/DefiladeModManager/releases
DefaultDirName={autopf}\Defilade Mod Manager
DefaultGroupName=Defilade Mod Manager
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseFilename}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
SetupIconFile=
UninstallDisplayName=Defilade Mod Manager
DisableProgramGroupPage=auto

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Defilade Mod Manager"; Filename: "{app}\DefiladeModManager.exe"; WorkingDir: "{app}"
Name: "{group}\卸载 Defilade Mod Manager"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Defilade Mod Manager"; Filename: "{app}\DefiladeModManager.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\DefiladeModManager.exe"; Description: "{cm:LaunchProgram,Defilade Mod Manager}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
