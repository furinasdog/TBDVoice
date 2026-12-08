[CmdletBinding()]
param([string]$LibraryDirectory, [string]$RedistributionNotice, [switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$output = Join-Path $projectRoot 'native\vcruntime'
$manifestPath = Join-Path $output 'manifest.json'
$required = @('concrt140.dll', 'msvcp140.dll', 'msvcp140_1.dll', 'msvcp140_2.dll',
    'msvcp140_atomic_wait.dll', 'msvcp140_codecvt_ids.dll', 'vccorlib140.dll',
    'vcruntime140.dll', 'vcruntime140_1.dll', 'vcruntime140_threads.dll')
if ($CheckOnly) {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    foreach ($name in $required) {
        $entry = $manifest.files | Where-Object { $_.path -eq $name }
        if (!$entry -or (Get-FileHash -LiteralPath (Join-Path $output $name)).Hash -ine $entry.sha256) {
            throw "VC runtime checksum mismatch or missing file: $name"
        }
    }
    if (!(Test-Path -LiteralPath (Join-Path $output 'Redist.txt'))) { throw 'VC redistribution notice is missing.' }
    Write-Output 'Verified app-local Visual C++ runtime.'
    return
}
if (!$LibraryDirectory -or !$RedistributionNotice) {
    throw 'Specify an existing Visual Studio x64 release CRT redistributable directory and its Redist.txt. No tools are downloaded.'
}
$source = (Resolve-Path -LiteralPath $LibraryDirectory).Path
if ($source -notmatch '[\\/]x64[\\/]Microsoft\.VC\d+\.CRT$') {
    throw 'Use the x64 release CRT directory under Visual Studio VC/Redist/MSVC, not system or debug DLLs.'
}
$notice = (Resolve-Path -LiteralPath $RedistributionNotice).Path
foreach ($name in $required) {
    if (!(Test-Path -LiteralPath (Join-Path $source $name))) { throw "Missing VC runtime: $name" }
}
New-Item -ItemType Directory -Force -Path $output | Out-Null
$files = foreach ($name in $required) {
    $original = Join-Path $source $name
    $hash = (Get-FileHash -LiteralPath $original -Algorithm SHA256).Hash.ToLowerInvariant()
    $target = Join-Path $output $name
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target).Hash -ine $hash) { throw "Existing VC runtime differs: $target" }
    } else { Copy-Item -LiteralPath $original -Destination $target }
    @{ path = $name; sha256 = $hash; version = (Get-Item -LiteralPath $original).VersionInfo.FileVersion }
}
Copy-Item -LiteralPath $notice -Destination (Join-Path $output 'Redist.txt') -Force
@{ formatVersion = 1; vendor = 'Microsoft'; architecture = 'x64'; files = @($files) } |
    ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8
Write-Output "Prepared app-local VC runtime: $output"
