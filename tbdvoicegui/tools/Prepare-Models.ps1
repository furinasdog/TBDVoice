[CmdletBinding()]
param([switch]$CheckOnly, [switch]$IncludeCuda)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$modelRoot = Join-Path $projectRoot 'models'
$manifest = Get-Content -LiteralPath (Join-Path $modelRoot 'manifest.json') -Raw | ConvertFrom-Json
foreach ($entry in $manifest.files) {
    if ($entry.profile -eq 'cuda' -and !$IncludeCuda) { continue }
    $target = Join-Path $modelRoot $entry.path
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ine $entry.sha256) {
            throw "Model checksum mismatch: $target. Existing files are never overwritten."
        }
        Write-Output "Verified $($entry.path)"
        continue
    }
    if ($CheckOnly) { throw "Missing model: $target" }
    if ($entry.generatedFrom) {
        $python = Get-Command python -ErrorAction SilentlyContinue
        if (!$python) { throw 'CUDA graph preparation requires an existing Python with onnx==1.21.0. The GUI itself does not use Python.' }
        & $python.Source -c 'import onnx; assert onnx.__version__ == "1.21.0", "onnx==1.21.0 required"'
        if ($LASTEXITCODE -ne 0) { throw 'CUDA graph preparation requires onnx==1.21.0.' }
        & $python.Source (Join-Path $projectRoot $entry.builder)
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $target).Hash -ine $entry.sha256) { throw 'Generated CUDA model checksum mismatch.' }
        continue
    }
    New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
    $temporary = $target + '.' + [guid]::NewGuid().ToString('N') + '.download'
    try {
        $curl = Get-Command curl.exe -ErrorAction SilentlyContinue
        if ($curl) {
            $url = if ($entry.url -like 'https://huggingface.co/*') { $entry.url + '?download=true' } else { $entry.url }
            & $curl.Source --location --fail --retry 2 --connect-timeout 30 --output $temporary $url
            if ($LASTEXITCODE -ne 0) { throw "Model download failed: $($entry.path)" }
        } else { Invoke-WebRequest -Uri $entry.url -OutFile $temporary -ConnectionTimeoutSeconds 30 }
        if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ine $entry.sha256) { throw "Downloaded model checksum mismatch: $($entry.path)" }
        Move-Item -LiteralPath $temporary -Destination $target
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    }
}
