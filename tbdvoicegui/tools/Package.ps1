[CmdletBinding()]
param([string]$PublishDirectory, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (!$PublishDirectory) { $PublishDirectory = Join-Path $projectRoot 'artifacts\win-x64' }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $projectRoot 'artifacts\packages' }
$source = (Resolve-Path -LiteralPath $PublishDirectory).Path
$runtime = Get-Content -LiteralPath (Join-Path $source 'TBDVoice.runtimeconfig.json') -Raw | ConvertFrom-Json
if (!$runtime.runtimeOptions.includedFrameworks) { throw 'Package a self-contained publish with the .NET runtime included.' }
$version = (Get-Item -LiteralPath (Join-Path $source 'TBDVoice.exe')).VersionInfo.ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a release version on TBDVoice.exe.' }
$packageName = "TBDVoice-$version-win-x64"
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$destination = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path ($packageName + '.zip')
if (Test-Path -LiteralPath $destination) { throw "Package already exists: $destination" }
$temporary = $destination + '.partial'
if (Test-Path -LiteralPath $temporary) { throw "Unfinished package already exists: $temporary" }
$files = @(Get-ChildItem -LiteralPath $source -File -Recurse | Where-Object { $_.Extension -notin '.pdb', '.lib' } | Sort-Object FullName)
$hashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
$sizes = [Collections.Generic.Dictionary[string,long]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($source, $file.FullName).Replace('\', '/')
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked package file is not permitted: $relative" }
    if ($relative -match '(^|/)(credentials\.dat|settings\.json|voices\.json|\.env[^/]*|onnxruntime_profile[^/]*|SHA256SUMS\.txt)$') {
        throw "User data or development output in publish: $relative"
    }
    $hashes.Add($relative, (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant())
    $sizes.Add($relative, $file.Length)
}
foreach ($required in @('TBDVoice.exe', 'TBDVoice.dll', 'TBDVoice.Core.dll', 'coreclr.dll', 'hostfxr.dll', 'PresentationFramework.dll',
    'onnxruntime.dll', 'onnxruntime_providers_cuda.dll', 'onnxruntime_providers_shared.dll', 'README.md', 'THIRD_PARTY_NOTICES.md',
    'native/cuda/CUDA-EULA.html', 'native/vcruntime/Redist.txt', 'Assets/Lucide/LICENSE', 'LICENSE', 'NOTICE',
    'roles/bronya/role.json', 'roles/march-7th/role.json')) {
    if (!$hashes.ContainsKey($required)) { throw "Missing portable package dependency: $required" }
}
foreach ($manifestPath in @('models/manifest.json', 'native/cuda/manifest.json', 'native/vcruntime/manifest.json')) {
    $manifest = Get-Content -LiteralPath (Join-Path $source $manifestPath) -Raw | ConvertFrom-Json
    foreach ($entry in $manifest.files) {
        if ($entry.buildOnly) { throw "Build-only model must not be shipped: $($entry.path)" }
        $prefix = switch ($manifestPath) { 'models/manifest.json' { 'models/' } 'native/cuda/manifest.json' { 'native/cuda/' } default { '' } }
        $path = $prefix + $entry.path.Replace('\', '/')
        if (!$hashes.ContainsKey($path) -or $hashes[$path] -ine $entry.sha256) { throw "Manifest checksum mismatch: $path" }
    }
}
Write-Output "Verified $($files.Count) published files and all model/native runtime manifests."
$encoding = [Text.UTF8Encoding]::new($false)
$lines = foreach ($path in ($hashes.Keys | Sort-Object)) { $hashes[$path] + '  ' + $path }
$checksumText = ($lines -join "`n") + "`n"
$checksumBytes = $encoding.GetBytes($checksumText)
try {
    $archive = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($source, $file.FullName).Replace('\', '/')
            if ($file.Length -gt 100MB) { Write-Output "Compressing $relative" }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "$packageName/$relative", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
        $entry = $archive.CreateEntry("$packageName/SHA256SUMS.txt")
        $stream = $entry.Open()
        try { $stream.Write($checksumBytes, 0, $checksumBytes.Length) } finally { $stream.Dispose() }
    } finally { $archive.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($temporary)
    try {
        if ($archive.Entries.Count -ne $files.Count + 1) { throw 'ZIP entry count mismatch.' }
        foreach ($entry in $archive.Entries) {
            $relative = $entry.FullName.Substring($packageName.Length + 1)
            $stream = $entry.Open()
            try { $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
            finally { $stream.Dispose() }
            if ($relative -eq 'SHA256SUMS.txt') {
                $expected = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($checksumBytes)).ToLowerInvariant()
            } else {
                $expected = $hashes[$relative]
                if ($entry.Length -ne $sizes[$relative]) { throw "ZIP size mismatch: $relative" }
            }
            if ($actual -ne $expected) { throw "ZIP content checksum mismatch: $relative" }
        }
    } finally { $archive.Dispose() }
    [IO.File]::Move($temporary, $destination)
} finally { if (Test-Path -LiteralPath $temporary) { [IO.File]::Delete($temporary) } }
$archiveHash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($destination + '.sha256', $archiveHash + '  ' + [IO.Path]::GetFileName($destination) + "`n", $encoding)
Write-Output "Verified every compressed file against its SHA-256."
[pscustomobject]@{ Archive = $destination; Bytes = (Get-Item -LiteralPath $destination).Length; Files = $files.Count + 1; Sha256 = $archiveHash } | ConvertTo-Json
