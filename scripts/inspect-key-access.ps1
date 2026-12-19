# Inventory only. Does not read secret values, change ACLs, or change the service.
param([string]$DataDirectory = (Join-Path $env:ProgramData 'OdinVault'))
$ErrorActionPreference = 'Stop'
$service = Get-CimInstance -ClassName Win32_Service -Filter "Name='OdinVaultAgent'"
$targets = @(
    $DataDirectory
    (Join-Path $DataDirectory 'agent-api-key.txt')
    (Join-Path $DataDirectory 'keys')
)
if (Test-Path -LiteralPath $targets[2] -PathType Container) {
    $targets += Get-ChildItem -LiteralPath $targets[2] -File -Filter '*.xml' |
        Select-Object -ExpandProperty FullName
}
foreach ($target in $targets) {
    if (!(Test-Path -LiteralPath $target)) {
        Write-Warning "Missing or inaccessible path: $target"
        continue
    }
    $acl = Get-Acl -LiteralPath $target
    foreach ($rule in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
        $sid = $rule.IdentityReference.Value
        [pscustomobject]@{
            Path = $target
            AgentIdentity = $service.StartName
            Owner = $acl.Owner
            TrusteeSid = $sid
            Access = $rule.AccessControlType
            Rights = $rule.FileSystemRights
            Inherited = $rule.IsInherited
            BroadAllow = ($rule.AccessControlType -eq 'Allow' -and
                $sid -in @('S-1-1-0','S-1-5-11','S-1-5-32-545','S-1-5-32-546'))
        }
    }
}
