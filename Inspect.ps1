# SPDX-License-Identifier: GPL-3.0-or-later
param([string]$Game = (Join-Path (Split-Path $PSScriptRoot -Parent) 'KSP'))
$ErrorActionPreference = 'Stop'
$tool = Join-Path $PSScriptRoot 'tools\Inspect'
$target = Join-Path $PSScriptRoot 'out'
$inputPath = (Resolve-Path -LiteralPath $Game).ProviderPath.TrimEnd('\')
if ($PSScriptRoot.StartsWith("$inputPath\",[StringComparison]::OrdinalIgnoreCase) -or $PSScriptRoot -eq $inputPath) {
    throw 'The game directory must be separate from the project.'
}
New-Item -ItemType Directory -Path $target -Force | Out-Null
dotnet build $tool --configuration Release --nologo
if ($LASTEXITCODE) {throw 'Inspect build failed'}
$report = Join-Path $target 'inspection.json'
$lines = & dotnet "$tool\bin\Release\net8.0\Inspect.dll" $inputPath
$status = $LASTEXITCODE
if (!$lines) {throw "No report, Inspect exited $status"}
[IO.File]::WriteAllLines($report, [string[]]$lines, [Text.UTF8Encoding]::new($false))
Write-Output $report
if ($status) {throw "Inspect exited $status. Review Errors in the report."}
