; NG_bear Inno Setup 安装脚本
;
; 资源说明（占位，待替换）：
;   assets\installer_icon.ico / wizard_large.bmp / wizard_small.bmp 是按 NG_bear
;   配色（深色底 + 青色 NG 字 + 棕色熊耳）生成的临时占位图，尚未接入正式品牌素材。
;   替换时保持文件名和尺寸即可：图标任意多尺寸 ICO；向导大图 164×314 24bpp BMP；
;   向导小图 55×55 24bpp BMP。
;
; 版本号由发布脚本通过 /DMyAppVersion=0.1.0 传入，默认值与 NG_bear.csproj 的 <Version> 一致。
; 安装程序不要求管理员权限（当前用户安装）；NG_bear.exe 默认也以普通权限启动，
; 只有使用插件时程序才会提示以管理员身份重新启动。

#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif

#define MyAppName "NG_bear"
#define MyAppPublisher "NG_bear"
#define MyAppExeName "NG_bear.exe"
#define MyAppUrl "https://github.com/weimacro/NG_bear"

[Setup]
AppId={{7C3E1D8A-6F2B-4B5E-9C1D-2A8F4B7E3C91}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}
AppUpdatesURL={#MyAppUrl}
DefaultDirName={localappdata}\Programs\NG_bear
DefaultGroupName=NG_bear
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
UsePreviousAppDir=yes
WizardStyle=modern
SetupWindowTitle={#MyAppName} 安装程序
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\release
OutputBaseFilename=NG_bear_Setup_v{#MyAppVersion}_x64
SetupIconFile=assets\installer_icon.ico
WizardImageFile=assets\wizard_large.bmp
WizardSmallImageFile=assets\wizard_small.bmp
WizardImageStretch=no
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
VersionInfoVersion={#MyAppVersion}
VersionInfoDescription=NG_bear 安装程序
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; 只从 Release Self-contained Publish 目录打包，禁止从 bin/Debug 或源码目录读取。
Source: "..\artifacts\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\NG_bear"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 NG_bear"; Filename: "{uninstallexe}"
Name: "{autodesktop}\NG_bear"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,NG_bear}"; Flags: nowait postinstall skipifsilent

[Code]
// 向导文案与字体：适配 NG_bear 的中文界面
procedure InitializeWizard();
var
  UiFont: TFont;
begin
  UiFont := TFont.Create;
  try
    UiFont.Name := 'Microsoft YaHei UI';
    UiFont.Size := 9;
    WizardForm.WelcomeLabel1.Font.Assign(UiFont);
    WizardForm.WelcomeLabel2.Font.Assign(UiFont);
    WizardForm.FinishedLabel.Font.Assign(UiFont);
  finally
    UiFont.Free;
  end;

  WizardForm.WelcomeLabel1.Caption := '欢迎安装 NG_bear';
  WizardForm.WelcomeLabel2.Caption :=
    'NG_bear 是奶块助手，提供账号管理、地图标点、多开控制、HUD 与自动钓鱼。' + #13#10#13#10 +
    '本程序将以当前用户身份安装到本地目录，不会修改系统全局设置。' + #13#10 +
    '点击「下一步」继续。';

  WizardForm.FinishedLabel.Caption :=
    'NG_bear 已安装完成。' + #13#10#13#10 +
    '直接启动即可使用；使用插件时程序会提示以管理员身份重新启动。' + #13#10 +
    '卸载时不会删除 %AppData%\NG_bear 下的账号与标点数据。';
end;

// 初次安装前检测 VC++ 运行库：PaddleInference 依赖 msvcp140 / vcruntime140。
// Windows 10/11 通常已随系统组件安装；缺失时给出明确引导，而不是让程序启动后报缺 DLL。
function InitializeSetup(): Boolean;
var
  MissingVc: Boolean;
begin
  Result := True;
  MissingVc := (not FileExists(ExpandConstant('{sys}\vcruntime140.dll')))
    or (not FileExists(ExpandConstant('{sys}\vcruntime140_1.dll')));

  if MissingVc then
  begin
    if MsgBox('未检测到 Microsoft Visual C++ 2015-2022 运行库（x64）。' + #13#10 +
      'PaddleOCR 依赖该运行库，缺失时程序启动会报 DLL 缺失。' + #13#10#13#10 +
      '请先安装 vc_redist.x64.exe（https://aka.ms/vs/17/release/vc_redist.x64.exe）。' + #13#10 +
      '是否仍要继续安装 NG_bear？', mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
  end;
end;
