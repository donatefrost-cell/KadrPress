param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistRoot = Join-Path $RepoRoot "dist"
$StageDir = Join-Path $DistRoot "KadrPress-v$Version-win-x64"
$ZipPath = Join-Path $DistRoot "KadrPress-v$Version-win-x64.zip"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
New-Item -ItemType Directory -Path $StageDir -Force | Out-Null

Write-Host "[1/4] Публикация self-contained win-x64 сборки КадрПресс..." -ForegroundColor Cyan
$appProj = Join-Path $RepoRoot "src\KadrPress.App\KadrPress.App.csproj"
dotnet publish $appProj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $StageDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Write-Host "[2/4] Сборка нативного расширения KadrPressShellExt.dll..." -ForegroundColor Cyan
$shellBuild = Join-Path $RepoRoot "src\KadrPress.ShellExt\build.ps1"
& $shellBuild -OutDir $StageDir
Remove-Item (Join-Path $StageDir "KadrPressShellExt.obj"), (Join-Path $StageDir "KadrPressShellExt.exp"), (Join-Path $StageDir "KadrPressShellExt.lib") -ErrorAction SilentlyContinue

Write-Host "[3/4] Копирование установщика и сборка подписанного Sparse MSIX..." -ForegroundColor Cyan
Copy-Item (Join-Path $PSScriptRoot "assets\KadrPress.ico") $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "AppxManifest.xml") $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "install.ps1") $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "uninstall.ps1") $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "Установить КадрПресс.cmd") $StageDir -Force
Copy-Item (Join-Path $PSScriptRoot "Удалить КадрПресс.cmd") $StageDir -Force

$assetsDest = Join-Path $StageDir "Assets"
New-Item -ItemType Directory -Path $assetsDest -Force | Out-Null
Copy-Item (Join-Path $PSScriptRoot "assets\*.png") $assetsDest -Force

$sdkRoot = "C:\Program Files (x86)\Windows Kits\10\bin"
$makeAppx = Get-ChildItem $sdkRoot -Recurse -Filter "makeappx.exe" -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match "\\x64\\" } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
$signTool = Get-ChildItem $sdkRoot -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue | Where-Object { $_.FullName -match "\\x64\\" } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
if (-not $makeAppx -or -not $signTool) {
    throw "Windows SDK x64 (makeappx.exe / signtool.exe) not found."
}

$msixStage = Join-Path $env:TEMP ("KadrPressRelMsix_" + [Guid]::NewGuid().ToString("N").Substring(0, 6))
New-Item -ItemType Directory -Path (Join-Path $msixStage "Assets") -Force | Out-Null
Copy-Item (Join-Path $StageDir "AppxManifest.xml") $msixStage -Force
Copy-Item (Join-Path $StageDir "Assets\*.png") (Join-Path $msixStage "Assets") -Force

$msixPath = Join-Path $StageDir "KadrPressSparse.msix"
$cerPath = Join-Path $StageDir "KadrPressLocal.cer"
& $makeAppx pack /d $msixStage /p $msixPath /nv /o | Out-Null
Remove-Item $msixStage -Recurse -Force -ErrorAction SilentlyContinue
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }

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
if ($LASTEXITCODE -ne 0) { throw "signtool failed" }

Write-Host "[4/4] Архивация $ZipPath..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
Get-Item $ZipPath | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length / 1MB, 1)}}
