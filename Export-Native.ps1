# SPDX-License-Identifier: GPL-3.0-or-later
param(
    [string]$Game = (Join-Path $PSScriptRoot '..\KSP'),
    [string]$Editor = (Join-Path $PSScriptRoot '..\Tools\Unity\2019.4.41f2\Editor')
)
$ErrorActionPreference = 'Stop'
$Game = (Resolve-Path -LiteralPath $Game).Path
$Editor = (Resolve-Path -LiteralPath $Editor).Path
$out = "$PSScriptRoot\out"
$project = "$out\NativePlayer"
$assets = "$project\Assets"
$plugins = "$assets\Plugins"
New-Item -ItemType Directory -Force -Path "$assets\Editor","$assets\Bridge",$plugins,"$project\Packages","$project\ProjectSettings" | Out-Null
@('m_EditorVersion: 2019.4.41f2', 'm_EditorVersionWithRevision: 2019.4.41f2 (6b23d448b533)') |
    Set-Content -LiteralPath "$project\ProjectSettings\ProjectVersion.txt" -Encoding ascii
Copy-Item -LiteralPath "$PSScriptRoot\native\NativeBuild.cs" -Destination "$assets\Editor" -Force
# The export compiles the lifecycle and all of its unconditional references.
# The final managed build also supplies the touch host and bundle importer.
foreach ($source in 'Lifecycle.cs','KeyboardFrames.cs','ScreenModes.cs','BundleRoutes.cs','BundleInputs.cs') {
    Copy-Item -LiteralPath "$PSScriptRoot\native\$source" -Destination "$assets\Bridge" -Force
}
'{"name":"OpenKSP.Bridge"}' | Set-Content -LiteralPath "$assets\Bridge\OpenKSP.Bridge.asmdef" -Encoding ascii
'{"name":"OpenKSP.Build","includePlatforms":["Editor"]}' | Set-Content -LiteralPath "$assets\Editor\OpenKSP.Build.asmdef" -Encoding ascii
$deps = [ordered]@{}
Get-ChildItem -Directory "$Editor\Data\Resources\PackageManager\BuiltInPackages" | Where-Object {
    $_.Name.StartsWith('com.unity.modules.') -or $_.Name -eq 'com.unity.ugui'
} | ForEach-Object { $deps[$_.Name] = '1.0.0' }
@{dependencies=$deps} | ConvertTo-Json | Set-Content "$project\Packages\manifest.json" -Encoding ascii
$manifest = Get-Content -Raw "$PSScriptRoot\native\stock.json" | ConvertFrom-Json
$preserve = @('OpenKSP.Bridge','UnityEngine.UI')
foreach ($item in $manifest) {
    $src = Join-Path $Game $item.path
    $dest = Join-Path $plugins (Split-Path $src -Leaf)
    if ((Get-FileHash -LiteralPath $src).Hash -ne $item.sha256) { throw "Unexpected stock assembly $src" }
    Copy-Item -LiteralPath $src -Destination $dest -Force
    if ((Get-FileHash -LiteralPath $dest).Hash -ne $item.sha256) { throw "Copy failed $dest" }
    $preserve += [IO.Path]::GetFileNameWithoutExtension($dest)
    $guid = $item.sha256.Substring(0,32).ToLowerInvariant()
    @"
fileFormatVersion: 2
guid: $guid
PluginImporter:
  serializedVersion: 2
  isExplicitlyReferenced: 1
  validateReferences: 1
  platformData:
  - first:
      Any:
    second:
      enabled: 0
      settings: {}
  - first:
      Android: Android
    second:
      enabled: 1
      settings:
        CPU: AnyCPU
  - first:
      Editor: Editor
    second:
      enabled: 0
      settings:
        DefaultValueInitialized: true
"@ | Set-Content -LiteralPath "$dest.meta" -Encoding ascii
}
@('<linker>',($preserve | ForEach-Object {'  <assembly fullname="'+$_+'" preserve="all" />'}),
  '  <assembly fullname="System.Core">',
  '    <type fullname="System.Linq.Expressions.Interpreter.LightLambda" preserve="all" />',
  '  </assembly>','</linker>') | Set-Content -LiteralPath "$assets\link.xml" -Encoding ascii
& dotnet run --project "$PSScriptRoot\tools\Aot" -c Release -- "$Game\KSP_Data\Managed" "$plugins" > "$out\aot-attributes.json"
if ($LASTEXITCODE) { throw 'Failed to prepare settings for IL2CPP' }
$stagedHashes = @{}
foreach ($item in $manifest) {
    $dest = Join-Path $plugins (Split-Path $item.path -Leaf)
    $stagedHashes[$dest] = (Get-FileHash -LiteralPath $dest).Hash
    if ((Split-Path $dest -Leaf) -notin 'Assembly-CSharp.dll','Assembly-CSharp-firstpass.dll','KSPAssets.dll' -and
        $stagedHashes[$dest] -ne $item.sha256) { throw "Unexpected staged change at $dest" }
}
$log = "$out\Native-$(Get-Date -Format 'yyyyMMdd-HHmmss-fff').log"
Write-Output $log
$argsUnity = @('-projectPath',('"{0}"' -f $project),'-buildTarget','Android','-quit','-executeMethod','OpenKSP.NativeBuild.Export','-logFile',('"{0}"' -f $log))
$binary = "$out\native-gradle\unityLibrary\src\main\jniLibs\arm64-v8a\libil2cpp.so"
$p = Start-Process -FilePath "$Editor\Unity.exe" -ArgumentList $argsUnity -PassThru -WindowStyle Hidden
if (!$p.WaitForExit(1200000)) { throw "Unity PID $($p.Id) timed out. See $log" }
foreach ($item in $manifest) {
    $dest = Join-Path $plugins (Split-Path $item.path -Leaf)
    $expected = $stagedHashes[$dest]
    if ((Get-FileHash -LiteralPath $dest).Hash -ne $expected) { throw "Unity changed a staged DLL $dest" }
}
if ($p.ExitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'OpenKSP.Native.Export ') -or
    !(Test-Path -LiteralPath $binary)) {
    $reason = Select-String -LiteralPath $log -Pattern 'error (CS|IL)\d+|Exception:|Error building Player' |
        Select-Object -First 1 -ExpandProperty Line
    throw "Native export failed. $reason See $log"
}
Get-Item $binary | Select-Object FullName,Length
