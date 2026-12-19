# 움직임 시험 (GitHub의 Windows 컴퓨터에서 쓰려고 만든 것).
# 앱을 켜서 본 창을 일정한 간격으로 계속 찍는다. 앱에는 환경 변수로 무엇을 언제 할지 넘긴다:
#   MUSICPROTO_TEST_PLAY=<곡 id>        켜자마자 그 곡을 튼다
#   MUSICPROTO_TEST_STEPS="3:queue,…"   곡을 튼 뒤 그 시각(초)마다 패널·영상·페이지 동작 (logs\steps.log에 시각을 적는다)
#   MUSICPROTO_TEST_SLOWMO=4            모든 움직임을 4배 느리게 (중간 장면이 찍히게)
#   MUSICPROTO_TEST_ANIMATIONS=1|0      Windows 애니메이션 설정과 상관없이 켜고/끄고
# -Clicks "초:x,y;…"  앱이 동작 목록을 시작한 뒤(steps.log의 start) 그 초에 본 창 기준 (x, y)를 실제로 누른다 (누름 움직임 확인용)
# 결과: -Out 폴더에 사진(0000.jpg …), 사진마다 찍은 시각(frames.txt), steps.log, error.log, 누른 시각(clicks.txt).
param(
    [Parameter(Mandatory)] [string]$Exe,
    [string]$Out = "motion",
    [int]$Seconds = 100,
    [int]$IntervalMs = 200,
    [double]$Scale = 0.5,
    [string]$Clicks = ""
)
$ErrorActionPreference = "Continue"
New-Item -ItemType Directory -Force -Path $Out | Out-Null
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class MotionWin {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, IntPtr e);
    public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(120); mouse_event(2, 0, 0, 0, IntPtr.Zero); System.Threading.Thread.Sleep(90); mouse_event(4, 0, 0, 0, IntPtr.Zero); }
    // 그 프로세스의 보이는 창 가운데 가장 큰 것 (작업 표시줄 플레이어 같은 작은 창은 빼고)
    public static int[] Largest(uint pid) {
        int[] best = null; long area = 0;
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h)) {
                RECT r; GetWindowRect(h, out r);
                long a = (long)(r.R - r.L) * (r.B - r.T);
                if (a > area) { area = a; best = new[] { r.L, r.T, r.R - r.L, r.B - r.T }; }
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }
}
"@
$jpeg = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq "image/jpeg" }
$params = New-Object System.Drawing.Imaging.EncoderParameters 1
$params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality, [long]82)

$p = Start-Process $Exe -PassThru
Write-Host "켬: pid $($p.Id)"
$rect = $null
for ($i = 0; $i -lt 60 -and -not $rect; $i++) {
    Start-Sleep -Milliseconds 500
    $r = [MotionWin]::Largest([uint32]$p.Id)
    if ($r -and $r[2] -gt 600) { $rect = $r }
}
if (-not $rect) { throw "본 창이 30초 안에 안 뜸" }
Write-Host "창: $($rect -join ',')"

$pending = New-Object System.Collections.Generic.List[object]
foreach ($c in ($Clicks -split ";" | Where-Object { $_ })) {
    $at, $xy = $c -split ":"
    $x, $y = $xy -split ","
    $pending.Add([pscustomobject]@{ At = [double]$at; X = [int]$x; Y = [int]$y })
}
$stepsLog = Join-Path $env:APPDATA "MusicProto\logs\steps.log"
$stepsStart = $null
$clickLines = New-Object System.Collections.Generic.List[string]

$index = 0
$deadline = (Get-Date).AddSeconds($Seconds)
$lines = New-Object System.Collections.Generic.List[string]
while ((Get-Date) -lt $deadline -and -not $p.HasExited) {
    $tick = Get-Date
    if ($pending.Count -gt 0) {
        if (-not $stepsStart -and (Test-Path $stepsLog) -and (Select-String -Path $stepsLog -Pattern " start " -Quiet)) { $stepsStart = Get-Date }
        if ($stepsStart) {
            foreach ($c in $pending.ToArray()) {
                if (((Get-Date) - $stepsStart).TotalSeconds -ge $c.At) {
                    [MotionWin]::Click($rect[0] + $c.X, $rect[1] + $c.Y)
                    $clickLines.Add("$((Get-Date).ToString('HH:mm:ss.fff')) click $($c.X),$($c.Y)")
                    [void]$pending.Remove($c)
                }
            }
        }
    }
    if ($index % 25 -eq 0) {
        $r = [MotionWin]::Largest([uint32]$p.Id)
        if ($r -and $r[2] -gt 600) { $rect = $r }
    }
    $bmp = New-Object System.Drawing.Bitmap $rect[2], $rect[3]
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($rect[0], $rect[1], 0, 0, $bmp.Size)
    $small = New-Object System.Drawing.Bitmap $bmp, ([int]($rect[2] * $Scale)), ([int]($rect[3] * $Scale))
    $name = "{0:D4}.jpg" -f $index
    $small.Save((Join-Path $Out $name), $jpeg, $params)
    $lines.Add("$name $($tick.ToString('HH:mm:ss.fff'))")
    $g.Dispose(); $bmp.Dispose(); $small.Dispose()
    $index++
    $spent = ((Get-Date) - $tick).TotalMilliseconds
    if ($spent -lt $IntervalMs) { Start-Sleep -Milliseconds ([int]($IntervalMs - $spent)) }
}
$lines | Set-Content (Join-Path $Out "frames.txt")
$clickLines | Set-Content (Join-Path $Out "clicks.txt")
Write-Host "사진 $index장"
$logs = Join-Path $env:APPDATA "MusicProto\logs"
foreach ($file in "steps.log", "error.log") {
    $path = Join-Path $logs $file
    if (Test-Path $path) { Copy-Item $path $Out; Write-Host "--- $file"; Get-Content $path }
}
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
