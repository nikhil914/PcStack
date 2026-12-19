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

Write-Host "== protocol tests =="
Push-Location (Join-Path $Root "protocol")
if (-not (Test-Path "node_modules")) { npm install }
npm test
if ($LASTEXITCODE -ne 0) { throw "Protocol tests failed." }
Pop-Location

Write-Host "== editor typecheck =="
Push-Location (Join-Path $Root "editor")
if (-not (Test-Path "node_modules")) { npm install }
npm test
if ($LASTEXITCODE -ne 0) { throw "Editor tests failed." }
Pop-Location

Write-Host "== agent tests =="
dotnet test (Join-Path $Root "agent\DeskPanel.Agent.sln") -c Release --nologo /p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw "Agent tests failed." }

Write-Host "== android unit tests =="
$sdk = Resolve-AndroidSdk
$env:ANDROID_HOME = $sdk
$env:ANDROID_SDK_ROOT = $sdk
$localProps = Join-Path $Root "android\local.properties"
$sdkForProps = $sdk.Replace("\", "\\")
Set-Content -Path $localProps -Value "sdk.dir=$sdkForProps" -Encoding ascii
Push-Location (Join-Path $Root "android")
.\gradlew.bat :protocol:test :app:assembleDebug
if ($LASTEXITCODE -ne 0) { throw "Android tests failed." }
Pop-Location

Write-Host "Tests succeeded."
