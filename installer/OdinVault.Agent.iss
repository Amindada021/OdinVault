#define MyAppName "OdinVault"
#ifndef MyAppVersion
  #define MyAppVersion "0.2.26"
#endif
#define MyAppPublisher "OdinVault"
#define AgentExeName "OdinVault.Agent.exe"
#define ManagerExeName "OdinVault.Manager.exe"
#define ServiceName "OdinVaultAgent"

#ifdef NativeArm64
  #define PackagePrefix "OdinVault-Setup-arm64-v"
  #define TargetArch "arm64"
#else
  #define PackagePrefix "OdinVault-Setup-v"
  #define TargetArch "x64compatible"
  #define PayloadRoot "..\artifacts"
#endif

[Setup]
WizardStyle=modern
DisableWelcomePage=no
DisableReadyPage=no
AppId={{D83DA5AC-3F02-4A75-A2E1-36F7A690E712}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\OdinVault
DefaultGroupName=OdinVault
OutputDir=output
OutputBaseFilename={#PackagePrefix}{#MyAppVersion}
SetupIconFile=..\src\OdinVault.Manager\Assets\OdinVault.ico
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed={#TargetArch}
ArchitecturesInstallIn64BitMode={#TargetArch}
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\Manager\{#ManagerExeName}
UninstallDisplayName=OdinVault
Uninstallable=yes
CreateUninstallRegKey=yes

[Messages]
WelcomeLabel1=راه‌اندازی OdinVault
WelcomeLabel2=این بسته را روی رایانه‌ای نصب کنید که قرار است بکاپ‌ها را مدیریت کند.%n%nسرویس بکاپ حتی وقتی پنجره مدیریت بسته است کار می‌کند. پنجره مدیریت برای انتخاب دیتابیس، زمان‌بندی و بازیابی است.%n%nنصب جداگانه این دو بخش لازم نیست. SQL Server و برنامه اندروید در این بسته نیستند.
ReadyLabel1=پیش از ادامه، پایان بکاپ و بازیابی را بررسی کنید. سرویس متوقف و پورت 5188 در فایروال مجاز می‌شود.
FinishedLabel=برای اتصال به SQL Server و گرفتن اولین بکاپ، پنجره مدیریت را باز کنید. راهنمای راه‌اندازی از تنظیمات هم قابل اجراست.

[Files]
Source: "{#PayloadRoot}\agent\*"; DestDir: "{app}\Agent"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadRoot}\manager\*"; DestDir: "{app}\Manager"; Flags: ignoreversion recursesubdirs createallsubdirs

[Dirs]
Name: "{commonappdata}\OdinVault"
Name: "{commonappdata}\OdinVault\storage"
Name: "{commonappdata}\OdinVault\replicas"

[Icons]
Name: "{group}\OdinVault Manager"; Filename: "{app}\Manager\{#ManagerExeName}"
Name: "{autodesktop}\OdinVault Manager"; Filename: "{app}\Manager\{#ManagerExeName}"; Tasks: desktopicon
Name: "{group}\Uninstall OdinVault"; Filename: "{uninstallexe}"

[Tasks]
Name: "desktopicon"; Description: "ایجاد میانبر OdinVault Manager روی Desktop"; GroupDescription: "میانبرها:"; Flags: unchecked

[Run]
Filename: "{sys}\sc.exe"; Parameters: "create {#ServiceName} binPath= ""{app}\Agent\{#AgentExeName}"" start= auto DisplayName= ""OdinVault Agent"""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "description {#ServiceName} ""OdinVault database backup and replication agent"""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure {#ServiceName} reset= 86400 actions= restart/5000/restart/30000/restart/60000"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failureflag {#ServiceName} 1"; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""OdinVault Agent"" dir=in action=allow protocol=TCP localport=5188"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start {#ServiceName}"; Flags: runhidden waituntilterminated
Filename: "{app}\Manager\{#ManagerExeName}"; Description: "باز کردن مدیریت و بررسی راه‌اندازی"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\sc.exe"; Parameters: "config {#ServiceName} start= disabled"; Flags: runhidden waituntilterminated skipifdoesntexist
Filename: "{sys}\sc.exe"; Parameters: "stop {#ServiceName}"; Flags: runhidden waituntilterminated skipifdoesntexist
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AgentExeName}"; Flags: runhidden waituntilterminated skipifdoesntexist
Filename: "{sys}\sc.exe"; Parameters: "delete {#ServiceName}"; Flags: runhidden waituntilterminated skipifdoesntexist
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""OdinVault Agent"""; Flags: runhidden waituntilterminated

[Code]

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\sc.exe'), 'config {#ServiceName} start= disabled', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AgentExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\sc.exe'), 'delete {#ServiceName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1000);
end;
