; Builds dist\NEXUS-Setup.exe. Called by build\build.ps1, which passes Version and Source.
#ifndef Version
  #define Version "1.1.0"
#endif
#ifndef FileVersion
  #define FileVersion Version
#endif
#ifndef Source
  #define Source "..\.artifacts\publish"
#endif

[Setup]
AppId={{8B1C6B5E-6A0D-4E57-9C1F-2F1B7C0E9A11}
AppName=NEXUS
AppVersion={#Version}
AppVerName=NEXUS {#Version}
AppPublisher=NEXUS
VersionInfoVersion={#FileVersion}
DefaultDirName={autopf}\NEXUS
DefaultGroupName=NEXUS
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
PrivilegesRequired=admin
OutputDir=..\dist
OutputBaseFilename=NEXUS-Setup
#ifdef Sign
SignTool=nexus
SignedUninstaller=yes
#endif
SetupIconFile=..\src\Nexus.App\Assets\nexus.ico
UninstallDisplayIcon={app}\Nexus.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
SetupLogging=yes
ShowLanguageDialog=auto

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[CustomMessages]
en.Components=Network components:
ar.Components=مكونات الشبكة:
en.Driver=Allow NEXUS to install the signed WireGuard and Wintun network drivers when a tunnel starts (optional)
ar.Driver=السماح لـ NEXUS بتثبيت تعريفات الشبكة الموقّعة WireGuard وWintun عند تشغيل نفق (اختياري)
en.Startup=Start NEXUS with Windows (in the tray)
ar.Startup=تشغيل NEXUS مع Windows (بجوار الساعة)
en.ServiceFailed=The NEXUS service could not be started (code %1). Monitoring will not work until it runs. Details: C:\ProgramData\NEXUS\logs
ar.ServiceFailed=تعذّر تشغيل خدمة NEXUS (رمز %1). لن تعمل المراقبة حتى تعمل الخدمة. التفاصيل: C:\ProgramData\NEXUS\logs
en.Folder=Choose a folder inside “Program Files”. NEXUS runs with system rights, so its files must be in a place that only administrators can change.
ar.Folder=اختر مجلدًا داخل «Program Files». يعمل NEXUS بصلاحيات النظام، لذلك يجب أن تكون ملفاته في مكان لا يغيّره إلا المسؤول.
en.Info=NEXUS installs a Windows service that runs with system rights. It watches network connections, and changes network settings only when you turn on a feature.%n%nIt does not decrypt HTTPS, install certificates, or send usage data.%n%nUninstalling restores your original network settings.
ar.Info=يثبّت NEXUS خدمة Windows تعمل بصلاحيات النظام. تراقب الخدمة اتصالات الشبكة، ولا تغيّر إعدادات الشبكة إلا عند تشغيلك لميزة.%n%nلا يفك تشفير HTTPS ولا يثبّت شهادات ولا يرسل بيانات استخدام.%n%nإلغاء التثبيت يستعيد إعدادات الشبكة الأصلية.
en.InfoTitle=What will be installed
ar.InfoTitle=ما الذي سيُثبَّت
en.DeleteData=Also delete NEXUS settings, tunnel profiles and history?
ar.DeleteData=هل تريد أيضًا حذف إعدادات NEXUS وملفات الأنفاق والسجل؟

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "{cm:Startup}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "driver"; Description: "{cm:Driver}"; GroupDescription: "{cm:Components}"; Flags: unchecked

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\NEXUS"; Filename: "{app}\Nexus.exe"
Name: "{autodesktop}\NEXUS"; Filename: "{app}\Nexus.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Nexus.exe"; Parameters: "--startup on"; Tasks: startup; Flags: runasoriginaluser runhidden waituntilterminated; StatusMsg: "NEXUS"
Filename: "{app}\Nexus.exe"; Description: "{cm:LaunchProgram,NEXUS}"; Flags: runasoriginaluser nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Nexus.exe"; Parameters: "--exit"; RunOnceId: "exit"; Flags: runhidden
Filename: "{app}\Nexus.exe"; Parameters: "--startup off"; RunOnceId: "startup"; Flags: runhidden
; Stops and removes the service, restores the network configuration and removes the drivers.
Filename: "{app}\Nexus.Service.exe"; Parameters: "--uninstall"; RunOnceId: "service"; Flags: runhidden

[Code]
procedure InitializeWizard;
begin
  CreateOutputMsgPage(wpWelcome, CustomMessage('InfoTitle'), 'NEXUS', CustomMessage('Info'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  // Windows runs the service from this folder with full rights, so only administrators may change its files.
  if Pos(Lowercase(ExpandConstant('{autopf}\')), Lowercase(ExpandConstant('{app}\'))) <> 1 then begin
    Result := CustomMessage('Folder');
    exit;
  end;
  // Upgrade: the old service puts the network back before its files are replaced.
  if FileExists(ExpandConstant('{app}\Nexus.exe')) then
    Exec(ExpandConstant('{app}\Nexus.exe'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if FileExists(ExpandConstant('{app}\Nexus.Service.exe')) then
    Exec(ExpandConstant('{app}\Nexus.Service.exe'), '--stop', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var Code: Integer; Args: String;
begin
  if CurStep <> ssPostInstall then exit;
  Args := '--install';
  if WizardIsTaskSelected('driver') then Args := Args + ' --consent-driver';
  if not Exec(ExpandConstant('{app}\Nexus.Service.exe'), Args, '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox(FmtMessage(CustomMessage('ServiceFailed'), [IntToStr(Code)]), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step <> usPostUninstall then exit;
  // Silent uninstall keeps the data unless /DELETEDATA is given.
  if (Pos('/DELETEDATA', Uppercase(GetCmdTail)) > 0) or (not UninstallSilent and (MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES)) then
  begin
    DelTree(ExpandConstant('{commonappdata}\NEXUS'), True, True, True);
    DelTree(ExpandConstant('{localappdata}\NEXUS'), True, True, True);
  end;
end;
