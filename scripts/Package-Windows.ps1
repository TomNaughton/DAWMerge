#requires -Version 7.4
# Per-user MSI built with Windows Installer and makecab. No custom actions.
[CmdletBinding()]
param(
    [string]$Directory = "$PSScriptRoot/../artifacts/desktop",
    [switch]$Release,
    [string]$CertificateThumbprint,
    [string]$TimestampServer
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Package-Windows requires Windows Installer.' }
if ($Release) {
    if ($CertificateThumbprint -notmatch '^[A-Fa-f0-9]{40}$' -or $TimestampServer -notmatch '^https?://[^\s]+$') {
        throw 'Release requires a certificate thumbprint and an RFC 3161 timestamp server.'
    }
    $certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
    if (!$certificate.HasPrivateKey -or $certificate.Issuer -eq $certificate.Subject -or !$certificate.Verify()) {
        throw 'Release requires a trusted publisher certificate with its private key.'
    }
    $signTool = (Get-Command signtool.exe -CommandType Application).Source
}
function Protect-ReleaseFile([string]$Path) {
    & $signTool sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampServer /td SHA256 $Path
    if ($LASTEXITCODE) { throw "Signing failed for $Path" }
    & $signTool verify /pa /all /tw $Path
    if ($LASTEXITCODE) { throw "Verification failed for $Path" }
}
$root = (Resolve-Path -LiteralPath $Directory).Path
$stage = (New-Item -ItemType Directory -Path (Join-Path $root ([guid]::NewGuid().ToString('N')))).FullName
$src = Join-Path $stage 'win-x64'
[IO.Compression.ZipFile]::ExtractToDirectory("$root/win-x64-standalone.zip", $stage)
$version = ([version](Get-Item "$src/DAWMerge.Desktop.exe").VersionInfo.FileVersion).ToString(3)
$target = "$root/DAWMerge-$version-x64.msi"
if ($Release) { $target = "$root/DAWMerge-$version-x64-signed.msi" }
$upgrade = '{4F43B434-2985-4175-ACED-8839DACC9640}'
function New-ProductGuid { [guid]::NewGuid().ToString('B').ToUpperInvariant() }
function Invoke-InstallerMethod($Object, $Name, [object[]]$Arguments) {
    $Object.GetType().InvokeMember($Name,'InvokeMethod',$null,$Object,$Arguments)
}
function Write-InstallerTable($Table, $Columns, $Types, $Keys, [string[]]$Rows) {
    $file = "$Table.idt"
    $data = @($Columns,$Types,"$Table|$Keys") + $Rows
    [IO.File]::WriteAllLines("$stage/$file",($data -replace '\|', [char]9),[Text.Encoding]::ASCII)
    try { Invoke-InstallerMethod $database Import @($stage,$file) }
    catch { throw "Failed to import $Table. $_" }
}
function Build-Installer {
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = Invoke-InstallerMethod $installer OpenDatabase @("$stage/product.msi",3)
    $summary = $database.GetType().InvokeMember('SummaryInformation','GetProperty',$null,$database,@(10))
    $properties = @{ 2='Installation Database'; 3='DAWMerge'; 4='Tom Naughton'; 7='x64;1033'; 9=(New-ProductGuid); 14=500; 15=10; 18='DAWMerge' }
    foreach ($id in $properties.Keys) {
        $summary.GetType().InvokeMember('Property','SetProperty',$null,$summary,@($id,$properties[$id]))
    }
    Invoke-InstallerMethod $summary Persist @()
    Write-InstallerTable Property 'Property|Value' 's72|l0' Property @(
        'ProductName|DAWMerge','Manufacturer|Tom Naughton','ProductLanguage|1033',
        "ProductCode|$(New-ProductGuid)","ProductVersion|$version","UpgradeCode|$upgrade",
        'SecureCustomProperties|PREVIOUS;NEWER','ARPNOMODIFY|1','LIMITUI|1','REINSTALLMODE|amus')
    Write-InstallerTable Directory 'Directory|Directory_Parent|DefaultDir' 's72|S72|l255' Directory @(
        'TARGETDIR||SourceDir','LocalAppDataFolder|TARGETDIR|.','Programs|LocalAppDataFolder|Programs',
        'INSTALLDIR|Programs|DAWMerge','ProgramMenuFolder|TARGETDIR|.')
    Write-InstallerTable Feature 'Feature|Feature_Parent|Title|Description|Display|Level|Directory_|Attributes' 's38|S38|L64|L255|I2|i2|S72|i2' Feature @(
        'DesktopApp||DAWMerge|Local project merge editor|1|1|INSTALLDIR|0')
    $files = @('DAWMerge.Desktop.exe','LICENSE','NOTICE','THIRD_PARTY_NOTICES.md','DESKTOP.md')
    $ids = @('Desktop','License','Notice','ThirdParty','Guide')
    $guids = @('{AC38BA75-E63A-463D-AA43-8694093B7368}','{32AE6BAF-7DE4-4D53-87D3-B919B28410EC}',
        '{F07F757C-2FD4-45D2-A31E-DDB5F3855345}','{13667691-20F6-4290-B32E-C740E86DDE76}','{5D87F6EB-B5DB-4C3A-8E9D-428CE55B863D}')
    $cab = @('.OPTION EXPLICIT','.Set Cabinet=ON','.Set Compress=ON','.Set CompressionType=MSZIP',
        '.Set CabinetNameTemplate=app.cab','.Set DiskDirectoryTemplate=.','.Set MaxDiskSize=0','.Set MaxCabinetSize=0')
    $rows = @()
    $components = @()
    for ($i=0; $i -lt $files.Count; $i++) {
        $name = $files[$i]
        $id = $ids[$i]
        $size = (Get-Item -LiteralPath "$src/$name").Length
        $cab += "win-x64\$name $id"
        $fileVersion = if ($id -eq 'Desktop') { "$version.0" } else { '' }
        $rows += "$id|$id|$name|$size|$fileVersion||512|$($i+1)"
        $components += "$id|$($guids[$i])|INSTALLDIR|256||$id"
    }
    [IO.File]::WriteAllLines("$stage/app.ddf",$cab,[Text.Encoding]::ASCII)
    makecab.exe /F app.ddf | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'makecab failed' }
    Write-InstallerTable Component 'Component|ComponentId|Directory_|Attributes|Condition|KeyPath' 's72|S38|s72|i2|S255|S72' Component $components
    Write-InstallerTable FeatureComponents 'Feature_|Component_' 's38|s72' 'Feature_|Component_' ($ids | ForEach-Object { "DesktopApp|$_" })
    Write-InstallerTable File 'File|Component_|FileName|FileSize|Version|Language|Attributes|Sequence' 's72|s72|l255|i4|S72|S20|I2|i2' File $rows
    Write-InstallerTable Media 'DiskId|LastSequence|DiskPrompt|Cabinet|VolumeLabel|Source' 'i2|i4|L64|S255|S32|S72' DiskId @('1|5||#app.cab||')
    $view = Invoke-InstallerMethod $database OpenView @('INSERT INTO `_Streams` (`Name`,`Data`) VALUES (?, ?)')
    $record = Invoke-InstallerMethod $installer CreateRecord @(2)
    $record.GetType().InvokeMember('StringData','SetProperty',$null,$record,@(1,'app.cab'))
    Invoke-InstallerMethod $record SetStream @(2,"$stage/app.cab")
    Invoke-InstallerMethod $view Execute @($record)
    Invoke-InstallerMethod $view Close @()
    Write-InstallerTable Shortcut 'Shortcut|Directory_|Name|Component_|Target|Arguments|Description|Hotkey|Icon_|IconIndex|ShowCmd|WkDir' 's72|s72|l128|s72|s72|S255|L255|I2|S72|I2|I2|S72' Shortcut @(
        'DAWMerge|ProgramMenuFolder|DAWMerge|Desktop|DesktopApp||Open DAWMerge||||1|INSTALLDIR')
    Write-InstallerTable Upgrade 'UpgradeCode|VersionMin|VersionMax|Language|Attributes|Remove|ActionProperty' 's38|S20|S20|S255|i4|S255|s72' 'UpgradeCode|VersionMin|VersionMax|Language|Attributes' @(
        "$upgrade|0.0.0|$version|1033|769||PREVIOUS","$upgrade|$version|255.255.65535|1033|514||NEWER")
    Write-InstallerTable LaunchCondition 'Condition|Description' 's255|l255' Condition @(
        'Installed OR NOT NEWER|A newer DAWMerge is installed.')
    $sequence = 'Action|Condition|Sequence'
    $standard = @('CostInitialize||800','FileCost||900','CostFinalize||1000','InstallValidate||1400','InstallInitialize||1500',
        'InstallFiles||4000','InstallFinalize||6600')
    Write-InstallerTable AdminExecuteSequence $sequence 's72|S255|I2' Action ($standard + @('InstallAdminPackage||3900'))
    Write-InstallerTable InstallExecuteSequence $sequence 's72|S255|I2' Action ($standard + @(
        'FindRelatedProducts|NOT Installed|25','LaunchConditions||100','ValidateProductID||700',
        'RemoveExistingProducts|PREVIOUS|1510','ProcessComponents||1600','UnpublishFeatures||1800',
        'RemoveShortcuts||3200','RemoveFiles||3500','CreateShortcuts||4500','RegisterUser||6000',
        'RegisterProduct||6100','PublishFeatures||6300','PublishProduct||6400'))
    Invoke-InstallerMethod $database Commit @()
    foreach ($handle in @($record,$view,$summary,$database,$installer)) {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($handle)
    }
}
Push-Location $stage
try {
    if ($Release) { Protect-ReleaseFile "$src/DAWMerge.Desktop.exe" }
    Build-Installer
    [GC]::Collect()
    [GC]::WaitForPendingFinalizers()
    if ($Release) { Protect-ReleaseFile "$stage/product.msi" }
    [IO.File]::Move("$stage/product.msi",$target,$true)
    Write-Output "Built $target"
} finally {
    Pop-Location
    if ((Split-Path (Resolve-Path -LiteralPath $stage).Path) -eq $root -and (Split-Path $stage -Leaf) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Continue
    }
}
