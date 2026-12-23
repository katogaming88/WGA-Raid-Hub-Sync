# Builds WGA-Raid-Hub-Sync-Setup.exe into installer-out (sync #27): publishes the app
# as one self-contained exe, then packs it with Inno Setup. CI runs it on every pull
# request so a broken installer fails there, and the release job runs it for the release.
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

# The version release-please keeps in the csproj.
$version = ([xml](Get-Content src/Sync/Sync.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

dotnet publish src/Sync -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Inno Setup comes with GitHub's Windows runners; install it when it does not.
$iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
if (-not $iscc) { $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $iscc)) {
    choco install innosetup -y --no-progress
    if ($LASTEXITCODE -ne 0) { throw 'could not install Inno Setup' }
}
& $iscc "/DAppVersion=$version" installer/Setup.iss
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed' }
