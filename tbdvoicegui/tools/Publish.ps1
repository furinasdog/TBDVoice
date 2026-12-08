[CmdletBinding()]
param([switch]$FrameworkDependent)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET 10 SDK is required.' }
& (Join-Path $PSScriptRoot 'Prepare-Models.ps1') -CheckOnly -IncludeCuda
& (Join-Path $PSScriptRoot 'Prepare-Cuda.ps1') -CheckOnly
& (Join-Path $PSScriptRoot 'Prepare-VcRuntime.ps1') -CheckOnly
$output = Join-Path $projectRoot 'artifacts\win-x64'
$previousResolver = $env:MSBuildEnableWorkloadResolver
try {
    $env:MSBuildEnableWorkloadResolver = 'false'
    $contained = if ($FrameworkDependent) { 'false' } else { 'true' }
    & dotnet publish (Join-Path $projectRoot 'src\TBDVoice.Desktop\TBDVoice.Desktop.csproj') -c Release -r win-x64 --self-contained $contained -p:DebugType=None -p:DebugSymbols=false -o $output --nologo
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
} finally { $env:MSBuildEnableWorkloadResolver = $previousResolver }
$models = Join-Path $output 'models'
New-Item -ItemType Directory -Force -Path $models | Out-Null
$manifest = Get-Content -LiteralPath (Join-Path $projectRoot 'models\manifest.json') -Raw | ConvertFrom-Json
foreach ($entry in $manifest.files) {
    if ($entry.buildOnly) { continue }
    $target = Join-Path $models $entry.path
    New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
    Copy-Item -LiteralPath (Join-Path $projectRoot ('models\' + $entry.path)) -Destination $target -Force
}
$manifest.files = @($manifest.files | Where-Object { !$_.buildOnly })
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $models 'manifest.json') -Encoding utf8
Copy-Item -LiteralPath (Join-Path $projectRoot 'THIRD_PARTY_NOTICES.md') -Destination $output -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs\portable.md') -Destination (Join-Path $output 'README.md') -Force
$vcRuntime = Join-Path $projectRoot 'native\vcruntime'
Get-ChildItem -LiteralPath $vcRuntime -Filter '*.dll' -File | Copy-Item -Destination $output -Force
$vcNotices = Join-Path $output 'native\vcruntime'
New-Item -ItemType Directory -Force -Path $vcNotices | Out-Null
foreach ($name in @('manifest.json', 'Redist.txt')) {
    Copy-Item -LiteralPath (Join-Path $vcRuntime $name) -Destination $vcNotices -Force
}
Write-Output (Join-Path $output 'TBDVoice.exe')
