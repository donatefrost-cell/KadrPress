param(
    [string]$OutDir = (Join-Path $PSScriptRoot "bin")
)

$ErrorActionPreference = "Stop"

function Find-VcVars64 {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $installPaths = & $vswhere -all -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null
        foreach ($p in $installPaths) {
            $candidate = Join-Path $p "VC\Auxiliary\Build\vcvars64.bat"
            if (Test-Path $candidate) { return $candidate }
        }
    }

    $fallbacks = @(
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
    )
    foreach ($f in $fallbacks) {
        if (Test-Path $f) { return $f }
    }
    return $null
}

$vcvars = Find-VcVars64
if (-not $vcvars) {
    throw "Visual Studio C++ x64 build tools (vcvars64.bat) not found."
}

if (-not (Test-Path $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
}

$cpp = Join-Path $PSScriptRoot "KadrPressShellExt.cpp"
$def = Join-Path $PSScriptRoot "KadrPressShellExt.def"
$dll = Join-Path $OutDir "KadrPressShellExt.dll"
$obj = Join-Path $OutDir "KadrPressShellExt.obj"

$cmd = "`"$vcvars`" >nul && cl /nologo /std:c++17 /O2 /MT /EHsc /W4 /utf-8 /LD /DUNICODE /D_UNICODE `"$cpp`" /Fo:`"$obj`" /Fe:`"$dll`" /link /DEF:`"$def`" ole32.lib shlwapi.lib shell32.lib user32.lib"
cmd /c $cmd
if ($LASTEXITCODE -ne 0) {
    throw "Compilation of KadrPressShellExt.dll failed with exit code $LASTEXITCODE"
}

Get-ChildItem $OutDir -Filter "KadrPressShellExt.*" | Select-Object Name, Length
