# Update log popup formatting and ordering regression tests.
# Usage: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\tests\update-log.tests.ps1

$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$exe = Join-Path $repo 'Plain Craft Launcher 2\bin\PCL Harness.exe'
$resDir = Join-Path $repo 'Plain Craft Launcher 2\Resources'
$binDir = Join-Path $repo 'Plain Craft Launcher 2\bin'
$formMainPath = Join-Path $repo 'Plain Craft Launcher 2\FormMain.xaml.vb'

if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) {
    Write-Host ('[update-log-tests] missing build output: ' + $exe) -ForegroundColor Red
    exit 1
}

$script:Passed = 0
$script:Failed = 0

function Check([string]$Name, [bool]$Condition, [string]$Detail = '') {
    if ($Condition) {
        $script:Passed++
        Write-Host ('  PASS  ' + $Name) -ForegroundColor Green
    } else {
        $script:Failed++
        Write-Host ('  FAIL  ' + $Name + $(if ($Detail) { ' :: ' + $Detail } else { '' })) -ForegroundColor Red
    }
}

$preloadDirs = @($resDir, $binDir, (Join-Path $repo 'MeloongCore\Shared\bin'), (Join-Path $repo 'PCLCS\bin'))
$loadedNames = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
foreach ($d in $preloadDirs) {
    if (-not (Test-Path -LiteralPath $d)) { continue }
    foreach ($dll in Get-ChildItem -LiteralPath $d -Filter '*.dll' -File -ErrorAction SilentlyContinue) {
        if ($dll.Name -match '^libwebp') { continue }
        $base = [IO.Path]::GetFileNameWithoutExtension($dll.Name)
        if ($loadedNames.Add($base)) {
            try { [void][System.Reflection.Assembly]::LoadFrom($dll.FullName) } catch { }
        }
    }
}

$asm = [System.Reflection.Assembly]::LoadFrom($exe)
$formMainType = $asm.GetType('PCL.FormMain', $true)
$kvType = [Type]::GetType('System.Collections.Generic.KeyValuePair`2[System.Int32,System.String]')
$listType = [Type]::GetType('System.Collections.Generic.List`1').MakeGenericType($kvType)

$fmtMethod = $formMainType.GetMethod('FormatUpdateLogContent', [Reflection.BindingFlags]'NonPublic,Public,Static')
$urlMethod = $formMainType.GetMethod('GetUpdateLogUrl', [Reflection.BindingFlags]'NonPublic,Public,Static')

function New-EntryList([object[]]$Pairs) {
    $list = [Activator]::CreateInstance($listType)
    foreach ($p in $Pairs) {
        $item = [Activator]::CreateInstance($kvType, @([int]$p[0], [string]$p[1]))
        $null = $list.Add($item)
    }
    return ,$list
}

function Invoke-Format($List, [int]$Extra, [int]$Bugs, [bool]$IsSingle) {
    return [string]$fmtMethod.Invoke($null, @($List, $Extra, $Bugs, $IsSingle, 5, 3, 300))
}

$wordNoLog = [string][char]0x6CA1 + [char]0x6709 + [char]0x66F4 + [char]0x65B0 + [char]0x65E5 + [char]0x5FD7
$wordMorePrefix = [string][char]0x53E6 + [char]0x6709 + ' '
$wordItems = [string][char]0x9879 + [char]0x66F4 + [char]0x65B0 + [char]0x4E0E + [char]0x4FEE + [char]0x6539
$wordFixed = [string][char]0x4FEE + [char]0x590D + [char]0x4E86 + ' '
$wordFullLog = [string][char]0x8BE6 + [char]0x89C1 + [char]0x5B8C + [char]0x6574 + [char]0x66F4 + [char]0x65B0 + [char]0x65E5 + [char]0x5FD7

# 1. Single-version upgrade: 4 normal items, sorted descending by weight, no summary row
$list1 = New-EntryList @(
    @(1, 'low-item'),
    @(4, 'high-item'),
    @(2, 'mid-item-a'),
    @(3, 'mid-item-b')
)
$out1 = Invoke-Format $list1 0 0 $true
$lines1 = $out1 -split "`r?`n"
Check 'T1 single-version shows all 4 items by weight without summary' (
    $lines1.Count -eq 4 -and
    $lines1[0].EndsWith('high-item') -and
    $lines1[1].EndsWith('mid-item-b') -and
    $lines1[2].EndsWith('mid-item-a') -and
    $lines1[3].EndsWith('low-item') -and
    (-not $out1.Contains($wordFullLog))
) $out1

# 2. Multi-version upgrade: keeps newest-first order even if older items have higher weight, caps at 5
$list2 = New-EntryList @(
    @(2, 'new-1'),
    @(2, 'new-2'),
    @(2, 'new-3'),
    @(2, 'new-4'),
    @(2, 'new-5'),
    @(5, 'old-high-6'),
    @(4, 'old-high-7')
)
$out2 = Invoke-Format $list2 0 0 $false
$lines2 = $out2 -split "`r?`n"
Check 'T2 multi-version keeps newest-first and caps at 5 with exact remainder' (
    $lines2.Count -eq 6 -and
    $lines2[0].EndsWith('new-1') -and
    $lines2[4].EndsWith('new-5') -and
    (-not $out2.Contains('old-high-6')) -and
    $lines2[5].Contains($wordMorePrefix + '2 ' + $wordItems) -and
    $lines2[5].Contains($wordFullLog)
) $out2

# 3. Soft char budget (300 chars) with minimum 3 items
$longItem = 'A' * 120
$list3 = New-EntryList @(
    @(2, ($longItem + '1')),
    @(2, ($longItem + '2')),
    @(2, ($longItem + '3')),
    @(2, ($longItem + '4')),
    @(2, ($longItem + '5')),
    @(2, ($longItem + '6'))
)
$out3 = Invoke-Format $list3 0 0 $false
$lines3 = $out3 -split "`r?`n"
Check 'T3 soft char budget stops at minimum 3 items and summarizes remaining 3' (
    $lines3.Count -eq 4 -and
    $lines3[0].EndsWith('1') -and
    $lines3[2].EndsWith('3') -and
    $lines3[3].Contains($wordMorePrefix + '3 ' + $wordItems)
) $out3

# 4. Combined hidden items + extra feature count + bug count
$list4 = New-EntryList @(
    @(2, 'i1'),
    @(2, 'i2'),
    @(2, 'i3'),
    @(2, 'i4'),
    @(2, 'i5'),
    @(2, 'i6'),
    @(2, 'i7')
)
$out4 = Invoke-Format $list4 10 4 $false
$lines4 = $out4 -split "`r?`n"
Check 'T4 summary combines hidden items, extra features, and bug count' (
    $lines4.Count -eq 6 -and
    $lines4[5].Contains($wordMorePrefix + '12 ' + $wordItems) -and
    $lines4[5].Contains($wordFixed + '4 ') -and
    $lines4[5].Contains($wordFullLog)
) $out4

# 5. Empty list fallback
$list5 = New-EntryList @()
$out5 = Invoke-Format $list5 0 0 $true
Check 'T5 empty list shows fallback message' ($out5.Contains($wordNoLog)) $out5

# 6. GetUpdateLogUrl and strict descending order in FormMain.xaml.vb Release section
$urlSingle = [string]$urlMethod.Invoke($null, @(504, 505))
$urlMulti = [string]$urlMethod.Invoke($null, @(490, 505))
Check 'T6a GetUpdateLogUrl routes single to /latest and multi to /releases' (
    $urlSingle.EndsWith('/releases/latest') -and
    $urlMulti.EndsWith('/releases') -and
    (-not $urlMulti.EndsWith('/releases/latest'))
) ($urlSingle + ' | ' + $urlMulti)

$srcLines = [IO.File]::ReadAllLines($formMainPath, [Text.Encoding]::UTF8)
$inRelease = $false
$prevVer = [int]::MaxValue
$orderOk = $true
$badOrder = ''
$seen476 = $false
for ($i = 0; $i -lt $srcLines.Length; $i++) {
    $ln = $srcLines[$i]
    if ($ln -match 'If BuildType = BuildTypes\.Release Then') { $inRelease = $true; continue }
    if ($inRelease -and $ln -match '^\s*Else\s*$') { break }
    if ($inRelease -and $ln -match 'If LastVersion < (\d+) Then') {
        $v = [int]$Matches[1]
        if ($v -eq 476) { $seen476 = $true }
        if ($v -ge $prevVer) {
            $orderOk = $false
            $badOrder = ('L' + ($i + 1) + ': ' + $v + ' after ' + $prevVer)
            break
        }
        $prevVer = $v
    }
}
Check 'T6b FormMain Release version blocks are strictly descending including 476' ($orderOk -and $seen476) $badOrder

Write-Host ''
Write-Host ('[update-log-tests] Passed: ' + $script:Passed + ', Failed: ' + $script:Failed) -ForegroundColor $(if ($script:Failed -eq 0) { 'Green' } else { 'Red' })
if ($script:Failed -ne 0) { exit 1 }
exit 0
