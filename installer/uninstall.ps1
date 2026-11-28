param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\KadrPress"),
    [switch]$RemoveFiles
)

$ErrorActionPreference = "SilentlyContinue"
$VideoExts = @(".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".flv", ".m4v", ".ts", ".mts", ".m2ts", ".3gp", ".ogv", ".mpeg", ".mpg")

Write-Host "Удаление Sparse MSIX расширения Проводника..." -ForegroundColor Cyan
Get-AppxPackage -Name "KadrPress.ShellExtension" | Remove-AppxPackage

Write-Host "Удаление пунктов классического контекстного меню..." -ForegroundColor Cyan
foreach ($ext in $VideoExts) {
    $rootKey = "HKCU:\Software\Classes\SystemFileAssociations\$ext\shell\KadrPress"
    if (Test-Path $rootKey) {
        Remove-Item -Path $rootKey -Recurse -Force
    }
}

$StartMenuShortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\КадрПресс.lnk"
if (Test-Path $StartMenuShortcut) {
    Remove-Item -Path $StartMenuShortcut -Force
}

if ($RemoveFiles -and (Test-Path $InstallDir)) {
    Remove-Item -Path $InstallDir -Recurse -Force
    Write-Host "Папка $InstallDir удалена." -ForegroundColor Yellow
}

Write-Host "КадрПресс удалён из меню Проводника." -ForegroundColor Green
