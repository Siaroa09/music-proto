# 자동 업데이트 시험 (GitHub의 Windows 컴퓨터에서 쓰려고 만든 것).
# 낮은 버전 설치 파일(-Setup)을 깔면 앱이 저절로 켜지고, GitHub 릴리스에서 새 버전을 받아 "지금 다시 시작" 알림을 띄운다.
#   -Mode button   : 그 버튼을 눌러 바로 바꾼다
#   -Mode relaunch : 앱을 껐다가 바탕화면 아이콘으로 다시 켠다 (켤 때 받아 둔 버전을 적용)
# 끝에 설치된 버전이 처음보다 올라갔고 창이 떠 있으면 성공.
param(
    [Parameter(Mandatory)] [string]$Setup,
    [ValidateSet("button", "relaunch")] [string]$Mode = "button",
    # UI 자동화로 버튼을 못 찾으면 누를 화면 좌표 "x,y" (앱 본문이 UI 자동화 트리에 안 나와서 필요하다)
    [string]$ButtonAt = "",
    [string]$Out = "diag"
)
$ErrorActionPreference = "Continue"
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$root = Join-Path $env:LOCALAPPDATA "MusicProto"
$exe = Join-Path $root "current\MusicProto.exe"
function Installed { (Get-Item $exe -ErrorAction SilentlyContinue).VersionInfo.ProductVersion -replace '\+.*$', '' }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
# 앱 창(프로세스로 찾음) 안에서 이름이 $name인 버튼
function Find-Button([string]$name) {
    $proc = Get-Process MusicProto -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $proc) { return $null }
    $byPid = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $proc.Id)
    $byName = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)
    $isButton = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    foreach ($w in $A::RootElement.FindAll($Scope::Children, $byPid)) {
        $b = $w.FindFirst($Scope::Descendants, (New-Object System.Windows.Automation.AndCondition($byName, $isButton)))
        if ($b) { return $b }
    }
    return $null
}
# 못 찾을 때 보려고: 앱 창 안 이름 있는 요소들
function Dump-Names {
    $proc = Get-Process MusicProto -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $proc) { return }
    $byPid = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $proc.Id)
    foreach ($w in $A::RootElement.FindAll($Scope::Children, $byPid)) {
        Write-Host "창: '$($w.Current.Name)' [$($w.Current.ClassName)]"
        $all = $w.FindAll($Scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        Write-Host "  요소 $($all.Count)개"
        $all | Where-Object { $_.Current.Name } | Select-Object -First 60 | ForEach-Object { "  $($_.Current.ControlType.ProgrammaticName) '$($_.Current.Name)'" }
    }
}
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class UpdateTestMouse {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, IntPtr e);
    public static void Click(int x, int y) { SetCursorPos(x, y); System.Threading.Thread.Sleep(200); mouse_event(2, 0, 0, 0, IntPtr.Zero); mouse_event(4, 0, 0, 0, IntPtr.Zero); }
}
"@

Write-Host "== 설치: $Setup"
$p = Start-Process $Setup -PassThru
if (-not $p.WaitForExit(180000)) { throw "설치 프로그램이 3분 넘게 안 끝남" }
$before = Installed
Write-Host "설치된 버전: $before"

# 앱이 켜지고, 업데이트를 확인해서 받아 두면 packages에 새 버전 전체 패키지가 생기고 "지금 다시 시작" 알림이 뜬다
Write-Host "== 새 버전을 받을 때까지 기다림 (최대 5분)"
$packages = Join-Path $root "packages"
$deadline = (Get-Date).AddMinutes(5)
$downloaded = $null
while (-not $downloaded -and (Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 5
    $downloaded = Get-ChildItem $packages -Filter "MusicProto-*-full.nupkg" -ErrorAction SilentlyContinue |
        Where-Object { [version]($_.Name -replace '^MusicProto-(.+)-full\.nupkg$', '$1') -gt [version]$before } | Select-Object -First 1
}
Start-Sleep -Seconds 8   # 받기가 끝나고 알림이 뜰 시간
Write-Host "--- 받은 패키지"
Get-ChildItem $packages -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name) $($_.Length)" }
$log = Join-Path $env:APPDATA "MusicProto\logs\error.log"
if (Test-Path $log) { Write-Host "--- error.log"; Get-Content $log -Raw }
& "$PSScriptRoot\smoke-test.ps1" -Label "$Mode-1-downloaded" -Out $Out -Wait 0 | Out-Null
if (-not $downloaded) { throw "5분 안에 새 버전을 받지 못함" }
Write-Host "새 버전을 받아 둠: $($downloaded.Name)"

if ($Mode -eq "button") {
    Write-Host "== '지금 다시 시작' 누르기"
    $button = Find-Button "지금 다시 시작"
    if ($button) {
        $r = $button.Current.BoundingRectangle
        Write-Host "버튼 찾음: $r"
        try { $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
        catch { Write-Host "Invoke 안 됨 → 마우스로: $_"; [UpdateTestMouse]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) }
    } elseif ($ButtonAt) {
        $x, $y = $ButtonAt.Split(",") | ForEach-Object { [int]$_ }
        Write-Host "UI 자동화로 못 찾아서 화면 ($x, $y)를 누름"
        [UpdateTestMouse]::Click($x, $y)
    } else {
        Write-Host "버튼을 UI 자동화로 못 찾음. 앱 창 안 요소:"
        Dump-Names
        throw "'지금 다시 시작' 버튼을 못 찾음"
    }
} else {
    Write-Host "== 앱 끄기 → 바탕화면 아이콘으로 다시 켜기"
    Get-Process MusicProto -ErrorAction SilentlyContinue | ForEach-Object { [void]$_.CloseMainWindow() }
    Start-Sleep -Seconds 5
    Get-Process MusicProto -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 2
    $shortcut = Join-Path ([Environment]::GetFolderPath('Desktop')) "Music Proto.lnk"
    Write-Host "바로 가기: $shortcut (있음: $(Test-Path $shortcut))"
    Start-Process $shortcut
}

& "$PSScriptRoot\smoke-test.ps1" -Label "$Mode-2-after" -Out $Out -Wait 45
$windowOk = $LASTEXITCODE -eq 0
$after = Installed
Write-Host "== 결과: $before → $after, 창 $(if ($windowOk) { '뜸' } else { '안 뜸' })"
if (Test-Path $log) { Write-Host "--- error.log"; Get-Content $log -Raw }
if (-not $windowOk) { throw "업데이트 뒤 창이 안 뜸" }
if ([version]$after -le [version]$before) { throw "버전이 안 올라감" }
Write-Host "== 성공"
