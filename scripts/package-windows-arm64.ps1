# Optional manual packaging only. Does not install, publish a release or change x64 artifacts.
param([string]$Compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe")
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$payload = Join-Path $root ("artifacts\arm64-" + [guid]::NewGuid().ToString('N'))
if (!(Test-Path -LiteralPath $Compiler -PathType Leaf)) { throw "Inno Setup compiler not found." }

function Assert-Arm64Image([string]$Path) {
    $reader = [System.IO.BinaryReader]::new([System.IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw "Missing MZ header in $Path" }
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0xAA64) {
            throw "Expected an ARM64 PE file at $Path"
        }
    } finally { $reader.Dispose() }
}

foreach ($component in 'Agent', 'Manager') {
    $project = Join-Path $root "src\OdinVault.$component\OdinVault.$component.csproj"
    $folder = Join-Path $payload $component
    & dotnet publish $project -c Release -r win-arm64 --self-contained true -o $folder
    if ($LASTEXITCODE -ne 0) { throw "Publishing $component failed." }
    Assert-Arm64Image (Join-Path $folder "OdinVault.$component.exe")
    Assert-Arm64Image (Join-Path $folder 'coreclr.dll')
}
foreach ($library in 'e_sqlite3.dll', 'Microsoft.Data.SqlClient.SNI.dll') {
    Assert-Arm64Image (Join-Path $payload "Agent\$library")
}

[xml]$manager = Get-Content -LiteralPath $project -Raw
$version = [string]$manager.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw 'Unexpected Manager version.' }
& $Compiler '/DNativeArm64=1' "/DPayloadRoot=$payload" "/DMyAppVersion=$version" (Join-Path $root 'installer\OdinVault.Agent.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
$name = "OdinVault-Setup-arm64-v$version.exe"
$installer = Join-Path $root "installer\output\$name"
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $name" | Set-Content -LiteralPath "$installer.sha256" -Encoding ascii
Write-Output $installer
