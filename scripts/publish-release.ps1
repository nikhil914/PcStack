$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

if (-not $env:NODE_OPTIONS) {
    $env:NODE_OPTIONS = "--use-system-ca"
}

$Version = (Get-Content (Join-Path $Root "VERSION") -Raw).Trim()
$PublishDir = Join-Path $Root "artifacts\publish\win-x64"
$AndroidDir = Join-Path $Root "artifacts\android"
$InstallerDir = Join-Path $Root "artifacts\installer"
$Iscc = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
if (-not (Test-Path $Iscc)) {
    $Iscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
}
if (-not (Test-Path $Iscc)) {
    throw "Inno Setup compiler ISCC.exe was not found. Install Inno Setup 6 and retry."
}

Write-Host "== editor build =="
Push-Location (Join-Path $Root "editor")
if (-not (Test-Path "node_modules")) { npm install }
npm run build
Pop-Location

Write-Host "== self-contained agent publish =="
if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
dotnet publish (Join-Path $Root "agent\src\DeskPanel.Agent\DeskPanel.Agent.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $PublishDir
if ($LASTEXITCODE -ne 0) { throw "Agent publish failed." }

$editorTarget = Join-Path $PublishDir "editor"
if (Test-Path $editorTarget) { Remove-Item $editorTarget -Recurse -Force }
Copy-Item (Join-Path $Root "editor\dist") $editorTarget -Recurse

if (-not (Test-Path (Join-Path $PublishDir "DeskPanel.Agent.exe"))) {
    throw "Published agent executable is missing."
}
if (-not (Test-Path (Join-Path $PublishDir "schemas\layout.schema.json"))) {
    throw "Published protocol schemas are missing."
}
if (-not (Test-Path (Join-Path $editorTarget "index.html"))) {
    throw "Published editor files are missing."
}

Write-Host "== android release apk =="
New-Item -ItemType Directory -Force -Path $AndroidDir | Out-Null
$sdk = $env:ANDROID_HOME
if (-not $sdk) { $sdk = Join-Path $env:LOCALAPPDATA "Android\Sdk" }
$env:ANDROID_HOME = $sdk
$env:ANDROID_SDK_ROOT = $sdk
$env:GRADLE_USER_HOME = Join-Path $env:USERPROFILE ".gradle"
Push-Location (Join-Path $Root "android")
.\gradlew.bat assembleRelease
if ($LASTEXITCODE -ne 0) { throw "Android release assemble failed." }
Pop-Location

$releaseApk = Get-ChildItem (Join-Path $Root "android\app\build\outputs\apk\release") -Filter *.apk | Select-Object -First 1
if (-not $releaseApk) { throw "Android release APK was not produced." }
Copy-Item $releaseApk.FullName (Join-Path $AndroidDir "app-release.apk") -Force

Write-Host "== windows installer =="
New-Item -ItemType Directory -Force -Path $InstallerDir | Out-Null
& $Iscc "/DMyAppVersion=$Version" (Join-Path $Root "installer\DeskPanel.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compile failed." }

Write-Host "Release artifacts:"
Write-Host "  Publish:   $PublishDir"
Write-Host "  APK:       $(Join-Path $AndroidDir 'app-release.apk')"
Write-Host "  Installer: $(Join-Path $InstallerDir "DeskPanel-Setup-$Version.exe")"
