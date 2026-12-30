; 安装包。由 release.ps1 调用：ISCC /DVersion=1.2.3 /DSource=exe路径 /DOut=输出目录
; 装在当前用户目录下，不要管理员权限，程序自带的更新才能替换自己。

[Setup]
AppId={{7B0E6A52-3C1D-4F7E-9A35-5D2C8E41B960}
AppName=Mousey
AppVersion={#Version}
AppVerName=Mousey {#Version}
AppPublisher=Saisaki
AppPublisherURL=https://github.com/SodaSolas/mousey
VersionInfoVersion={#Version}
DefaultDirName={localappdata}\Programs\Mousey
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
MinVersion=10.0
DisableProgramGroupPage=yes
DisableReadyPage=yes
CloseApplications=no
UninstallDisplayIcon={app}\Mousey.exe
WizardStyle=modern
Compression=lzma2
OutputDir={#Out}
OutputBaseFilename=Mousey-Setup
#ifdef Sign
SignTool=saisaki
#endif

[Languages]
Name: zh; MessagesFile: compiler:Default.isl

[LangOptions]
LanguageName=简体中文
LanguageID=$0804
DialogFontName=Microsoft YaHei UI

[Tasks]
Name: autostart; Description: "开机时自动启动"

[Files]
Source: "{#Source}"; DestDir: "{app}"; DestName: "Mousey.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Mousey"; Filename: "{app}\Mousey.exe"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Mousey"; ValueData: """{app}\Mousey.exe"" --autostart"; Tasks: autostart

[Run]
Filename: "{app}\Mousey.exe"; Description: "现在打开 Mousey"; Flags: nowait postinstall

[UninstallDelete]
Type: files; Name: "{app}\Mousey.exe.old"
Type: files; Name: "{app}\Mousey.exe.new"

[Code]
const RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

// 没有主窗口，系统的「请关闭程序」管不到它，直接结束。它不存任何数据，结束了不丢东西
procedure StopMousey;
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Mousey.exe /IM Mousey-win-x64.exe /IM Mousey-win-x64-net10.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

// 省掉了「准备安装」那一页，点下去就开始装，按钮得说清楚
procedure CurPageChanged(Page: Integer);
begin
  if Page = wpSelectTasks then WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopMousey;
  Result := '';
end;

// 没勾开机启动就把原来的也关掉，不然以前那个旧程序开机还会自己起来
procedure CurStepChanged(Step: TSetupStep);
begin
  if (Step = ssPostInstall) and not WizardIsTaskSelected('autostart') then
    RegDeleteValue(HKCU, RunKey, 'Mousey');
end;

// 开机启动也可能是在程序的右键菜单里打开的，所以不管安装时勾没勾，指向这里的都删掉
procedure CurUninstallStepChanged(Step: TUninstallStep);
var Value: String;
begin
  if Step <> usUninstall then exit;
  StopMousey;
  if RegQueryStringValue(HKCU, RunKey, 'Mousey', Value) and (Pos(Lowercase(ExpandConstant('"{app}\')), Lowercase(Value)) = 1) then
    RegDeleteValue(HKCU, RunKey, 'Mousey');
end;

[Messages]
SetupAppTitle=安装
SetupWindowTitle=安装 %1
UninstallAppTitle=卸载
UninstallAppFullTitle=卸载 %1
ExitSetupTitle=退出安装
ExitSetupMessage=还没有装完，现在退出的话 Mousey 不会被安装。%n%n要退出吗？
ButtonBack=< 上一步(&B)
ButtonNext=下一步(&N) >
ButtonInstall=安装(&I)
ButtonCancel=取消
ButtonYes=是(&Y)
ButtonNo=否(&N)
ButtonFinish=完成(&F)
ButtonBrowse=浏览(&B)...
ButtonWizardBrowse=浏览(&R)...
ButtonNewFolder=新建文件夹(&M)
ClickNext=
BrowseDialogTitle=选择文件夹
BrowseDialogLabel=选一个文件夹，然后点「确定」。
WizardSelectDir=装在哪里
SelectDirDesc=Mousey 要装到哪个文件夹？
SelectDirLabel3=Mousey 会装到下面这个文件夹。
SelectDirBrowseLabel=一般不用改，点「下一步」就行。想换地方就点「浏览」。
DiskSpaceMBLabel=至少需要 [mb] MB 空间。
DirExistsTitle=文件夹已存在
DirExists=这个文件夹已经存在：%n%n%1%n%n还是装在这里吗？
WizardSelectTasks=附加选项
SelectTasksDesc=还要做些什么？
SelectTasksLabel2=勾选需要的，然后点「安装」。
WizardPreparing=正在准备
PreparingDesc=正在准备安装 Mousey。
WizardInstalling=正在安装
InstallingLabel=正在安装 Mousey，请稍等。
StatusCreateDirs=正在创建文件夹...
StatusExtractFiles=正在解压文件...
StatusCreateIcons=正在创建快捷方式...
StatusCreateRegistryEntries=正在写入设置...
StatusSavingUninstall=正在保存卸载信息...
StatusRunProgram=正在收尾...
StatusRollback=正在撤销更改...
FinishedHeadingLabel=装好了
FinishedLabelNoIcons=Mousey 没有窗口，它待在任务栏的托盘旁边，显示无线设备的电量。
FinishedLabel=Mousey 没有窗口，它待在任务栏的托盘旁边，显示无线设备的电量。%n%n看不到的话，点一下托盘的「^」找它的图标。
ClickFinish=点「完成」退出安装。
SetupAborted=安装没有完成。%n%n解决问题后请重新运行安装包。
ConfirmUninstall=确定要卸载 %1 吗？
WizardUninstalling=正在卸载
StatusUninstalling=正在卸载 %1...
UninstallStatusLabel=正在卸载 %1，请稍等。
UninstalledAll=%1 已经卸载干净。
UninstalledMost=%1 已卸载，有些文件没能删掉，可以手动删除。
