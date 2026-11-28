param(
    [string]$OutDir = (Join-Path $PSScriptRoot "bin")
)

$ErrorActionPreference = "Stop"

$vcvars = "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
if (-not (Test-Path $vcvars)) {
    throw "vcvars64.bat not found at $vcvars"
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

# Clean up intermediate .obj/.exp/.lib in OutDir if desired, keep .dll
Get-ChildItem $OutDir -Filter "KadrPressShellExt.*" | Select-Object Name, Length
