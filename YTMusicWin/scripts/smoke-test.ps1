# 앱이 실제로 창을 띄우는지 본다 (GitHub의 Windows 컴퓨터에서 쓰려고 만든 것. 일반 PC에서도 돈다).
#   -Exe 경로   : 그 exe를 켜서 본다
#   -Exe 없이   : 이미 켜져 있는 MusicProto(설치 프로그램이 켠 것)를 본다
# 결과: 화면 사진·창 목록·오류 기록을 -Out 폴더에 남기고, 보이는 창이 없으면 실패(exit 1)로 끝난다.
param(
    [string]$Exe = "",
    [string]$Label = "smoke",
    [string]$Out = "diag",
    [int]$Wait = 25
)
$ErrorActionPreference = "Continue"
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$started = Get-Date

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class SmokeWin {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    struct RECT { public int L, T, R, B; }
    public static List<string> Visible(uint pid) {
        var found = new List<string>();
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h)) {
                var t = new StringBuilder(256); GetWindowText(h, t, 256);
                var c = new StringBuilder(256); GetClassName(h, c, 256);
                RECT r; GetWindowRect(h, out r);
                found.Add(string.Format("'{0}' [{1}] {2}x{3} @ {4},{5}", t, c, r.R - r.L, r.B - r.T, r.L, r.T));
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
"@

if ($Exe) {
    Write-Host "== [$Label] 켜기: $Exe"
    Start-Process -FilePath $Exe | Out-Null
}
Start-Sleep -Seconds $Wait

$report = New-Object System.Collections.Generic.List[string]
$report.Add("== [$Label] $(Get-Date -Format s)")
$procs = @(Get-Process -Name MusicProto -ErrorAction SilentlyContinue)
$windows = @()
if ($procs.Count -eq 0) {
    $report.Add("프로세스: 없음 (꺼졌거나 켜지지 않음)")
} else {
    foreach ($p in $procs) {
        $report.Add("프로세스: $($p.Id) $($p.Path) 시작 $($p.StartTime) 응답 $($p.Responding)")
        $w = [SmokeWin]::Visible([uint32]$p.Id)
        $windows += $w
        foreach ($line in $w) { $report.Add("  보이는 창: $line") }
    }
}

# 화면 사진
try {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $bmp.Save((Join-Path $Out "$Label.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $report.Add("화면 사진: $Label.png ($($b.Width)x$($b.Height))")
} catch { $report.Add("화면 사진 실패: $_") }

# 앱이 남긴 오류 기록
$log = Join-Path $env:APPDATA "MusicProto\logs\error.log"
if (Test-Path $log) { $report.Add("--- error.log"); $report.Add((Get-Content $log -Raw)) } else { $report.Add("error.log 없음") }

# Windows 이벤트 기록 (앱 오류·.NET 런타임·WER)
$events = Get-WinEvent -FilterHashtable @{ LogName = "Application"; StartTime = $started.AddSeconds(-5) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -in @("Application Error", ".NET Runtime", "Windows Error Reporting", "Application Hang", "SideBySide") }
foreach ($e in $events) {
    $report.Add("--- 이벤트 $($e.TimeCreated) $($e.ProviderName) #$($e.Id)")
    $report.Add($e.Message)
}

$text = $report -join "`n"
Write-Host $text
$text | Out-File -Encoding utf8 (Join-Path $Out "$Label.txt")

$main = @($windows | Where-Object { $_ -match "'Music Proto'" -and $_ -notmatch "#32770" })
if ($main.Count -eq 0) {
    Write-Host "== [$Label] 실패: Music Proto 창이 보이지 않음"
    exit 1
}
Write-Host "== [$Label] 성공: 창이 보임"
exit 0
