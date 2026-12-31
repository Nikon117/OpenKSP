# SPDX-License-Identifier: GPL-3.0-or-later
# Build private ARM64 player and data archives from the original Linux game.
# Windows, Python 3.12, .NET 8, JDK 17 or 21, Gradle 8.9, Android SDK 35,
# Build Tools 35.0.0, NDK 27.2.12479018, Unity 2019.4.41f2 with Android support.
# Build Mono once on x86-64 Ubuntu with bash tools/interop/build_arm64.sh
# or let this script run the same recipe in WSL Ubuntu when it is missing.
# The defaults use sibling KSP and Tools folders. Pass -Offline to reuse Gradle dependencies.
# Both outputs under out/ contain private game data. Keep them separate from source.
param(
    [string]$Game = (Join-Path $PSScriptRoot '..\KSP'),
    [string]$Editor = (Join-Path $PSScriptRoot '..\Tools\Unity\2019.4.41f2\Editor'),
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$Gradle,
    [string]$AssetsPython,
    [switch]$RebuildMono,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$Game = (Resolve-Path -LiteralPath $Game).Path
$Editor = (Resolve-Path -LiteralPath $Editor).Path
if (!$Sdk) { throw 'Set ANDROID_HOME or pass -Sdk' }
$Sdk = (Resolve-Path -LiteralPath $Sdk).Path
foreach ($item in @("$Game\KSP_Data\Managed\Assembly-CSharp.dll", "$Editor\Unity.exe",
        "$Editor\Data\PlaybackEngines\AndroidPlayer\Variations\mono\Managed\UnityEngine.CoreModule.dll",
        "$Sdk\build-tools\35.0.0\apksigner.bat", "$Sdk\platforms\android-35\android.jar",
        "$Sdk\ndk\27.2.12479018\toolchains\llvm\prebuilt\windows-x86_64\bin\clang.exe")) {
    if (!(Test-Path -LiteralPath $item -PathType Leaf)) { throw "Missing build dependency $item" }
}
if (!$Gradle) {
    $Gradle = Get-ChildItem "$env:USERPROFILE\.gradle\wrapper\dists\gradle-8.9-bin\*\gradle-8.9\bin\gradle.bat" -File -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    if (!$Gradle) { $Gradle = (Get-Command gradle.bat -ErrorAction Stop).Source }
}
$Gradle = (Resolve-Path -LiteralPath $Gradle).Path
if ($AssetsPython) { $AssetsPython = (Resolve-Path -LiteralPath $AssetsPython).Path }
$previousSdk = $env:ANDROID_HOME
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:ANDROID_HOME = $Sdk
    if (!$AssetsPython) {
        $AssetsPython = "$PSScriptRoot\.local\assets-env\Scripts\python.exe"
        if (!(Test-Path -LiteralPath $AssetsPython)) {
            & python -B -m venv "$PSScriptRoot\.local\assets-env"
            if ($LASTEXITCODE) { throw 'Could not create the asset build environment' }
            & $AssetsPython -m pip install 'UnityPy==1.25.4' 'lz4==4.4.5'
            if ($LASTEXITCODE) { throw 'Asset build dependency installation failed' }
        }
    }
    & $AssetsPython -B -c "from importlib.metadata import version; import UnityPy, lz4.block, sys; sys.exit((version('UnityPy'),version('lz4')) != ('1.25.4','4.4.5'))"
    if ($LASTEXITCODE) { throw 'Use Python 3.12 with UnityPy 1.25.4 and lz4 4.4.5' }
    $runtime = "$PSScriptRoot\.local\unitymono2019"
    $inputs = @('include\mono-2.0\mono\jit\jit.h','arm64-v8a\libmonobdwgc-2.0.so',
                'arm64-v8a\libMonoPosixHelper.so','arm64-v8a\libMonoSupportW.so')
    if ($RebuildMono -or ($inputs | Where-Object { !(Test-Path -LiteralPath "$runtime\$_") })) {
        $uidNumber = & wsl.exe -d Ubuntu --exec /usr/bin/id -u
        if ($LASTEXITCODE) { throw 'Build Mono on Ubuntu with bash tools/interop/build_arm64.sh' }
        $linux = @('-d','Ubuntu','--exec')
        if ("$uidNumber".Trim() -eq '0') {
            $linux += @('/usr/bin/setpriv','--reuid=65534','--regid=65534','--clear-groups')
        }
        & wsl.exe @linux /bin/bash tools/interop/build_arm64.sh
        if ($LASTEXITCODE) { throw 'ARM64 Mono compilation failed' }
    }
    & "$PSScriptRoot\Inspect.ps1" -Game $Game
    & $AssetsPython -B tools/TouchLive/build.py --controls --game $Game --editor $Editor
    if ($LASTEXITCODE) { throw 'Managed assemblies and controls failed' }
    & "$PSScriptRoot\Export-Native.ps1" -Game $Game -Editor $Editor
    & $AssetsPython -B android/bridge/build.py --arm64
    if ($LASTEXITCODE) { throw 'Native bridge compilation failed' }
    & $AssetsPython -B native/gles.py --game $Game
    if ($LASTEXITCODE) { throw 'Shader conversion failed' }
    & $AssetsPython -B native/stage.py --game $Game --stage
    if ($LASTEXITCODE) { throw 'Scene conversion failed' }
    & $AssetsPython -B native/bundles.py --game $Game
    if ($LASTEXITCODE) { throw 'GameData conversion failed' }
    & $AssetsPython -B tools/build_game_data.py --game $Game
    if ($LASTEXITCODE) { throw 'Android data packaging failed' }
    & "$PSScriptRoot\Build-MonoGame.ps1" -Sdk $Sdk -Gradle $Gradle -AssetsPython $AssetsPython -Offline:$Offline
} finally {
    $env:ANDROID_HOME = $previousSdk
    Pop-Location
}
