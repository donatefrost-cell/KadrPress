param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\KadrPress"),
    [switch]$SkipBuild,
    [switch]$SkipModernMenuTrustPrompt
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$RepoRoot = Split-Path -Parent $PSScriptRoot
$IsSourceRepo = (Test-Path (Join-Path $RepoRoot "KadrPress.sln")) -and (-not $SkipBuild)
$IsRunningInsideInstallDir = ($PSScriptRoot.TrimEnd('\') -eq $InstallDir.TrimEnd('\'))
$VideoExts = @(".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".flv", ".m4v", ".ts", ".mts", ".m2ts", ".3gp", ".ogv", ".mpeg", ".mpg")

if (-not (Test-Path $InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
}

if ($IsSourceRepo) {
    Write-Host "[1/6] Сборка KadrPress.App (Release win-x64)..." -ForegroundColor Cyan
    $appProj = Join-Path $RepoRoot "src\KadrPress.App\KadrPress.App.csproj"
    $publishDir = Join-Path $RepoRoot "publish\win-x64"
    dotnet publish $appProj -c Release -r win-x64 --no-self-contained -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "Ошибка публикации KadrPress.App" }

    Write-Host "[2/6] Сборка нативного расширения Проводника KadrPressShellExt.dll..." -ForegroundColor Cyan
    $shellBuild = Join-Path $RepoRoot "src\KadrPress.ShellExt\build.ps1"
    & $shellBuild
    if ($LASTEXITCODE -ne 0) { throw "Ошибка сборки KadrPressShellExt.dll" }

    Write-Host "[3/6] Копирование файлов в $InstallDir..." -ForegroundColor Cyan
    Copy-Item -Path (Join-Path $publishDir "*") -Destination $InstallDir -Recurse -Force
    Copy-Item -Path (Join-Path $RepoRoot "src\KadrPress.ShellExt\bin\KadrPressShellExt.dll") -Destination $InstallDir -Force
    Copy-Item -Path (Join-Path $RepoRoot "installer\assets\KadrPress.ico") -Destination $InstallDir -Force
    Copy-Item -Path (Join-Path $RepoRoot "installer\AppxManifest.xml") -Destination $InstallDir -Force
    Copy-Item -Path (Join-Path $RepoRoot "installer\install.ps1") -Destination $InstallDir -Force
    Copy-Item -Path (Join-Path $RepoRoot "installer\uninstall.ps1") -Destination $InstallDir -Force

    $assetsDest = Join-Path $InstallDir "Assets"
    if (-not (Test-Path $assetsDest)) { New-Item -ItemType Directory -Path $assetsDest -Force | Out-Null }
    Copy-Item -Path (Join-Path $RepoRoot "installer\assets\*.png") -Destination $assetsDest -Force
} elseif (-not $IsRunningInsideInstallDir -and (Test-Path (Join-Path $PSScriptRoot "KadrPress.exe"))) {
    Write-Host "[1/6] Установка файлов КадрПресс в $InstallDir..." -ForegroundColor Cyan
    $running = Get-Process -Name "KadrPress" -ErrorAction SilentlyContinue
    if ($running) {
        $running | Stop-Process -Force
        Start-Sleep -Milliseconds 400
    }
    Copy-Item -Path (Join-Path $PSScriptRoot "*") -Destination $InstallDir -Recurse -Force
}

$ExePath = Join-Path $InstallDir "KadrPress.exe"
$IcoPath = Join-Path $InstallDir "KadrPress.ico"

# Check FFmpeg availability for end-users
$hasFfmpeg = [bool](Get-Command "ffmpeg.exe" -ErrorAction SilentlyContinue)
if (-not $hasFfmpeg) {
    $wingetFfmpeg = Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Links\ffmpeg.exe"
    $hasFfmpeg = Test-Path $wingetFfmpeg
}
if (-not $hasFfmpeg -and -not $IsRunningInsideInstallDir) {
    if (Get-Command "winget" -ErrorAction SilentlyContinue) {
        Write-Host "FFmpeg не найден в системе — устанавливаю через winget (Gyan.FFmpeg)..." -ForegroundColor Yellow
        winget install -e --id Gyan.FFmpeg --accept-source-agreements --accept-package-agreements
    } else {
        Write-Warning "FFmpeg не найден. Установите FFmpeg (например: winget install Gyan.FFmpeg) или укажите путь в настройках КадрПресс."
    }
}

Write-Host "[4/6] Регистрация классического контекстного меню Проводника (HKCU)..." -ForegroundColor Cyan
$MenuItems = @(
    @{ Key = "01_studio"; Title = "Открыть студию сжатия…"; Icon = "$IcoPath,0"; Preset = ""; SeparatorAfter = $true },
    @{ Key = "02_discord10"; Title = "Быстро: до 10 МБ (Discord)"; Icon = ""; Preset = "discord_10mb"; SeparatorAfter = $false },
    @{ Key = "03_telegram25"; Title = "Быстро: до 25 МБ (Telegram)"; Icon = ""; Preset = "telegram_25mb"; SeparatorAfter = $false },
    @{ Key = "04_h265"; Title = "Быстро: Баланс H.265 (RTX GPU)"; Icon = ""; Preset = "balance_h265"; SeparatorAfter = $false },
    @{ Key = "05_av1"; Title = "Быстро: Макс. сжатие AV1 (RTX GPU)"; Icon = ""; Preset = "max_av1"; SeparatorAfter = $false }
)

foreach ($ext in $VideoExts) {
    $rootSubPath = "Software\Classes\SystemFileAssociations\$ext\shell\KadrPress"
    $rootKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($rootSubPath, $true)
    try {
        $rootKey.SetValue("MUIVerb", "Сжать видео", [Microsoft.Win32.RegistryValueKind]::String)
        $rootKey.SetValue("Icon", "$IcoPath,0", [Microsoft.Win32.RegistryValueKind]::String)
        $rootKey.SetValue("SubCommands", "", [Microsoft.Win32.RegistryValueKind]::String)
    } finally {
        $rootKey.Dispose()
    }

    foreach ($item in $MenuItems) {
        $subPath = "$rootSubPath\shell\$($item.Key)"
        $subKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($subPath, $true)
        try {
            $subKey.SetValue("MUIVerb", $item.Title, [Microsoft.Win32.RegistryValueKind]::String)
            if ($item.Icon) {
                $subKey.SetValue("Icon", $item.Icon, [Microsoft.Win32.RegistryValueKind]::String)
            }
            if ($item.SeparatorAfter) {
                $subKey.SetValue("CommandFlags", 0x40, [Microsoft.Win32.RegistryValueKind]::DWord)
            }
        } finally {
            $subKey.Dispose()
        }

        $cmdKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("$subPath\command", $true)
        try {
            $cmdVal = if ($item.Preset) { "`"$ExePath`" --file `"%1`" --quick-preset `"$($item.Preset)`"" } else { "`"$ExePath`" --file `"%1`"" }
            $cmdKey.SetValue("", $cmdVal, [Microsoft.Win32.RegistryValueKind]::String)
        } finally {
            $cmdKey.Dispose()
        }
    }
}

Write-Host "[5/6] Создание ярлыка и папки сохранения..." -ForegroundColor Cyan
$StartMenuShortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\КадрПресс.lnk"
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($StartMenuShortcut)
$sc.TargetPath = $ExePath
$sc.WorkingDirectory = $InstallDir
$sc.IconLocation = "$IcoPath,0"
$sc.Description = "КадрПресс — Студия сжатия видео"
$sc.Save()

$DefaultVideosOutDir = Join-Path ([Environment]::GetFolderPath("MyVideos")) "КадрПресс"
if (-not (Test-Path $DefaultVideosOutDir)) {
    New-Item -ItemType Directory -Path $DefaultVideosOutDir -Force | Out-Null
}

Write-Host "[6/6] Регистрация Sparse MSIX для главного меню Windows 11..." -ForegroundColor Cyan
$msixPath = Join-Path $InstallDir "KadrPressSparse.msix"
$cerPath = Join-Path $InstallDir "KadrPressLocal.cer"

$sdkRoot = "C:\Program Files (x86)\Windows Kits\10\bin"
$makeAppx = if (Test-Path $sdkRoot) { Get-ChildItem $sdkRoot -Recurse -Filter "makeappx.exe" -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match "\\x64\\" } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName } else { $null }
$signTool = if (Test-Path $sdkRoot) { Get-ChildItem $sdkRoot -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match "\\x64\\" } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName } else { $null }

if ($IsSourceRepo -and $makeAppx -and $signTool) {
    $stage = Join-Path $env:TEMP ("KadrPressMsixStage_" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
    New-Item -ItemType Directory -Path (Join-Path $stage "Assets") -Force | Out-Null
    Copy-Item -Path (Join-Path $InstallDir "AppxManifest.xml") -Destination $stage -Force
    Copy-Item -Path (Join-Path $InstallDir "Assets\*.png") -Destination (Join-Path $stage "Assets") -Force

    & $makeAppx pack /d $stage /p $msixPath /nv /o | Out-Null
    Remove-Item -Path $stage -Recurse -Force -ErrorAction SilentlyContinue
    if ($LASTEXITCODE -ne 0) { throw "makeappx.exe завершился с ошибкой $LASTEXITCODE" }

    $cert = Get-ChildItem "Cert:\CurrentUser\My" | Where-Object { $_.Subject -eq "CN=KadrPressLocal" -and $_.NotAfter -gt (Get-Date).AddDays(30) } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate `
            -Type Custom `
            -Subject "CN=KadrPressLocal" `
            -KeyUsage DigitalSignature `
            -FriendlyName "KadrPress Local Shell Extension" `
            -CertStoreLocation "Cert:\CurrentUser\My" `
            -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}") `
            -NotAfter (Get-Date).AddYears(10)
    }

    Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
    & $signTool sign /fd SHA256 /sha1 $cert.Thumbprint $msixPath | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "signtool.exe завершился с ошибкой $LASTEXITCODE" }
}

if ((Test-Path $msixPath) -and (Test-Path $cerPath)) {
    $cerObj = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
    $thumb = $cerObj.Thumbprint
    $trustedPeople = Test-Path "Cert:\LocalMachine\TrustedPeople\$thumb"
    $trustedRoot = Test-Path "Cert:\LocalMachine\Root\$thumb"
    if (-not ($trustedPeople -and $trustedRoot)) {
        if (-not $SkipModernMenuTrustPrompt) {
            Write-Host "Требуется 1 раз подтвердить UAC для доверия локальному сертификату главного меню Windows 11..." -ForegroundColor Yellow
            $elevCmd = "Import-Certificate -FilePath '$cerPath' -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null; Import-Certificate -FilePath '$cerPath' -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null"
            Start-Process -FilePath "powershell.exe" -ArgumentList "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", $elevCmd -Verb RunAs -Wait
        }
    }

    $trustedNow = (Test-Path "Cert:\LocalMachine\TrustedPeople\$thumb") -or (Test-Path "Cert:\LocalMachine\Root\$thumb")
    if ($trustedNow) {
        $existingPkg = Get-AppxPackage -Name "KadrPress.ShellExtension" -ErrorAction SilentlyContinue
        if ($existingPkg) {
            $existingPkg | Remove-AppxPackage -ErrorAction SilentlyContinue
        }
        Add-AppxPackage -Path $msixPath -ExternalLocation $InstallDir -ForceApplicationShutdown
        $pkg = Get-AppxPackage -Name "KadrPress.ShellExtension" -ErrorAction SilentlyContinue
        if ($pkg) {
            Write-Host "✓ Главное меню Windows 11 (Sparse MSIX) успешно зарегистрировано: $($pkg.PackageFullName)" -ForegroundColor Green
        }
    } else {
        Write-Warning "Сертификат KadrPressLocal.cer не добавлен в доверенные — классическое меню (Shift+ПКМ) уже работает, а для главного меню Windows 11 запустите install.ps1 и нажмите «Да» в UAC."
    }
} else {
    Write-Warning "Пакет KadrPressSparse.msix не найден — установлено только классическое меню Проводника."
}

Write-Host "Установка КадрПресс в $InstallDir завершена!" -ForegroundColor Green

try {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class KadrShellRefresh {
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
"@ -ErrorAction SilentlyContinue
    [KadrShellRefresh]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)
} catch {}
