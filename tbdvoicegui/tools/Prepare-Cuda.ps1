[CmdletBinding()]
param([string]$LibraryDirectory, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$output = Join-Path $projectRoot 'native\cuda'
$manifestPath = Join-Path $output 'manifest.json'
$required = @('cudart64_12.dll', 'cublasLt64_12.dll', 'cublas64_12.dll')
if ($CheckOnly) {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    foreach ($name in $required) {
        $entry = $manifest.files | Where-Object { $_.path -eq $name }
        if (!$entry -or (Get-FileHash -LiteralPath (Join-Path $output $name)).Hash -ine $entry.sha256) { throw "CUDA runtime checksum mismatch or missing file: $name" }
        Write-Output "Verified CUDA $name"
    }
    if (!(Test-Path -LiteralPath (Join-Path $output 'CUDA-EULA.html'))) { throw 'CUDA license is missing.' }
    return
}
if (!$LibraryDirectory) { throw 'Specify an existing CUDA 12.8+ runtime directory with -LibraryDirectory. No toolkit is downloaded or installed.' }
$source = (Resolve-Path -LiteralPath $LibraryDirectory).Path
foreach ($name in $required) { if (!(Test-Path -LiteralPath (Join-Path $source $name))) { throw "Missing CUDA 12 library: $name" } }
New-Item -ItemType Directory -Force -Path $output | Out-Null
$files = foreach ($name in $required) {
    $original = Join-Path $source $name
    $hash = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash.ToLowerInvariant()
    $target = Join-Path $output $name
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target).Hash -ine $hash) { throw "Existing CUDA library differs: $target. It was not overwritten." }
    } else { Copy-Item -LiteralPath $original -Destination $target }
    @{ path = $name; sha256 = $hash; version = (Get-Item -LiteralPath $original).VersionInfo.FileVersion }
}
$licenseUrl = 'https://docs.nvidia.com/cuda/archive/12.8.1/eula/index.html'
$license = Join-Path $output 'CUDA-EULA.html'
if (!(Test-Path -LiteralPath $license)) { Invoke-WebRequest -Uri $licenseUrl -OutFile $license -ConnectionTimeoutSeconds 30 }
@{ formatVersion = 1; vendor = 'NVIDIA'; cuda = '12.8'; license = $licenseUrl; files = @($files) } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8
Write-Output "Prepared CUDA runtime: $output"
