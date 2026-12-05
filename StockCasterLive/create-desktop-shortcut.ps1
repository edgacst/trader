# EdgarCaster Live 송출 프로그램을 바탕화면 바로가기로 설치합니다.
# 반드시 "PowerShell에서 실행"으로 실행하세요 (더블클릭하면 메모장으로 열릴 수 있습니다):
#   1) 이 파일을 마우스 오른쪽 버튼으로 클릭
#   2) "PowerShell에서 실행" 클릭
#
# 프로그램 이름을 StockCasterLive -> EdgarCasterLive로 바꾸면서 실행파일 이름도
# EdgarCasterLive.exe로 바뀌었다(프로젝트 폴더 이름은 그대로다). 반드시 새 이름으로
# 다시 빌드(dotnet build 또는 dotnet run)한 뒤에 이 스크립트를 실행해야 한다.

$ErrorActionPreference = "Stop"

$debugExePath   = "C:\Users\USER\Desktop\ScreenCaster\StockCasterLive\StockCasterLive\bin\Debug\net8.0-windows\EdgarCasterLive.exe"
$releaseExePath = "C:\Users\USER\Desktop\ScreenCaster\StockCasterLive\StockCasterLive\bin\Release\net8.0-windows\EdgarCasterLive.exe"
$iconPath = "C:\Users\USER\Desktop\ScreenCaster\StockCasterLive\StockCasterLive\icon.ico"
$shortcutPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "EdgarCaster Live.lnk"
$legacyShortcutPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "StockCaster Live.lnk"

# 실제로 사용 중인 빌드(Debug)를 우선 사용하고, 없으면 Release를 사용합니다.
if (Test-Path $debugExePath) {
    $exePath = $debugExePath
} elseif (Test-Path $releaseExePath) {
    $exePath = $releaseExePath
} else {
    Write-Host "실행 파일을 찾을 수 없습니다: $debugExePath" -ForegroundColor Red
    Write-Host "먼저 새 이름(EdgarCasterLive)으로 프로젝트를 빌드해주세요 (dotnet build 또는 dotnet run)." -ForegroundColor Red
    exit 1
}

if (-not (Test-Path $iconPath)) {
    Write-Host "아이콘 파일을 찾을 수 없습니다: $iconPath" -ForegroundColor Red
    exit 1
}

# 예전에 깨진 바로가기가 남아있을 수 있으므로 먼저 제거하고 새로 만듭니다.
if (Test-Path $shortcutPath) {
    Remove-Item -Path $shortcutPath -Force
}

# 이름이 바뀌기 전의 "StockCaster Live.lnk"는 이제 존재하지 않는 exe를 가리키므로
# 더블클릭해도 실행되지 않는다 — 혼동을 피하기 위해 같이 지운다.
if (Test-Path $legacyShortcutPath) {
    Remove-Item -Path $legacyShortcutPath -Force
    Write-Host "예전 이름의 바로가기(StockCaster Live.lnk)를 지웠습니다." -ForegroundColor Yellow
}

$WshShell = New-Object -ComObject WScript.Shell
$Shortcut = $WshShell.CreateShortcut($shortcutPath)
$Shortcut.TargetPath = $exePath
$Shortcut.WorkingDirectory = Split-Path $exePath -Parent
$Shortcut.IconLocation = "$iconPath,0"
$Shortcut.Description = "EdgarCaster Live - 증권/선물 등 실시간 방송 송출 프로그램"
$Shortcut.Save()

Write-Host "바탕화면에 'EdgarCaster Live' 바로가기를 새로 만들었습니다:" -ForegroundColor Green
Write-Host "  대상 실행 파일: $exePath" -ForegroundColor Green
Write-Host "  바로가기 위치: $shortcutPath" -ForegroundColor Green
Write-Host ""
Write-Host "창을 닫으셔도 됩니다. 바탕화면의 아이콘을 더블클릭해서 실행해보세요." -ForegroundColor Cyan
