# SPDX-License-Identifier: GPL-3.0-or-later
# Build and verify an APK from the exported player, assets and native bridge.
param(
    [switch]$Offline,
    [string]$AssetsPython = "$PSScriptRoot\.local\assets-env\Scripts\python.exe",
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$Gradle,
    [string]$Ndk = '27.2.12479018'
)
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'out'
$src = Join-Path $PSScriptRoot 'android\monogame'
$tools = "$Sdk\build-tools\35.0.0"
$bin = "$Sdk\ndk\$Ndk\toolchains\llvm\prebuilt\windows-x86_64\bin"
$abi = 'arm64-v8a'
$target = 'aarch64-linux-android26'
$export = "$out\native-gradle"
$name = 'OpenKSP-MonoGame-arm64.apk'
$stage = "$out\monogame\$abi"
if (!$Gradle) {
    $Gradle = Get-Item "$env:USERPROFILE\.gradle\wrapper\dists\gradle-8.9-bin\*\gradle-8.9\bin\gradle.bat" |
        Select-Object -First 1 -ExpandProperty FullName
}
$options = @('-B',"$src\stage.py",$abi)
$cacheOption = @()
& $AssetsPython @options
if ($LASTEXITCODE) { throw "MonoGame staging failed for $abi" }
& "$bin\clang.exe" "--target=$target" -shared -fPIC -O2 -Wall -Werror '-Wl,-z,max-page-size=16384' "$stage\keyboard.c" -o "$stage\jniLibs\$abi\libkeyboard.so"
if ($LASTEXITCODE) { throw 'MonoGame keyboard compilation failed' }
Copy-Item -LiteralPath "$src\build.gradle","$src\settings.gradle" -Destination $stage -Force
"sdk.dir=$($Sdk.Replace('\','/'))" | Set-Content -LiteralPath "$stage\local.properties" -Encoding ascii
# Start a fresh Zip32 writer to avoid an in-place update overflowing the 4 GiB limit.
$options = @('-p',$stage,'--no-daemon','--console=plain',"-PunityExport=$export",'-Dorg.gradle.jvmargs=-Xmx6g','clean','assembleDebug')
if ($Offline) { $options += '--offline' }
& $Gradle @options
if ($LASTEXITCODE) { throw "MonoGame Gradle build failed for $abi" }
$apks = @(Get-ChildItem -LiteralPath "$stage\build\outputs\apk\debug" -Filter '*.apk')
if ($apks.Count -ne 1) { throw "Expected one APK for $abi" }
$apk = $apks[0].FullName
& "$tools\apksigner.bat" verify $apk
if ($LASTEXITCODE) { throw 'APK signature failed' }
& "$tools\zipalign.exe" -c -P 16 4 $apk
if ($LASTEXITCODE) { throw 'APK alignment failed' }
$badging = & "$tools\aapt.exe" dump badging $apk
if ($LASTEXITCODE -or !($badging -match "^package: name='org\.openksp\.monogame'") -or
    !($badging -match "^launchable-activity: name='com\.unity3d\.player\.UnityPlayerActivity'") -or
    !($badging -match "^native-code: '$abi'\s*$")) { throw 'Unexpected package, activity or ABI' }
& $AssetsPython -B "$src\stage.py" $abi --verify $apk @cacheOption
if ($LASTEXITCODE) { throw "APK content verification failed for $abi" }
Copy-Item -LiteralPath $apk -Destination "$out\$name" -Force
$hash = Get-FileHash -LiteralPath "$out\$name"
"$($hash.Hash)  $name" | Set-Content -LiteralPath "$out\$name.sha256" -Encoding ascii
Copy-Item -LiteralPath "$stage\snapshot.json" -Destination "$out\$name.snapshot.json" -Force
$hash | Format-List
