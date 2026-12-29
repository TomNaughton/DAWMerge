#requires -Version 7.4
# Exercise two independently packaged builds without replacing a user's installation.
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Windows Installer is required.' }
$root = (Resolve-Path "$PSScriptRoot/../artifacts/desktop").Path
$installer = New-Object -ComObject WindowsInstaller.Installer
$upgrade = '{4F43B434-2985-4175-ACED-8839DACC9640}'
function Get-DesktopProducts {
    $set = $installer.GetType().InvokeMember('RelatedProducts','GetProperty',$null,$installer,@($upgrade))
    foreach ($id in $set) { $id }
}
$destination = Join-Path $env:LOCALAPPDATA 'Programs/DAWMerge'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'DAWMerge.lnk'
if ((Get-DesktopProducts) -or (Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath $shortcut)) {
    throw 'An installation or shortcut already exists. Use a clean Windows account.'
}
$test = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ("dawmerge-installer-" + [guid]::NewGuid().ToString('N')))).FullName
$exe = Join-Path $destination 'DAWMerge.Desktop.exe'
function Invoke-DesktopMsi($Action, $Package, $Label) {
    $log = "$test/$Label.log"
    $proc = Start-Process msiexec.exe -WindowStyle Hidden -ArgumentList "$Action ""$Package"" /qn /norestart /L*v ""$log""" -Wait -PassThru
    if ($proc.ExitCode) { throw "Windows Installer returned $($proc.ExitCode). See $log" }
}
function Test-InstalledWindow {
    if (!(Test-Path -LiteralPath $shortcut)) { throw 'Missing Start menu shortcut.' }
    $app = Start-Process $exe -WindowStyle Hidden -ArgumentList '--window-check' -PassThru
    if (!$app.WaitForExit(90000)) { $app.Kill($true); throw 'Installed window timed out.' }
    if ($app.ExitCode) { throw 'Installed window check failed.' }
}
$packages = @()
foreach ($label in 'first','replacement') {
    & "$PSScriptRoot/../scripts/Package-Windows.ps1" -Directory $root
    $built = @(Get-ChildItem "$root/DAWMerge-*-x64.msi")
    if ($built.Count -ne 1) { throw 'Expected one test version.' }
    $path = Join-Path $test "$label.msi"
    Copy-Item -LiteralPath $built[0].FullName -Destination $path
    $packages += $path
}
try {
    Invoke-DesktopMsi '/i' $packages[0] 'install'
    Test-InstalledWindow
    $original = @(Get-DesktopProducts)
    if ($original.Count -ne 1) { throw 'Expected one registered product after install.' }
    Invoke-DesktopMsi '/i' $packages[1] 'upgrade'
    Test-InstalledWindow
    $next = @(Get-DesktopProducts)
    if ($next.Count -ne 1 -or $original[0] -eq $next[0]) { throw 'Expected one new product after replacement.' }
    python -B "$PSScriptRoot/desktop_vcs.py" $exe
    if ($LASTEXITCODE) { throw 'Installed Git LFS round trip failed.' }
} finally {
    foreach ($path in $packages) {
        $db = $installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@($path.ToString(),0))
        $view = $db.GetType().InvokeMember('OpenView','InvokeMethod',$null,$db,@("SELECT Value FROM Property WHERE Property='ProductCode'"))
        $view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,$null)
        $record = $view.GetType().InvokeMember('Fetch','InvokeMethod',$null,$view,$null)
        $id = $record.GetType().InvokeMember('StringData','GetProperty',$null,$record,@(1))
        if (@(Get-DesktopProducts) -contains $id) { Invoke-DesktopMsi '/x' $id "uninstall-$id" }
    }
}
if ((Get-DesktopProducts) -or (Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $shortcut)) {
    throw 'Uninstall left a product, executable or shortcut behind.'
}
Write-Output "Installed, replaced and removed DAWMerge. Logs in $test"
