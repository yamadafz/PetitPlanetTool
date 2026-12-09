@echo off
setlocal enabledelayedexpansion

rem Build native\gamepad_hook.c into gamepad_hook_v6.dll, then optionally deploy it
rem to the project root where the C# app embeds it.
rem
rem Usage: native\build.bat            -> native\gamepad_hook_v6.dll
rem        native\build.bat --deploy   -> also overwrite ..\gamepad_hook.dll (old copy backed up to backups\)
rem
rem MSVC is located through vswhere first, then by scanning every version folder
rem under the usual Visual Studio install roots, so no VS version is hardcoded.

set "HERE=%~dp0"
set "ROOT=%HERE%.."
set "SRC=%HERE%gamepad_hook.c"
set "OUT=%HERE%gamepad_hook_v6.dll"

if not exist "%SRC%" (
    echo [FAIL] source not found: %SRC%
    exit /b 1
)

rem 1. prefer vswhere
set "VCVARS="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if exist "%VSWHERE%" (
    for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do (
        if exist "%%i\VC\Auxiliary\Build\vcvars64.bat" set "VCVARS=%%i\VC\Auxiliary\Build\vcvars64.bat"
    )
)

rem 2. fallback: scan every version folder under the usual VS roots
if not defined VCVARS (
    for %%d in (
        "%ProgramFiles%\Microsoft Visual Studio"
        "%ProgramFiles(x86)%\Microsoft Visual Studio"
    ) do (
        if exist "%%~d" (
            for /d %%v in ("%%~d\*") do (
                if exist "%%v\VC\Auxiliary\Build\vcvars64.bat" set "VCVARS=%%v\VC\Auxiliary\Build\vcvars64.bat"
            )
        )
    )
)

if not defined VCVARS (
    echo [FAIL] vcvars64.bat not found. Install "Visual Studio Build Tools" with the C++ workload.
    exit /b 1
)

echo [OK] toolchain: %VCVARS%
call "%VCVARS%" >nul
if errorlevel 1 (
    echo [FAIL] vcvars64.bat returned an error
    exit /b 1
)

echo [..] compiling gamepad_hook.c
pushd "%HERE%"
cl /nologo /utf-8 /LD /O2 /MT gamepad_hook.c /Fe:gamepad_hook_v6.dll /link user32.lib advapi32.lib hid.lib cfgmgr32.lib
set "RC=!errorlevel!"
popd

if not "!RC!"=="0" (
    echo [FAIL] compile failed, exit code !RC!
    exit /b !RC!
)
if not exist "%OUT%" (
    echo [FAIL] compile reported success but produced no output: %OUT%
    exit /b 1
)
echo [OK] built %OUT%

rem 3. optional deploy into the project root (embedded by the C# app)
if /i "%~1"=="--deploy" (
    set "DST=%ROOT%\gamepad_hook.dll"
    if exist "!DST!" (
        if not exist "%ROOT%\backups" mkdir "%ROOT%\backups"
        set "STAMP="
        for /f "usebackq delims=" %%a in (`powershell -NoProfile -Command "Get-Date -Format yyyyMMdd-HHmmss"`) do set "STAMP=%%a"
        if not defined STAMP set "STAMP=backup"
        copy /y "!DST!" "%ROOT%\backups\gamepad_hook-!STAMP!.dll" >nul
        echo [OK] old dll backed up to backups\gamepad_hook-!STAMP!.dll
    )
    copy /y "%OUT%" "!DST!" >nul
    echo [OK] deployed to !DST!
)

endlocal
