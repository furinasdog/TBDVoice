#Requires -Version 7.4
[CmdletBinding()]
param([string]$Python = 'python', [string]$ModelDirectory, [string]$VcRuntimeDirectory)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$repositoryRoot = Split-Path $projectRoot -Parent
foreach ($tool in @('git', 'tar', 'dotnet', $Python)) {
    if (!(Get-Command $tool -ErrorAction SilentlyContinue)) { throw "Required existing tool: $tool" }
}
if (!$ModelDirectory) { $ModelDirectory = Join-Path $projectRoot 'models' }
if (!$VcRuntimeDirectory) { $VcRuntimeDirectory = Join-Path $projectRoot 'native\vcruntime' }
$ModelDirectory = (Resolve-Path -LiteralPath $ModelDirectory).Path
$VcRuntimeDirectory = (Resolve-Path -LiteralPath $VcRuntimeDirectory).Path
$commit = & git -C $repositoryRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Build from a Git commit.' }
$stage = Join-Path $projectRoot ('.work\public-release-' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path $stage 'source'
New-Item -ItemType Directory -Path $source -Force | Out-Null
$tarball = Join-Path $stage 'source.tar'
& git -C $repositoryRoot archive --format=tar "--output=$tarball" $commit
if ($LASTEXITCODE -ne 0) { throw 'Source archive failed.' }
& tar -xf $tarball -C $source
if ($LASTEXITCODE -ne 0) { throw 'Source extraction failed.' }
$solutionRoot = Join-Path $source 'tbdvoicegui'
$guiProject = Join-Path $solutionRoot 'src\TBDVoice.Desktop\TBDVoice.Desktop.csproj'
$studioProject = Join-Path $solutionRoot 'src\TBDVoice.RoleStudio\TBDVoice.RoleStudio.csproj'
$guiVersion = ([xml](Get-Content -LiteralPath $guiProject -Raw)).Project.PropertyGroup.Version
$studioVersion = ([xml](Get-Content -LiteralPath $studioProject -Raw)).Project.PropertyGroup.Version
$output = Join-Path $projectRoot ('artifacts\github-release\v' + $guiVersion)
if (Test-Path -LiteralPath $output) { throw "Release directory already exists: $output" }
New-Item -ItemType Directory -Path $output | Out-Null
$guiName = "TBDVoice-$guiVersion-win-x64"
$studioName = "TBDVoice.RoleStudio-$studioVersion-win-x64"
$gui = Join-Path $stage $guiName
$studio = Join-Path $stage $studioName
$cuda = Join-Path $stage ('cuda\' + $guiName)
$previousResolver = $env:MSBuildEnableWorkloadResolver
try {
    $env:MSBuildEnableWorkloadResolver = 'false'
    foreach ($item in @(@($guiProject, $gui), @($studioProject, $studio))) {
        & dotnet publish $item[0] -c Release -r win-x64 --self-contained true -p:RestoreLockedMode=true -p:DebugType=None -p:DebugSymbols=false -o $item[1] --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Public desktop publish failed.' }
    }
} finally { $env:MSBuildEnableWorkloadResolver = $previousResolver }
$manifest = Get-Content -LiteralPath (Join-Path $solutionRoot 'models\manifest.json') -Raw | ConvertFrom-Json
$cpuFiles = @($manifest.files | Where-Object { !$_.buildOnly -and !$_.profile })
$gpuFiles = @($manifest.files | Where-Object { $_.path -eq 'llm.cuda.onnx' })
foreach ($group in @(@($gui, $cpuFiles, 'manifest.json'), @($cuda, $gpuFiles, 'cuda-manifest.json'))) {
    $modelTarget = Join-Path $group[0] 'models'
    New-Item -ItemType Directory -Path $modelTarget -Force | Out-Null
    foreach ($entry in $group[1]) {
        $original = Join-Path $ModelDirectory $entry.path
        if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -ine $entry.sha256) { throw "Model hash mismatch: $($entry.path)" }
        $target = Join-Path $modelTarget $entry.path
        New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $original -Destination $target
    }
    @{ formatVersion = 1; sourceCommit = $commit; files = @($group[1]) } | ConvertTo-Json -Depth 8 |
        Set-Content -LiteralPath (Join-Path $modelTarget $group[2]) -Encoding utf8
}
$vcManifest = Get-Content -LiteralPath (Join-Path $VcRuntimeDirectory 'manifest.json') -Raw | ConvertFrom-Json
foreach ($entry in $vcManifest.files) {
    $original = Join-Path $VcRuntimeDirectory $entry.path
    if ((Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash -ine $entry.sha256) { throw "VC runtime hash mismatch: $($entry.path)" }
    Copy-Item -LiteralPath $original -Destination (Join-Path $gui $entry.path)
}
Copy-Item -LiteralPath (Join-Path $solutionRoot 'THIRD_PARTY_NOTICES.md') -Destination $gui
Copy-Item -LiteralPath (Join-Path $solutionRoot 'docs\public-release.md') -Destination (Join-Path $gui 'README.md')
New-Item -ItemType Directory -Path (Join-Path $cuda 'Licenses') -Force | Out-Null
foreach ($name in @('Model-Sources.md', 'Models-Apache-2.0.txt')) {
    Copy-Item -LiteralPath (Join-Path $solutionRoot ('licenses\' + $name)) -Destination (Join-Path $cuda 'Licenses')
}
Copy-Item -LiteralPath (Join-Path $solutionRoot 'docs\public-release.md') -Destination (Join-Path $cuda 'README-CUDA.md')
foreach ($name in @('LICENSE', 'NOTICE')) { Copy-Item -LiteralPath (Join-Path $source $name) -Destination $cuda }
foreach ($directory in @($gui, $studio)) {
    foreach ($file in Get-ChildItem -LiteralPath $directory -File -Recurse) {
        if ($file.Extension -in '.lib', '.pdb') { [IO.File]::Delete($file.FullName) }
    }
}
function Write-FileManifest([string]$directory, [string]$name) {
    $lines = foreach ($file in Get-ChildItem -LiteralPath $directory -File -Recurse | Sort-Object FullName) {
        (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetRelativePath($directory, $file.FullName).Replace('\', '/')
    }
    [IO.File]::WriteAllText((Join-Path $directory $name), ($lines -join [Environment]::NewLine) + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
}
function Directory-HasPrivateFiles([string]$directory) {
    return @(Get-ChildItem -LiteralPath $directory -File -Recurse | Where-Object {
        $_.Extension -in '.wav', '.mp3', '.flac', '.pcm', '.pfx', '.pem', '.key' -or
        $_.Name -in 'key.txt', 'credentials.dat', 'settings.json', 'voices.json', 'recent.json', 'reference-updates.json' -or
        $_.Name -in 'cudart64_12.dll', 'cublas64_12.dll', 'cublasLt64_12.dll'
    }).Count -gt 0
}
foreach ($directory in @($gui, $studio, $cuda)) {
    if (Directory-HasPrivateFiles $directory) { throw 'Public artifact includes private files.' }
}
Write-FileManifest $gui 'SHA256SUMS.txt'
Write-FileManifest $studio 'SHA256SUMS.txt'
Write-FileManifest $cuda 'CUDA-SHA256SUMS.txt'
foreach ($item in @(@($gui, "$guiName.zip"), @($studio, "$studioName.zip"), @($cuda, "TBDVoice-CUDA-Model-$guiVersion.zip"))) {
    $zipPath = Join-Path $output $item[1]
    Write-Output "Compressing $($item[1])"
    [IO.Compression.ZipFile]::CreateFromDirectory($item[0], $zipPath, [IO.Compression.CompressionLevel]::Optimal, $true)
    if ((Get-Item -LiteralPath $zipPath).Length -ge 2GB) { throw 'Release asset exceeds GitHub 2 GiB limit.' }
}
Push-Location $source
try {
    $env:TBDVOICE_WHEEL_OUTPUT = $output
    & $Python -c 'import os,setuptools.build_meta as build; print(build.build_wheel(os.environ["TBDVOICE_WHEEL_OUTPUT"]))' *> (Join-Path $stage 'wheel-build.log')
    if ($LASTEXITCODE -ne 0) { throw 'CLI wheel build failed.' }
} finally { Remove-Item Env:TBDVOICE_WHEEL_OUTPUT -ErrorAction SilentlyContinue; Pop-Location }
$checksums = foreach ($file in Get-ChildItem -LiteralPath $output -File | Sort-Object Name) {
    (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $file.Name
}
[IO.File]::WriteAllText((Join-Path $output 'SHA256SUMS.txt'), ($checksums -join [Environment]::NewLine) + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
@{ sourceCommit = $commit; source = $source; gui = $gui; studio = $studio; cuda = $cuda; output = $output } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'build.json') -Encoding utf8
Write-Output "Build record: $stage\build.json"
Write-Output "Release assets: $output"
