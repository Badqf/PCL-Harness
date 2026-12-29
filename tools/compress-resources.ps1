# Compresses embedded DLL and text resources referenced by Resources.resx into
# Plain Craft Launcher 2\obj\CompressedRes\*.gz using deterministic GZip (Optimal).
# Runtime decompression is handled by Application.DecompressResourceIfGzip with
# pure .NET BCL types (zero dependency on MeloongCore or embedded assemblies).
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$projDir = Join-Path $repoRoot 'Plain Craft Launcher 2'
$resDir = Join-Path $projDir 'Resources'
$pclcsBin = Join-Path $repoRoot 'PCLCS\bin'
$outDir = Join-Path $projDir 'obj\CompressedRes'

$items = @(
    @{ Source = (Join-Path $resDir 'CacheCow.Client.dll');            OutName = 'CacheCow.Client.dll.gz' },
    @{ Source = (Join-Path $resDir 'CacheCow.Client.FileStore.dll');  OutName = 'CacheCow.Client.FileStore.dll.gz' },
    @{ Source = (Join-Path $resDir 'CacheCow.Common.dll');            OutName = 'CacheCow.Common.dll.gz' },
    @{ Source = (Join-Path $resDir 'ThrottleDebounce.dll');           OutName = 'ThrottleDebounce.dll.gz' },
    @{ Source = (Join-Path $resDir 'Custom.xaml');                    OutName = 'Custom.xaml.gz' },
    @{ Source = (Join-Path $resDir 'Imazen.WebP.dll');                OutName = 'Imazen.WebP.dll.gz' },
    @{ Source = (Join-Path $resDir 'libwebp64.dll');                  OutName = 'libwebp64.dll.gz' },
    @{ Source = (Join-Path $resDir 'NAudio.dll');                     OutName = 'NAudio.dll.gz' },
    @{ Source = (Join-Path $resDir 'Newtonsoft.Json.dll');            OutName = 'Newtonsoft.Json.dll.gz' },
    @{ Source = (Join-Path $resDir 'Ookii.Dialogs.Wpf.dll');          OutName = 'Ookii.Dialogs.Wpf.dll.gz' },
    @{ Source = (Join-Path $resDir 'System.Net.Http.Formatting.dll'); OutName = 'System.Net.Http.Formatting.dll.gz' },
    @{ Source = (Join-Path $pclcsBin 'MeloongCore.dll');              OutName = 'MeloongCore.dll.gz' },
    @{ Source = (Join-Path $pclcsBin 'MeloongCore.Wpf.dll');          OutName = 'MeloongCore.Wpf.dll.gz' },
    @{ Source = (Join-Path $pclcsBin 'Microsoft.Win32.Registry.dll'); OutName = 'Microsoft.Win32.Registry.dll.gz' },
    @{ Source = (Join-Path $pclcsBin 'PCLCS.dll');                    OutName = 'PCLCS.dll.gz' }
)

if (-not (Test-Path -LiteralPath $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

$expectedNames = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($item in $items) {
    [void]$expectedNames.Add($item.OutName)
}
foreach ($stale in (Get-ChildItem -LiteralPath $outDir -Filter '*.gz' -File -ErrorAction SilentlyContinue)) {
    if (-not $expectedNames.Contains($stale.Name)) {
        Remove-Item -LiteralPath $stale.FullName -Force
    }
}

$totalRaw = 0L
$totalGz = 0L
$updated = 0

foreach ($item in $items) {
    $srcPath = $item.Source
    if (-not (Test-Path -LiteralPath $srcPath)) {
        throw "Missing resource source file: $srcPath"
    }
    $rawBytes = [IO.File]::ReadAllBytes($srcPath)
    $ms = New-Object IO.MemoryStream
    try {
        $gz = New-Object IO.Compression.GZipStream($ms, [IO.Compression.CompressionLevel]::Optimal, $true)
        try {
            $gz.Write($rawBytes, 0, $rawBytes.Length)
        } finally {
            $gz.Dispose()
        }
        $gzBytes = $ms.ToArray()
    } finally {
        $ms.Dispose()
    }

    if ($gzBytes.Length -lt 2 -or $gzBytes[0] -ne 0x1F -or $gzBytes[1] -ne 0x8B) {
        throw "Invalid GZip payload generated for: $srcPath"
    }

    $dstPath = Join-Path $outDir $item.OutName
    $needWrite = $true
    if (Test-Path -LiteralPath $dstPath) {
        $existing = [IO.File]::ReadAllBytes($dstPath)
        if ($existing.Length -eq $gzBytes.Length -and [System.Linq.Enumerable]::SequenceEqual([byte[]]$existing, [byte[]]$gzBytes)) {
            $needWrite = $false
        }
    }
    if ($needWrite) {
        [IO.File]::WriteAllBytes($dstPath, $gzBytes)
        $updated++
    }

    $totalRaw += $rawBytes.Length
    $totalGz += $gzBytes.Length
}

$rawKb = [math]::Round($totalRaw / 1024.0, 1)
$gzKb = [math]::Round($totalGz / 1024.0, 1)
$saveKb = [math]::Round(($totalRaw - $totalGz) / 1024.0, 1)
Write-Host ("Compressed {0} embedded resources: {1} KB -> {2} KB (saved {3} KB, updated {4})" -f $items.Count, $rawKb, $gzKb, $saveKb, $updated)
exit 0
