#define MyAppName "OdinVault"
#ifndef MyAppVersion
  #define MyAppVersion "0.2.31"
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
ReadyLabel1=پیش از ادامه، پایان بکاپ و بازیابی را بررسی کنید. در ارتقا سرویس موقتاً متوقف می‌شود. نصب جدید دسترسی ورودی پورت 5188 را برای شبکه خصوصی و دامنه فعال می‌کند.
FinishedLabel=برای اتصال به SQL Server و گرفتن اولین بکاپ، پنجره مدیریت را باز کنید. راهنمای راه‌اندازی از تنظیمات هم قابل اجراست.

[Files]
Source: "{#PayloadRoot}\agent\appsettings.json"; DestDir: "{app}\Agent"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#PayloadRoot}\agent\*"; Excludes: "appsettings*.json,*.db,*.db-wal,*.db-shm,*.bak,agent-api-key.txt"; DestDir: "{app}\Agent"; Flags: ignoreversion recursesubdirs createallsubdirs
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
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""OdinVault Agent"" dir=in action=allow protocol=TCP localport=5188 profile=private,domain"; Flags: runhidden waituntilterminated; Check: FreshService
Filename: "{app}\Manager\{#ManagerExeName}"; Description: "باز کردن مدیریت و بررسی راه‌اندازی"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\sc.exe"; Parameters: "delete {#ServiceName}"; Flags: runhidden waituntilterminated skipifdoesntexist
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""OdinVault Agent"""; Flags: runhidden waituntilterminated skipifdoesntexist

[Code]
var
  ExistingService, RestartNeeded, InstallFinished: Boolean;

function FreshService: Boolean;
begin
  Result := not ExistingService;
end;

function ServiceCommand(Args: String; var Code: Integer): Boolean;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), Args, '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function StopAgent(var WasRunning: Boolean): Boolean;
var
  I, Code: Integer;
begin
  Result := False;
  for I := 1 to 120 do begin
    if not ServiceCommand('stop {#ServiceName}', Code) then Exit;
    if (Code = 1062) or (Code = 1060) then begin
      Result := True;
      Exit;
    end;
    if Code = 0 then WasRunning := True
    else if Code <> 1061 then Exit;
    Sleep(500);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Image: String;
begin
  Result := '';
  ExistingService := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\{#ServiceName}');
  if not ExistingService then Exit;
  if not RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\{#ServiceName}', 'ImagePath', Image) then begin
    Result := 'Cannot read the existing OdinVault service path.';
    Exit;
  end;
  if CompareText(RemoveQuotes(Image), ExpandConstant('{app}\Agent\{#AgentExeName}')) <> 0 then begin
    Result := 'The existing service uses another path or custom arguments. Select its original installation directory or review its configuration.';
    Exit;
  end;
  if not StopAgent(RestartNeeded) then
    Result := 'OdinVault Agent did not stop safely. Check active jobs and Services before retrying.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Args, Command: String;
begin
  if CurStep <> ssPostInstall then Exit;
  if ExistingService then Command := 'config' else Command := 'create';
  Args := Command + ' {#ServiceName} binPath= "\"' + ExpandConstant('{app}\Agent\{#AgentExeName}') + '\""';
  if not ExistingService then Args := Args + ' start= auto DisplayName= "OdinVault Agent"';
  if not ServiceCommand(Args, Code) or (Code <> 0) then
    RaiseException('Could not register OdinVault Agent. Check Windows Services. Code ' + IntToStr(Code));
  if not ExistingService then begin
    ServiceCommand('description {#ServiceName} "OdinVault database backup and replication agent"', Code);
    ServiceCommand('failure {#ServiceName} reset= 86400 actions= restart/5000/restart/30000/restart/60000', Code);
    ServiceCommand('failureflag {#ServiceName} 1', Code);
  end;
  if RestartNeeded or not ExistingService then begin
    if not ServiceCommand('start {#ServiceName}', Code) or ((Code <> 0) and (Code <> 1056)) then
      SuppressibleMsgBox('OdinVault Agent could not start. Open the setup wizard to check the service.', mbError, MB_OK, IDOK);
  end;
  InstallFinished := True;
end;

procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if RestartNeeded and not InstallFinished then ServiceCommand('start {#ServiceName}', Code);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  WasRunning: Boolean;
begin
  if CurUninstallStep = usUninstall then begin
    WasRunning := False;
    if not StopAgent(WasRunning) then
      RaiseException('Stop OdinVault Agent in Windows Services before uninstalling.');
  end;
end;
