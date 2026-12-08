[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '.NET 10 SDK is required.' }
$output = Join-Path $projectRoot 'artifacts\role-studio\win-x64'
$previousResolver = $env:MSBuildEnableWorkloadResolver
try {
    $env:MSBuildEnableWorkloadResolver = 'false'
    & dotnet publish (Join-Path $projectRoot 'src\TBDVoice.RoleStudio\TBDVoice.RoleStudio.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $output --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Role Studio publish failed.' }
} finally { $env:MSBuildEnableWorkloadResolver = $previousResolver }
if (Test-Path -LiteralPath (Join-Path $output 'onnxruntime.dll')) { throw 'Role Studio must not include ONNX Runtime or ASR models.' }
$checks = Join-Path $projectRoot 'artifacts\role-studio\checks'
$process = Start-Process -FilePath (Join-Path $output 'TBDVoice.RoleStudio.exe') -ArgumentList @('--verify', ('"' + $checks + '"')) -WindowStyle Hidden -PassThru -Wait
if ($process.ExitCode -ne 0) { throw "Role Studio verification failed. See $checks\checks.txt" }
$files = @(Get-ChildItem -LiteralPath $output -File -Recurse | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object FullName)
$hashes = foreach ($file in $files) { (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetRelativePath($output, $file.FullName).Replace('\', '/') }
[IO.File]::WriteAllText((Join-Path $output 'SHA256SUMS.txt'), ($hashes -join [Environment]::NewLine) + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
$version = (Get-Item -LiteralPath (Join-Path $output 'TBDVoice.RoleStudio.exe')).VersionInfo.ProductVersion
$name = "TBDVoice.RoleStudio-$version-win-x64"
$destination = Join-Path $projectRoot "artifacts\role-studio\$name.zip"
$temporary = $destination + '.' + [Guid]::NewGuid().ToString('N') + '.partial'
try {
    $zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $output -File -Recurse | Sort-Object FullName)) {
            $relative = [IO.Path]::GetRelativePath($output, $file.FullName).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, "$name/$relative", [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose() }
    [IO.File]::Move($temporary, $destination, $true)
} finally { if (Test-Path -LiteralPath $temporary) { [IO.File]::Delete($temporary) } }
$checksum = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($destination + '.sha256', "$checksum  $name.zip" + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
Write-Output "Executable: $output\TBDVoice.RoleStudio.exe"
Write-Output "Portable ZIP: $destination"
Write-Output "Bytes: $((Get-Item -LiteralPath $destination).Length)"
