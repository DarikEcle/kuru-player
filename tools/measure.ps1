# Measures frame rate for three configurations and writes the fps lines from
# logcat. Run it with the headset connected over USB.
#
#   powershell -ExecutionPolicy Bypass -File tools\measure.ps1
#
# Scenarios: plain 2D playback, depth warp with the cheap synthetic probe, and
# the full Depth Anything V2 network on the CPU.

param(
    [string]$Video = '/storage/emulated/0/Movies/altj.mp4',
    [string]$Apk = 'D:\randmproj\opencode\quest-vr-player\dist\KuruPlayer-build65.apk',
    [int]$Quality = 1,
    [int]$Seconds = 32
)

$ErrorActionPreference = 'Stop'
$adb = 'C:\Users\Set-D\AppData\Local\Microsoft\WinGet\Packages\Google.PlatformTools_Microsoft.Winget.Source_8wekyb3d8bbwe\platform-tools\adb.exe'
$root = 'D:\randmproj\opencode\quest-vr-player\logs'
New-Item -ItemType Directory -Path $root -Force | Out-Null
$activity = 'com.kuruplayer.player/com.unity3d.player.UnityPlayerGameActivity'

& $adb devices -l
if (-not ((& $adb devices) -join ' ' -match 'device\s*$')) {
    throw 'No headset over adb. Reconnect USB and accept the debugging prompt in the headset.'
}

& $adb install -r $Apk
if ($LASTEXITCODE -ne 0) { throw "adb install failed ($LASTEXITCODE)" }

& $adb shell "rm -f /sdcard/Android/data/com.kuruplayer.player/files/depth_anything_v2_small.sentis"
& $adb shell am broadcast -a com.oculus.vrpowermanager.prox_close | Out-Null
& $adb shell input keyevent 224
Start-Sleep -Seconds 2

$scenarios = @(
    @{ name = 'baseline'; args = @('--ez', 'kuruplayer.3d', 'false') },
    @{ name = 'warp'; args = @('--ez', 'kuruplayer.3d', 'true', '--es', 'kuruplayer.depth', 'synthetic') },
    @{ name = 'network'; args = @('--ez', 'kuruplayer.3d', 'true') }
)

foreach ($scenario in $scenarios) {
    $log = Join-Path $root ("measure_" + $scenario.name + ".log")
    Remove-Item $log -ErrorAction SilentlyContinue

    & $adb logcat -c
    & $adb shell am force-stop com.kuruplayer.player

    $start = @('shell', 'am', 'start', '-n', $activity, '--ei', 'kuruplayer.quality', "$Quality", '--es', 'kuruplayer.video', $Video) + $scenario.args
    & $adb @start | Out-Null

    Start-Sleep -Seconds $Seconds

    & $adb logcat -d -s Unity:V 2>&1 |
        Select-String -Pattern 'KuruPlayer\] (fps|Depth|intent|Depth model|Depth inference)' |
        ForEach-Object { $_.Line } | Set-Content $log

    ""
    "=== $($scenario.name) ==="
    Get-Content $log
}

& $adb shell am force-stop com.kuruplayer.player
