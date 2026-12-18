# Windows PC에서 exe 만들기 (가장 확실한 방법)
# .NET 런타임과 Windows App SDK 런타임을 함께 넣어서, 따로 설치하지 않아도 실행되는 폴더와 zip을 만든다.
# 실행: PowerShell에서  .\scripts\build-exe.ps1          (PC가 ARM이면 자동으로 arm64)
#       x64/arm64 고르기:  .\scripts\build-exe.ps1 -Arch x64
# 준비물: .NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0)
param(
    [ValidateSet('x64', 'arm64')]
    [string]$Arch = $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' })
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "dist\MusicProto-win-$Arch"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }

dotnet publish (Join-Path $root 'src\YTMusic.App\YTMusic.App.csproj') `
    -c Release -r "win-$Arch" --self-contained true `
    -p:WindowsAppSDKSelfContained=true `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "빌드 실패 (위 오류를 보세요)" }

$zip = "$out.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
Write-Host ""
Write-Host "만들어짐: $out\MusicProto.exe"
Write-Host "묶음:     $zip"
