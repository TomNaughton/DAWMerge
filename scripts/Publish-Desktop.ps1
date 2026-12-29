#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('win-x64','linux-x64','osx-arm64','osx-x64')]
    [string[]]$Runtime = @('win-x64','linux-x64','osx-arm64','osx-x64')
)
$ErrorActionPreference = 'Stop'

function Write-UnixPackage([string]$Source, [string]$Target, [string]$Prefix) {
    $file = [IO.File]::Create($Target)
    $gzip = [IO.Compression.GzipStream]::new($file, [IO.Compression.CompressionLevel]::Fastest)
    $writer = [System.Formats.Tar.TarWriter]::new($gzip)
    try {
        foreach ($item in Get-ChildItem -LiteralPath $Source -File -Recurse | Sort-Object FullName) {
            $relative = [IO.Path]::GetRelativePath($Source, $item.FullName).Replace('\','/')
            $entry = [System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile, "$Prefix/$relative")
            $entry.Mode = if ($item.Name -eq 'DAWMerge.Desktop') {
                [IO.UnixFileMode]493 # 0755
            } else {
                [IO.UnixFileMode]420 # 0644
            }
            $stream = $item.OpenRead()
            try {
                $entry.DataStream = $stream
                $writer.WriteEntry($entry)
            } finally { $stream.Dispose() }
        }
    } finally {
        $writer.Dispose()
        $gzip.Dispose()
        $file.Dispose()
    }
}

Push-Location (Split-Path $PSScriptRoot)
try {
    $output = (New-Item -ItemType Directory -Force -Path artifacts/desktop).FullName
    # Runtime restores write RID-specific lock files. Leave the source checkout untouched.
    $stage = (New-Item -ItemType Directory -Path (Join-Path $output ([guid]::NewGuid().ToString('N')))).FullName
    Copy-Item -Path Directory.*.props,global.json -Destination $stage
    foreach ($item in Get-ChildItem src -File -Recurse) {
        if ($item.FullName -match '[/\\](bin|obj)[/\\]') { continue }
        $destination = Join-Path $stage (Resolve-Path -Relative $item.FullName)
        New-Item -ItemType Directory -Force -Path (Split-Path $destination) | Out-Null
        Copy-Item -LiteralPath $item.FullName -Destination $destination
    }
    foreach ($rid in $Runtime) {
        $root = Join-Path $stage $rid
        $bin = if ($rid.StartsWith('osx-')) { "$root/DAWMerge.app/Contents/MacOS" } else { $root }
        dotnet publish "$stage/src/DAWMerge.Desktop" -r $rid --self-contained -c Release -m:3 -o "$stage/publish-$rid" `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $rid" }
        New-Item -ItemType Directory -Path $bin -Force | Out-Null
        $name = if ($rid -eq 'win-x64') { 'DAWMerge.Desktop.exe' } else { 'DAWMerge.Desktop' }
        Copy-Item -LiteralPath "$stage/publish-$rid/$name" -Destination $bin
        if ($rid.StartsWith('osx-')) {
            Copy-Item -LiteralPath "$PSScriptRoot/Info.plist" -Destination "$root/DAWMerge.app/Contents"
        }
        Copy-Item -Path LICENSE,NOTICE,THIRD_PARTY_NOTICES.md,docs/DESKTOP.md -Destination $root
        if ($rid -eq 'win-x64') {
            $archive = "$rid-standalone.zip"
            [IO.Compression.ZipFile]::CreateFromDirectory($root, "$stage/$archive", [IO.Compression.CompressionLevel]::Fastest, $true)
        } else {
            $archive = "$rid-standalone.tar.gz"
            Write-UnixPackage $root "$stage/$archive" $rid
        }
        [IO.File]::Move("$stage/$archive", "$output/$archive", $true)
        Write-Output "Built $output/$archive"
    }
    if ((Split-Path (Resolve-Path -LiteralPath $stage).Path) -eq $output -and (Split-Path $stage -Leaf) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
} finally { Pop-Location }
