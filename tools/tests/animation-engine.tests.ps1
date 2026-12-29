Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$exePath = Join-Path $repoRoot 'Plain Craft Launcher 2\bin\PCL Harness.exe'
$binDir = Split-Path -Parent $exePath

if (-not (Test-Path $exePath)) {
    throw "Build output not found: $exePath"
}

$script:passed = 0
$script:failed = 0

function Assert-True {
    param([bool]$Condition, [string]$Name, [string]$Detail = '')
    if ($Condition) {
        $script:passed++
        Write-Host ("  [PASS] {0}" -f $Name) -ForegroundColor Green
    } else {
        $script:failed++
        Write-Host ("  [FAIL] {0} {1}" -f $Name, $Detail) -ForegroundColor Red
    }
}

function Assert-Near {
    param([double]$Actual, [double]$Expected, [double]$Tolerance, [string]$Name)
    $ok = [Math]::Abs($Actual - $Expected) -le $Tolerance
    Assert-True $ok $Name ("expected=$Expected actual=$Actual tol=$Tolerance")
}

# Preload WPF and project dependencies cleanly before loading PCL Harness.exe
Add-Type -AssemblyName WindowsBase, PresentationCore, PresentationFramework
$resDir = Join-Path $repoRoot 'Plain Craft Launcher 2\Resources'
$corePath = Join-Path $repoRoot 'MeloongCore\Shared\bin\MeloongCore.dll'
$coreWpfPath = Join-Path $repoRoot 'MeloongCore\Wpf\bin\MeloongCore.Wpf.dll'
$pclcsPath = Join-Path $repoRoot 'PCLCS\bin\PCLCS.dll'
$preloadDirs = @($resDir, $binDir, (Split-Path -Parent $corePath), (Split-Path -Parent $coreWpfPath), (Split-Path -Parent $pclcsPath))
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
$coreAsm = [System.Reflection.Assembly]::LoadFrom($corePath)
$asm = [System.Reflection.Assembly]::LoadFrom($exePath)
$null = $coreAsm.GetType('MeloongCore.Main', $true).GetMethod('Init').Invoke($null, @('PCLHarness'))

$bfStatic = [System.Reflection.BindingFlags]::Public -bor [System.Reflection.BindingFlags]::NonPublic -bor [System.Reflection.BindingFlags]::Static
$tAni = $asm.GetType('PCL.ModAnimation', $true)
$tScroll = $asm.GetType('PCL.MyScrollViewer', $true)
$tAniData = $asm.GetType('PCL.ModAnimation+AniData', $true)
$tAniEase = $asm.GetType('PCL.ModAnimation+AniEase', $true)

$mComputeDelta = $tAni.GetMethod('ComputeFrameDeltaMs', $bfStatic)
$mReset = $tAni.GetMethod('ResetEngineStateForTest', $bfStatic)
$mAniStartList = $tAni.GetMethod('AniStart', $bfStatic, $null, @([System.Collections.IList], [string], [bool]), $null)
$mAniStartOne = $tAni.GetMethod('AniStart', $bfStatic, $null, @($tAniData, [string], [bool]), $null)
$mAniStop = $tAni.GetMethod('AniStop', $bfStatic)
$mAniIsRun = $tAni.GetMethod('AniIsRun', $bfStatic)
$mAniTimer = $tAni.GetMethod('AniTimer', $bfStatic)
$mAaCode = $tAni.GetMethod('AaCode', $bfStatic)
$mAaDoubleParam = $tAni.GetMethod('AaDouble', $bfStatic, $null, @([System.Threading.ParameterizedThreadStart], [double], [int], [int], $tAniEase, [bool]), $null)
$fAniGroups = $tAni.GetField('AniGroups', $bfStatic)
$pIsRenderActive = $tAni.GetProperty('IsRenderLoopActive', $bfStatic)

$mScrollTarget = $tScroll.GetMethod('ComputeNextScrollTarget', $bfStatic)
$mScrollDur = $tScroll.GetMethod('ComputeScrollDurationMs', $bfStatic)
$mScrollCancel = $tScroll.GetMethod('ShouldCancelExternalScroll', $bfStatic)
$mPillDur = $tAni.GetMethod('ComputeSlidingPillDurationMs', $bfStatic)
$mPillFrame = $tAni.GetMethod('ComputeSlidingPillFrame', $bfStatic)

function Invoke-AniReset {
    $null = $mReset.Invoke($null, @())
}

Write-Host '=== Animation Engine Regression Tests ==='

# 1. ComputeFrameDeltaMs
Assert-Near ([double]$mComputeDelta.Invoke($null, @(6.944, 100.0))) 6.944 0.0001 'ComputeFrameDeltaMs preserves 144Hz sub-ms delta'
Assert-Near ([double]$mComputeDelta.Invoke($null, @(4.167, 100.0))) 4.167 0.0001 'ComputeFrameDeltaMs preserves 240Hz sub-ms delta'
Assert-Near ([double]$mComputeDelta.Invoke($null, @(0.0, 100.0))) 0.0 0.0001 'ComputeFrameDeltaMs returns 0 for 0'
Assert-Near ([double]$mComputeDelta.Invoke($null, @(-5.0, 100.0))) 0.0 0.0001 'ComputeFrameDeltaMs returns 0 for negative'
Assert-Near ([double]$mComputeDelta.Invoke($null, @([double]::NaN, 100.0))) 0.0 0.0001 'ComputeFrameDeltaMs returns 0 for NaN'
Assert-Near ([double]$mComputeDelta.Invoke($null, @([double]::PositiveInfinity, 100.0))) 0.0 0.0001 'ComputeFrameDeltaMs returns 0 for +Inf'
Assert-Near ([double]$mComputeDelta.Invoke($null, @(500.0, 100.0))) 100.0 0.0001 'ComputeFrameDeltaMs clamps spike to MaxFrameDeltaMs'

# 2. Lifecycle: AniStart -> AniTimer -> AniIsRun -> idle
Invoke-AniReset
$state = @{ sum = 0.0 }
$cbDelta = [System.Threading.ParameterizedThreadStart]{ param($v) $state.sum += [double]$v }
$ani = $mAaDoubleParam.Invoke($null, @($cbDelta, 100.0, 100, 0, $null, $false))
$null = $mAniStartOne.Invoke($null, @($ani, 'life', $false))
Assert-True ([bool]$mAniIsRun.Invoke($null, @('life'))) 'Lifecycle group active after AniStart'
$null = $mAniTimer.Invoke($null, @(50.0))
Assert-True ([bool]$mAniIsRun.Invoke($null, @('life'))) 'Lifecycle group still active mid-way'
Assert-Near $state.sum 50.0 0.01 'Lifecycle progress at 50% linear'
$null = $mAniTimer.Invoke($null, @(50.0))
Assert-True (-not [bool]$mAniIsRun.Invoke($null, @('life'))) 'Lifecycle group removed after completion'
Assert-Near $state.sum 100.0 0.01 'Lifecycle final value exact'
$groups = $fAniGroups.GetValue($null)
Assert-True ($groups.Count -eq 0) 'AniGroups empty after completion'
Assert-True (-not [bool]$pIsRenderActive.GetValue($null, $null)) 'Render loop inactive when idle'

# 3. IsAfter sequential chaining
Invoke-AniReset
$seq = New-Object System.Collections.ArrayList
$c1 = $mAaCode.Invoke($null, @([System.Threading.ThreadStart]{ $null = $seq.Add('first') }, 0, $false))
$c2 = $mAaCode.Invoke($null, @([System.Threading.ThreadStart]{ $null = $seq.Add('second') }, 0, $true))
$list = [System.Collections.IList](New-Object System.Collections.ArrayList)
$null = $list.Add($c1)
$null = $list.Add($c2)
$null = $mAniStartList.Invoke($null, @($list, 'seq', $false))
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True ($seq.Count -eq 1 -and $seq[0] -eq 'first') 'IsAfter blocks second step on first tick'
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True ($seq.Count -eq 2 -and $seq[1] -eq 'second') 'IsAfter runs second step on next tick'

# 4. Same-frame spawn deferral
Invoke-AniReset
$spawnState = @{ childRan = $false }
$childCode = [System.Threading.ThreadStart]{ $spawnState.childRan = $true }
$parentCode = [System.Threading.ThreadStart]{
    $childAni = $mAaCode.Invoke($null, @($childCode, 0, $false))
    $null = $mAniStartOne.Invoke($null, @($childAni, 'child', $false))
}
$parentAni = $mAaCode.Invoke($null, @($parentCode, 0, $false))
$null = $mAniStartOne.Invoke($null, @($parentAni, 'parent', $false))
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True (-not $spawnState.childRan) 'Same-frame spawned group deferred during current tick'
Assert-True ([bool]$mAniIsRun.Invoke($null, @('child'))) 'Same-frame spawned group queued for next tick'
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True $spawnState.childRan 'Same-frame spawned group executes on next tick'

# 5. Re-entrant AniStop of sibling group
Invoke-AniReset
$sibState = @{ siblingRan = $false; err = $null }
$stopperCode = [System.Threading.ThreadStart]{
    $mAniStop.Invoke($null, @('sib'))
}
$sibCode = [System.Threading.ThreadStart]{ $sibState.siblingRan = $true }
$null = $mAniStartOne.Invoke($null, @(($mAaCode.Invoke($null, @($stopperCode, 0, $false))), 'stopper', $false))
$null = $mAniStartOne.Invoke($null, @(($mAaCode.Invoke($null, @($sibCode, 0, $false))), 'sib', $false))
try {
    $null = $mAniTimer.Invoke($null, @(10.0))
} catch {
    $sibState.err = $_.Exception.Message
}
Assert-True ($null -eq $sibState.err) 'Re-entrant sibling AniStop does not throw' ("err=" + $sibState.err)
Assert-True (-not $sibState.siblingRan) 'Stopped sibling does not execute in same tick'

# 6. Re-entrant same-name replacement
Invoke-AniReset
$repState = @{ replacedRan = $false; afterOldRan = $false }
$oldSecond = [System.Threading.ThreadStart]{ $repState.afterOldRan = $true }
$newCode = [System.Threading.ThreadStart]{ $repState.replacedRan = $true }
$oldFirst = [System.Threading.ThreadStart]{
    $null = $mAniStartOne.Invoke($null, @(($mAaCode.Invoke($null, @($newCode, 0, $false))), 'same', $false))
}
$repList = [System.Collections.IList](New-Object System.Collections.ArrayList)
$null = $repList.Add(($mAaCode.Invoke($null, @($oldFirst, 0, $false))))
$null = $repList.Add(($mAaCode.Invoke($null, @($oldSecond, 0, $true))))
$null = $mAniStartList.Invoke($null, @($repList, 'same', $false))
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True ([bool]$mAniIsRun.Invoke($null, @('same'))) 'Old group completion does not remove same-name replacement'
Assert-True (-not $repState.afterOldRan) 'Old group exits immediately after self-replacement'
Assert-True (-not $repState.replacedRan) 'Replacement waits for next tick'
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True $repState.replacedRan 'Replacement executes on next tick'
Assert-True (-not [bool]$mAniIsRun.Invoke($null, @('same'))) 'Replacement removed after completion'

# 7. MyScrollViewer target accumulation & reversal & clamp
Assert-Near ([double]$mScrollTarget.Invoke($null, @(100.0, 220.0, $true, 120.0, 1000.0))) 340.0 0.001 'Scroll target accumulates same-direction delta'
Assert-Near ([double]$mScrollTarget.Invoke($null, @(100.0, 340.0, $true, -120.0, 1000.0))) 0.0 0.001 'Scroll target reverses immediately from CurrentOffset and clamps >= 0'
Assert-Near ([double]$mScrollTarget.Invoke($null, @(100.0, 300.0, $true, -50.0, 1000.0))) 50.0 0.001 'Scroll target reverses from CurrentOffset not stale Target'
Assert-Near ([double]$mScrollTarget.Invoke($null, @(900.0, 950.0, $true, 200.0, 1000.0))) 1000.0 0.001 'Scroll target clamps to MaxOffset'
Assert-Near ([double]$mScrollTarget.Invoke($null, @(0.0, 0.0, $false, 120.0, 0.0))) 0.0 0.001 'Scroll target returns 0 when MaxOffset is 0'

# 8. MyScrollViewer duration scaling
Assert-True ([int]$mScrollDur.Invoke($null, @(20.0)) -eq 150) 'Scroll duration returns 150 for small delta'
$durMed = [int]$mScrollDur.Invoke($null, @(120.0))
Assert-True ($durMed -ge 180 -and $durMed -le 320) 'Scroll duration within [180, 320] for normal wheel step' ("actual=$durMed")
Assert-True ([int]$mScrollDur.Invoke($null, @(5000.0)) -eq 320) 'Scroll duration clamps large jump to 320'

# 8b. MyScrollViewer async ScrollChanged envelope guard
Assert-True (-not [bool]$mScrollCancel.Invoke($null, @(140.0, 100.0, 180.0, $false, 2.0))) 'Async ScrollChanged inside forward envelope does not cancel'
Assert-True (-not [bool]$mScrollCancel.Invoke($null, @(140.0, 180.0, 100.0, $false, 2.0))) 'Async ScrollChanged inside reverse envelope does not cancel'
Assert-True ([bool]$mScrollCancel.Invoke($null, @(140.0, 100.0, 180.0, $true, 2.0))) 'Thumb drag always cancels smooth scroll'
Assert-True ([bool]$mScrollCancel.Invoke($null, @(0.0, 480.0, 500.0, $false, 2.0))) 'Programmatic jump outside envelope cancels smooth scroll'

# 8c. AaDouble callback self-replacement exits dead group cleanly
Invoke-AniReset
$dblState = @{ afterOldRan = $false; replacementRan = $false }
$dblReplCode = [System.Threading.ThreadStart]{ $dblState.replacementRan = $true }
$dblCb = [System.Threading.ParameterizedThreadStart]{
    param($v)
    $null = $mAniStartOne.Invoke($null, @(($mAaCode.Invoke($null, @($dblReplCode, 0, $false))), 'dbl', $false))
}
$dblAfter = [System.Threading.ThreadStart]{ $dblState.afterOldRan = $true }
$dblList = [System.Collections.IList](New-Object System.Collections.ArrayList)
$null = $dblList.Add(($mAaDoubleParam.Invoke($null, @($dblCb, 10.0, 100, 0, $null, $false))))
$null = $dblList.Add(($mAaCode.Invoke($null, @($dblAfter, 0, $true))))
$null = $mAniStartList.Invoke($null, @($dblList, 'dbl', $false))
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True (-not $dblState.afterOldRan) 'AaDouble self-replace skips trailing steps of dead group'
Assert-True ([bool]$mAniIsRun.Invoke($null, @('dbl'))) 'AaDouble self-replace keeps replacement active'
$null = $mAniTimer.Invoke($null, @(10.0))
Assert-True $dblState.replacementRan 'AaDouble replacement executes on next tick'

# 8d. Nonlinear elastic sliding-pill math (snappy ease-out launch)
$pillDurShort = [int]$mPillDur.Invoke($null, @(0.0, 68.0, 76.0, 68.0))
Assert-True ($pillDurShort -ge 180 -and $pillDurShort -le 195) 'Sliding pill short jump duration in [180, 195]' ("actual=$pillDurShort")
$pillDurLong = [int]$mPillDur.Invoke($null, @(0.0, 68.0, 600.0, 68.0))
Assert-True ($pillDurLong -le 235 -and $pillDurLong -gt $pillDurShort) 'Sliding pill long jump duration scales and caps <= 235' ("actual=$pillDurLong")

$fR0 = $mPillFrame.Invoke($null, @(10.0, 68.0, 100.0, 68.0, 0.0, 27.0))
$fR1 = $mPillFrame.Invoke($null, @(10.0, 68.0, 100.0, 68.0, 1.0, 27.0))
Assert-Near ([double]$fR0.Item1) 10.0 0.001 'Pill move right exact start left'
Assert-Near ([double]$fR0.Item2) 68.0 0.001 'Pill move right exact start width'
Assert-Near ([double]$fR1.Item1) 100.0 0.001 'Pill move right exact end left'
Assert-Near ([double]$fR1.Item2) 68.0 0.001 'Pill move right exact end width'

$fL0 = $mPillFrame.Invoke($null, @(100.0, 68.0, 10.0, 68.0, 0.0, 27.0))
$fL1 = $mPillFrame.Invoke($null, @(100.0, 68.0, 10.0, 68.0, 1.0, 27.0))
Assert-Near ([double]$fL0.Item1) 100.0 0.001 'Pill move left exact start left'
Assert-Near ([double]$fL1.Item1) 10.0 0.001 'Pill move left exact end left'

$fR015 = $mPillFrame.Invoke($null, @(10.0, 68.0, 100.0, 68.0, 0.15, 27.0))
$fR029 = $mPillFrame.Invoke($null, @(10.0, 68.0, 100.0, 68.0, 0.29, 27.0))
$fR070 = $mPillFrame.Invoke($null, @(10.0, 68.0, 100.0, 68.0, 0.70, 27.0))
$c0 = 10.0 + 34.0
$c1 = 100.0 + 34.0
$c015 = [double]$fR015.Item1 + [double]$fR015.Item2 * 0.5
$c070 = [double]$fR070.Item1 + [double]$fR070.Item2 * 0.5
Assert-True (($c015 - $c0) -gt ($c1 - $c070)) 'Pill center follows snappy ease-out deceleration' ("d0_15=$($c015-$c0) d70_100=$($c1-$c070)")

Assert-True ([double]$fR029.Item2 -gt 68.0) 'Pill exhibits fluid stretch mid-flight on short jump' ("width=$($fR029.Item2)")
$fLongMid = $mPillFrame.Invoke($null, @(0.0, 68.0, 350.0, 68.0, 0.29, 27.0))
Assert-True (([double]$fLongMid.Item2 - 68.0) -le 42.0) 'Pill excess stretch bounded <= 42px on long jump' ("excess=$([double]$fLongMid.Item2 - 68.0)")

$fROver = $mPillFrame.Invoke($null, @(10.0, 68.0, 100.0, 68.0, 0.65, 27.0))
$overR = ([double]$fROver.Item1 + [double]$fROver.Item2) - (100.0 + 68.0)
Assert-True ($overR -gt 0.0 -and $overR -le 5.0) 'Pill move right subtle bounded overshoot (0 < px <= 5)' ("overR=$overR")

$fLOver = $mPillFrame.Invoke($null, @(100.0, 68.0, 10.0, 68.0, 0.65, 27.0))
$overL = 10.0 - [double]$fLOver.Item1
Assert-True ($overL -gt 0.0 -and $overL -le 5.0) 'Pill move left subtle bounded overshoot (0 < px <= 5)' ("overL=$overL")

$fStat = $mPillFrame.Invoke($null, @(20.0, 68.0, 20.0, 68.0, 0.5, 27.0))
Assert-True (-not [double]::IsNaN([double]$fStat.Item1) -and -not [double]::IsNaN([double]$fStat.Item2)) 'Pill stationary width-only change produces no NaN'

$tSplash = $asm.GetType('PCL.FastSplashScreen', $true)
$mSplashIn = $tSplash.GetMethod('ComputeFadeInAlpha', $bfStatic)
$mSplashOut = $tSplash.GetMethod('ComputeFadeOutAlpha', $bfStatic)
$mSplashDecode = $tSplash.GetMethod('DecodeIconStream', $bfStatic)

# 8e. FastSplashScreen alpha curves and real icon decode
Assert-True ([int]$mSplashIn.Invoke($null, @(0.0)) -eq 0) 'Splash fade-in starts at alpha 0'
Assert-True ([int]$mSplashIn.Invoke($null, @(-0.2)) -eq 0) 'Splash fade-in clamps negative progress'
Assert-True ([int]$mSplashIn.Invoke($null, @(0.25)) -gt 120) 'Splash fade-in blooms fast at 25% (cubic ease-out)'
Assert-True ([int]$mSplashIn.Invoke($null, @(0.5)) -gt 210) 'Splash fade-in near full at 50%'
Assert-True ([int]$mSplashIn.Invoke($null, @(1.0)) -eq 255) 'Splash fade-in ends at alpha 255'
Assert-True ([int]$mSplashIn.Invoke($null, @(1.5)) -eq 255) 'Splash fade-in clamps overflow progress'

Assert-True ([int]$mSplashOut.Invoke($null, @([byte]255, 0.0)) -eq 255) 'Splash fade-out starts at 255'
Assert-True ([int]$mSplashOut.Invoke($null, @([byte]255, 0.5)) -lt 100) 'Splash fade-out eases out fast'
Assert-True ([int]$mSplashOut.Invoke($null, @([byte]255, 1.0)) -eq 0) 'Splash fade-out ends at 0'
Assert-True ([int]$mSplashOut.Invoke($null, @([byte]128, 0.0)) -eq 128) 'Splash mid-fade-in handoff starts from current alpha'
Assert-True ([int]$mSplashOut.Invoke($null, @([byte]128, 1.0)) -eq 0) 'Splash mid-fade-in handoff ends at 0'

$icoPath = Join-Path $repoRoot 'Plain Craft Launcher 2\Images\icon.ico'
foreach ($sz in @(128, 160, 256)) {
    $fs = [IO.File]::OpenRead($icoPath)
    try {
        $res = $mSplashDecode.Invoke($null, @($fs, $sz))
        $px = [byte[]]$res.Item1
        $hasAlpha = $false
        for ($i = 3; $i -lt $px.Length; $i += 4) {
            if ($px[$i] -gt 0) { $hasAlpha = $true; break }
        }
        Assert-True (([int]$res.Item2 -eq $sz) -and ([int]$res.Item3 -eq $sz) -and ($px.Length -eq ($sz * $sz * 4)) -and $hasAlpha) ("Splash icon decode clean at " + $sz + "px")
    } finally {
        $fs.Dispose()
    }
}

$appVbText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Application.xaml.vb'))
$modMainText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Modules\ModMain.vb'))
Assert-True ($appVbText.Contains('New FastSplashScreen("Images/icon.ico")')) 'Application.xaml.vb uses FastSplashScreen'
Assert-True ($modMainText.Contains('Public FrmStart As FastSplashScreen')) 'ModMain.vb declares FrmStart As FastSplashScreen'

# 9. Static source / XAML contract checks
$modAniText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Modules\Base\ModAnimation.vb'))
Assert-True ($modAniText.Contains('CompositionTarget.Rendering')) 'ModAnimation subscribes CompositionTarget.Rendering'
Assert-True (-not $modAniText.Contains('Thread.Sleep(1)')) 'ModAnimation no longer spins Thread.Sleep(1)'
Assert-True ($modAniText.Contains('If Not FromFallback AndAlso RawDeltaMs > 100.0')) 'ModAnimation suppresses fallback delta hitch spam'

$formMainXaml = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\FormMain.xaml'))
Assert-True ($formMainXaml.Contains('RectTitleSelectIndicator')) 'FormMain.xaml defines RectTitleSelectIndicator'
Assert-True ($formMainXaml.Contains('ExternalCheckedBackground="True"')) 'FormMain.xaml opts built-in nav tabs into ExternalCheckedBackground'

$pageLaunchLeftXaml = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Pages\PageLaunch\PageLaunchLeft.xaml'))
Assert-True ($pageLaunchLeftXaml.Contains('RectLoginTypeIndicator') -and $pageLaunchLeftXaml.Contains('LoginTypeIndicatorTransform')) 'PageLaunchLeft.xaml defines login indicator border and transform'
Assert-True ($pageLaunchLeftXaml.Contains('x:Name="RadioLoginType5"') -and $pageLaunchLeftXaml.Contains('ExternalCheckedBackground="True" Text="')) 'PageLaunchLeft.xaml opts login radio buttons into ExternalCheckedBackground'

$myRadioText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Controls\MyRadioButton.xaml.vb'))
Assert-True (([regex]::Matches($myRadioText, '(If ExternalCheckedBackground Then|If\(ExternalCheckedBackground,)')).Count -ge 4) 'MyRadioButton handles ExternalCheckedBackground in both White and Highlight states'

$formMainVbText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\FormMain.xaml.vb'))
$pageLaunchLeftVbText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Pages\PageLaunch\PageLaunchLeft.xaml.vb'))
Assert-True ($formMainVbText.Contains('AniSlidePill(') -and $pageLaunchLeftVbText.Contains('AniSlidePill(')) 'FormMain and PageLaunchLeft both use AniSlidePill'

$pageSetupUiText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Pages\PageSetup\PageSetupUI.xaml.vb'))
Assert-True ($pageSetupUiText.Contains('FrmMain.PanTitleSelectHost.Visibility = Visibility.Collapsed')) 'PageSetupUI collapses PanTitleSelectHost with indicator'

$pageLaunchRightText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Pages\PageLaunch\PageLaunchRight.xaml.vb'))
Assert-True ($pageLaunchRightText.Contains('HasPendingDeferredContent = False')) 'PageLaunchRight clears deferred content on cache reset'

$myImageText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Plain Craft Launcher 2\Controls\MyImage.vb'))
Assert-True ($myImageText.Contains('FadeInOnAsyncLoad')) 'MyImage.vb exposes FadeInOnAsyncLoad'
Assert-True ($myImageText.Contains("CancelFadeRestoreOpacity()`r`n        ActualSource = LoadingSource")) 'MyImage.vb cancels in-flight fade before placeholder reset'

Write-Host ''
Write-Host ("TOTAL: {0} passed, {1} failed" -f $script:passed, $script:failed)
if ($script:failed -gt 0) { exit 1 }
exit 0
