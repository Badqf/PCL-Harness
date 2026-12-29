# Regression tests for embedded resource GZip compression and lossless icon.ico optimization.
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\resource-compression.tests.ps1
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$projDir = Join-Path $repoRoot 'Plain Craft Launcher 2'
$exePath = Join-Path $projDir 'bin\PCL Harness.exe'
$resDir = Join-Path $projDir 'Resources'
$pclcsBin = Join-Path $repoRoot 'PCLCS\bin'

if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Built executable not found: $exePath"
}

$script:passed = 0
$script:failed = 0

function Check([string]$name, [scriptblock]$body) {
    try {
        & $body
        $script:passed++
        Write-Host ("  PASS  " + $name) -ForegroundColor DarkGray
    } catch {
        $script:failed++
        Write-Host ("  FAIL  " + $name + " -> " + $_.Exception.Message) -ForegroundColor Red
    }
}

function Assert-True([bool]$cond, [string]$msg) {
    if (-not $cond) { throw $msg }
}

function Get-BytesSha256([byte[]]$bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        return ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Decompress-Gzip([byte[]]$gzBytes) {
    $inMs = New-Object IO.MemoryStream(,$gzBytes)
    try {
        $gz = New-Object IO.Compression.GZipStream($inMs, [IO.Compression.CompressionMode]::Decompress)
        try {
            $outMs = New-Object IO.MemoryStream
            try {
                $gz.CopyTo($outMs)
                return $outMs.ToArray()
            } finally {
                $outMs.Dispose()
            }
        } finally {
            $gz.Dispose()
        }
    } finally {
        $inMs.Dispose()
    }
}

$compressedSpecs = @(
    @{ Key = 'CacheCow.Client';            Src = (Join-Path $resDir 'CacheCow.Client.dll');            Managed = $true },
    @{ Key = 'CacheCow.Client.FileStore';  Src = (Join-Path $resDir 'CacheCow.Client.FileStore.dll');  Managed = $true },
    @{ Key = 'CacheCow.Common';            Src = (Join-Path $resDir 'CacheCow.Common.dll');            Managed = $true },
    @{ Key = 'ThrottleDebounce';           Src = (Join-Path $resDir 'ThrottleDebounce.dll');           Managed = $true },
    @{ Key = 'Custom';                     Src = (Join-Path $resDir 'Custom.xaml');                    Managed = $false },
    @{ Key = 'Imazen.WebP';                Src = (Join-Path $resDir 'Imazen.WebP.dll');                Managed = $true },
    @{ Key = 'libwebp64';                  Src = (Join-Path $resDir 'libwebp64.dll');                  Managed = $false },
    @{ Key = 'MeloongCore';                Src = (Join-Path $pclcsBin 'MeloongCore.dll');              Managed = $true },
    @{ Key = 'MeloongCore.Wpf';            Src = (Join-Path $pclcsBin 'MeloongCore.Wpf.dll');          Managed = $true },
    @{ Key = 'Microsoft.Win32.Registry';   Src = (Join-Path $pclcsBin 'Microsoft.Win32.Registry.dll'); Managed = $true },
    @{ Key = 'NAudio';                     Src = (Join-Path $resDir 'NAudio.dll');                     Managed = $true },
    @{ Key = 'Newtonsoft.Json';            Src = (Join-Path $resDir 'Newtonsoft.Json.dll');            Managed = $true },
    @{ Key = 'Ookii.Dialogs.Wpf';          Src = (Join-Path $resDir 'Ookii.Dialogs.Wpf.dll');          Managed = $true },
    @{ Key = 'PCLCS';                      Src = (Join-Path $pclcsBin 'PCLCS.dll');                    Managed = $true },
    @{ Key = 'System.Net.Http.Formatting'; Src = (Join-Path $resDir 'System.Net.Http.Formatting.dll'); Managed = $true }
)

$rawSpecs = @(
    @{ Key = 'Help';           Src = (Join-Path $resDir 'Help.zip') },
    @{ Key = 'ForgeInstaller'; Src = (Join-Path $resDir 'forge-installer.jar') },
    @{ Key = 'Transformer';    Src = (Join-Path $resDir 'transformer.jar') }
)

Write-Host '[resource-compression-tests]' -ForegroundColor Cyan

$exeBytes = [IO.File]::ReadAllBytes($exePath)
$asm = [Reflection.Assembly]::Load($exeBytes)

$resStream = $asm.GetManifestResourceStream('PCL.Resources.resources')
Assert-True ($null -ne $resStream) 'PCL.Resources.resources stream missing'
$resMap = @{}
$rr = New-Object Resources.ResourceReader($resStream)
try {
    foreach ($entry in $rr) {
        $resMap[[string]$entry.Key] = [byte[]]$entry.Value
    }
} finally {
    $rr.Close()
    $resStream.Dispose()
}

Check 'T1: EXE size is under 5,000,000 bytes' {
    Assert-True ($exeBytes.Length -lt 5000000) ("exe too large: " + $exeBytes.Length + " bytes")
}

Check 'T2: PCL.Resources.resources contains exactly the 18 expected keys' {
    Assert-True ($resMap.Count -eq 18) ("expected 18 keys, got " + $resMap.Count)
    foreach ($s in $compressedSpecs) {
        Assert-True ($resMap.ContainsKey($s.Key)) ("missing compressed key: " + $s.Key)
    }
    foreach ($s in $rawSpecs) {
        Assert-True ($resMap.ContainsKey($s.Key)) ("missing raw key: " + $s.Key)
    }
}

Check 'T3: All 15 compressed entries are GZip, smaller than source, and match source SHA-256' {
    foreach ($s in $compressedSpecs) {
        $stored = $resMap[$s.Key]
        $orig = [IO.File]::ReadAllBytes($s.Src)
        Assert-True ($stored.Length -ge 2 -and $stored[0] -eq 0x1F -and $stored[1] -eq 0x8B) ("not GZip magic: " + $s.Key)
        Assert-True ($stored.Length -lt $orig.Length) ("compressed not smaller than source: " + $s.Key)
        $inflated = Decompress-Gzip $stored
        $h1 = Get-BytesSha256 $inflated
        $h2 = Get-BytesSha256 $orig
        Assert-True ($h1 -eq $h2) ("SHA-256 mismatch after inflate: " + $s.Key)
    }
}

Check 'T4: All 3 ZIP/JAR entries remain raw PK archives matching source SHA-256' {
    foreach ($s in $rawSpecs) {
        $stored = $resMap[$s.Key]
        $orig = [IO.File]::ReadAllBytes($s.Src)
        Assert-True ($stored.Length -ge 2 -and $stored[0] -eq 0x50 -and $stored[1] -eq 0x4B) ("not PK magic: " + $s.Key)
        Assert-True ((Get-BytesSha256 $stored) -eq (Get-BytesSha256 $orig)) ("SHA-256 mismatch: " + $s.Key)
    }
}

Check 'T5: All 13 managed assemblies have MZ header and pass ReflectionOnlyLoad' {
    foreach ($s in ($compressedSpecs | Where-Object { $_.Managed })) {
        $inflated = [byte[]](Decompress-Gzip $resMap[$s.Key])
        Assert-True ($inflated.Length -ge 2 -and $inflated[0] -eq 0x4D -and $inflated[1] -eq 0x5A) ("not PE MZ header: " + $s.Key)
        $loaded = [Reflection.Assembly]::ReflectionOnlyLoad($inflated)
        Assert-True ($null -ne $loaded) ("ReflectionOnlyLoad returned null: " + $s.Key)
    }
}

Check 'T6: Application.DecompressResourceIfGzip handles null, empty, short, non-gzip, and real gzip' {
    $appType = $asm.GetType('PCL.Application', $true)
    $mi = $appType.GetMethod('DecompressResourceIfGzip', [Reflection.BindingFlags]::NonPublic -bor [Reflection.BindingFlags]::Public -bor [Reflection.BindingFlags]::Static)
    Assert-True ($null -ne $mi) 'DecompressResourceIfGzip method not found'

    $delegateType = [type]'System.Func`2[[System.Byte[]],[System.Byte[]]]'
    $fn = [Delegate]::CreateDelegate($delegateType, $mi)

    $rNull = $fn.Invoke($null)
    Assert-True ($null -eq $rNull) 'null input must return null'

    $empty = New-Object byte[] 0
    $rEmpty = $fn.Invoke($empty)
    Assert-True ($rEmpty.Length -eq 0) 'empty input must return empty'

    $one = [byte[]]@(0x1F)
    $rOne = $fn.Invoke($one)
    Assert-True ($rOne.Length -eq 1 -and $rOne[0] -eq 0x1F) '1-byte input must pass through unchanged'

    $pk = [Text.Encoding]::ASCII.GetBytes('PKhello')
    $rPk = $fn.Invoke($pk)
    Assert-True ((Get-BytesSha256 $rPk) -eq (Get-BytesSha256 $pk)) 'non-gzip PK input must pass through unchanged'

    $mz = [Text.Encoding]::ASCII.GetBytes('MZworld')
    $rMz = $fn.Invoke($mz)
    Assert-True ((Get-BytesSha256 $rMz) -eq (Get-BytesSha256 $mz)) 'non-gzip MZ input must pass through unchanged'

    $sample = [Text.Encoding]::UTF8.GetBytes('PCL-Harness-GZip-Check-' * 20)
    $ms = New-Object IO.MemoryStream
    $gz = New-Object IO.Compression.GZipStream($ms, [IO.Compression.CompressionLevel]::Optimal, $true)
    $gz.Write($sample, 0, $sample.Length)
    $gz.Dispose()
    $sampleGz = $ms.ToArray()
    $ms.Dispose()
    $rSample = $fn.Invoke($sampleGz)
    Assert-True ((Get-BytesSha256 $rSample) -eq (Get-BytesSha256 $sample)) 'valid gzip sample must round-trip identically'

    $realPclcs = $fn.Invoke($resMap['PCLCS'])
    $diskPclcs = [IO.File]::ReadAllBytes((Join-Path $pclcsBin 'PCLCS.dll'))
    Assert-True ((Get-BytesSha256 $realPclcs) -eq (Get-BytesSha256 $diskPclcs)) 'real PCLCS resource must match PCLCS.dll'

    $corrupt = [byte[]]@(0x1F, 0x8B, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00)
    $threwInvalid = $false
    try {
        [void]$fn.Invoke($corrupt)
    } catch {
        if ($_.Exception -is [IO.InvalidDataException] -or ($_.Exception.InnerException -is [IO.InvalidDataException])) {
            $threwInvalid = $true
        } else {
            throw
        }
    }
    Assert-True $threwInvalid 'corrupted gzip payload must throw InvalidDataException'
}

Check 'T7: icon.ico on disk and inside .g.resources decode cleanly with WPF and System.Drawing.Icon across sizes' {
    Add-Type -AssemblyName PresentationCore
    Add-Type -AssemblyName System.Drawing

    $diskIco = [IO.File]::ReadAllBytes((Join-Path $projDir 'Images\icon.ico'))
    $gStream = $asm.GetManifestResourceStream('Plain Craft Launcher 2.g.resources')
    Assert-True ($null -ne $gStream) 'Plain Craft Launcher 2.g.resources stream missing'
    $embIco = $null
    $grr = New-Object Resources.ResourceReader($gStream)
    try {
        foreach ($entry in $grr) {
            if ([string]$entry.Key -eq 'images/icon.ico') {
                if ($entry.Value -is [IO.Stream]) {
                    $tms = New-Object IO.MemoryStream
                    $entry.Value.CopyTo($tms)
                    $embIco = $tms.ToArray()
                    $tms.Dispose()
                } else {
                    $embIco = [byte[]]$entry.Value
                }
                break
            }
        }
    } finally {
        $grr.Close()
        $gStream.Dispose()
    }
    Assert-True ($null -ne $embIco) 'images/icon.ico missing in .g.resources'
    Assert-True ((Get-BytesSha256 $diskIco) -eq (Get-BytesSha256 $embIco)) 'embedded icon.ico differs from disk'

    foreach ($icoBytes in @(@{ Name = 'disk'; Data = $diskIco }, @{ Name = 'embedded'; Data = $embIco })) {
        $ms = New-Object IO.MemoryStream(,$icoBytes.Data)
        try {
            $dec = New-Object Windows.Media.Imaging.IconBitmapDecoder(
                $ms,
                [Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
                [Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
            Assert-True ($dec.Frames.Count -eq 13) ("expected 13 frames for " + $icoBytes.Name + ", got " + $dec.Frames.Count)
            foreach ($needSize in @(64, 96, 128, 256)) {
                $fr = $dec.Frames | Where-Object { $_.PixelWidth -eq $needSize -and $_.PixelHeight -eq $needSize } | Select-Object -First 1
                Assert-True ($null -ne $fr) ("missing ${needSize}x${needSize} frame in " + $icoBytes.Name)
                $stride = $fr.PixelWidth * 4
                $px = New-Object byte[] ($stride * $fr.PixelHeight)
                $fr.CopyPixels($px, $stride, 0)
                $hasAlpha = $false
                for ($k = 3; $k -lt $px.Length; $k += 4) {
                    if ($px[$k] -gt 0) { $hasAlpha = $true; break }
                }
                Assert-True $hasAlpha ("all-transparent alpha in ${needSize}x${needSize} frame of " + $icoBytes.Name)
            }
        } finally {
            $ms.Dispose()
        }

        foreach ($iconSz in @(16, 32, 48, 64, 96, 128)) {
            $gms = New-Object IO.MemoryStream(,$icoBytes.Data)
            try {
                $gIcon = New-Object Drawing.Icon($gms, $iconSz, $iconSz)
                try {
                    $bmp = $gIcon.ToBitmap()
                    try {
                        Assert-True ($bmp.Width -gt 0 -and $bmp.Height -gt 0) ("empty bitmap for ${iconSz}px in " + $icoBytes.Name)
                    } finally {
                        $bmp.Dispose()
                    }
                } finally {
                    $gIcon.Dispose()
                }
            } finally {
                $gms.Dispose()
            }
        }
    }
}

Write-Host ''
Write-Host ("Passed: {0}, Failed: {1}" -f $script:passed, $script:failed)
if ($script:failed -eq 0) {
    Write-Host '[resource-compression-tests] ALL PASS' -ForegroundColor Green
    exit 0
}
exit 1
