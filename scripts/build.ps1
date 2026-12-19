$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

if (-not $env:NODE_OPTIONS) {
    $env:NODE_OPTIONS = "--use-system-ca"
}

function Resolve-AndroidSdk {
    if ($env:ANDROID_HOME -and (Test-Path $env:ANDROID_HOME)) { return $env:ANDROID_HOME }
    if ($env:ANDROID_SDK_ROOT -and (Test-Path $env:ANDROID_SDK_ROOT)) { return $env:ANDROID_SDK_ROOT }
    $local = Join-Path $env:LOCALAPPDATA "Android\Sdk"
    if (Test-Path $local) { return $local }
    throw "Android SDK not found. Set ANDROID_HOME or install the SDK under %LOCALAPPDATA%\Android\Sdk."
}

Write-Host "== protocol npm install =="
Push-Location (Join-Path $Root "protocol")
npm install
Pop-Location

Write-Host "== editor npm install + build =="
Push-Location (Join-Path $Root "editor")
npm install
npm run build
Pop-Location

Write-Host "== agent build =="
dotnet build (Join-Path $Root "agent\DeskPanel.Agent.sln") -c Release

Write-Host "== android assemble =="
$sdk = Resolve-AndroidSdk
$env:ANDROID_HOME = $sdk
$env:ANDROID_SDK_ROOT = $sdk
$localProps = Join-Path $Root "android\local.properties"
$sdkForProps = $sdk.Replace("\", "\\")
Set-Content -Path $localProps -Value "sdk.dir=$sdkForProps" -Encoding ascii
Push-Location (Join-Path $Root "android")
.\gradlew.bat assembleDebug
Pop-Location

Write-Host "Build succeeded."
