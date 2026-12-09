@echo off
setlocal enabledelayedexpansion

rem Build the hook DLL, then publish the toolbox as two standalone .exe files:
rem   publish\self-contained\...exe  bundles the .NET runtime, runs anywhere (large)
rem   publish\framework\...exe       needs .NET 10 Desktop Runtime installed (small)
rem
rem Usage:
rem   build_exe.bat                    test build, same as --test
rem   build_exe.bat --menu             interactive menu
rem   build_exe.bat --test             testing build: framework-dependent only (fast)
rem   build_exe.bat --pack             release build: self-contained only
rem   build_exe.bat --all              build both
rem   build_exe.bat --self             build only the self-contained one
rem   build_exe.bat --fw               build only the framework-dependent one
rem   build_exe.bat --all -v 2.6.0     also stamp the version shown in the UI title bar
rem
rem Version defaults to the <Version> value in PetitPlanetTool.csproj.

set "ROOT=%~dp0"
set "MODE="
set "APPVER="

:parse
if "%~1"=="" goto :parsed
if /i "%~1"=="-v"        (
    set "APPVER=%~2"
    shift
    shift
    goto :parse
)
if /i "%~1"=="--version" (
    set "APPVER=%~2"
    shift
    shift
    goto :parse
)
if not defined MODE set "MODE=%~1"
shift
goto :parse

:parsed
set "VERARG="
if defined APPVER (
    set "VERARG=-p:Version=!APPVER!"
    echo [OK] version override: !APPVER!
)

if not defined MODE goto :fw
if /i "%MODE%"=="--menu" goto :menu
if /i "%MODE%"=="-m"    goto :menu
goto :dispatch

:menu
echo   Which build?
echo     1  test            framework-dependent only, fast  ^(for testing^)
echo     2  pack            self-contained only             ^(for release^)
echo     3  both            self-contained + framework-dependent
echo     4  self-contained  no .NET runtime needed, large file
echo     5  framework       needs .NET 10 Desktop Runtime, small file
echo.
set "PICK="
set /p "PICK=Enter 1/2/3/4/5 [1]: "
if not defined PICK set "PICK=1"
if "%PICK%"=="1" goto :fw
if "%PICK%"=="2" goto :self
if "%PICK%"=="3" goto :both
if "%PICK%"=="4" goto :self
if "%PICK%"=="5" goto :fw
echo [FAIL] invalid choice: %PICK%
exit /b 1

:dispatch
if /i "%MODE%"=="--test" goto :fw
if /i "%MODE%"=="-t"    goto :fw
if /i "%MODE%"=="--pack" goto :self
if /i "%MODE%"=="-p"    goto :self
if /i "%MODE%"=="--all"  goto :both
if /i "%MODE%"=="--self" goto :self
if /i "%MODE%"=="--fw"   goto :fw
echo [FAIL] unknown option: %MODE%
echo        use --test, --pack, --all, --self or --fw
exit /b 1

:both
call :build_dll
if errorlevel 1 exit /b 1
call :publish_self
if errorlevel 1 exit /b 1
call :publish_fw
if errorlevel 1 exit /b 1
goto :done

:self
call :build_dll
if errorlevel 1 exit /b 1
call :publish_self
if errorlevel 1 exit /b 1
goto :done

:fw
call :build_dll
if errorlevel 1 exit /b 1
call :publish_fw
if errorlevel 1 exit /b 1
goto :done

:build_dll
echo.
echo === hook DLL ===
call "%ROOT%native\build.bat" --deploy
exit /b %errorlevel%

:publish_self
echo.
echo === self-contained (no .NET runtime needed) ===
if exist "%ROOT%publish\self-contained" rmdir /s /q "%ROOT%publish\self-contained"
dotnet publish "%ROOT%PetitPlanetTool.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:AssemblyName=PetitPlanetTool_without-net %VERARG% -o "%ROOT%publish\self-contained"
if errorlevel 1 (
    echo [FAIL] self-contained publish failed
    exit /b 1
)
echo [OK] publish\self-contained\PetitPlanetTool_without-net.exe
exit /b 0

:publish_fw
echo.
echo === framework-dependent (needs .NET 10 Desktop Runtime) ===
if exist "%ROOT%publish\framework" rmdir /s /q "%ROOT%publish\framework"
rem NETSDK1176: compression is only supported for self-contained single-file bundles
dotnet publish "%ROOT%PetitPlanetTool.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -p:AssemblyName=PetitPlanetTool_with-net %VERARG% -o "%ROOT%publish\framework"
if errorlevel 1 (
    echo [FAIL] framework-dependent publish failed
    exit /b 1
)
echo [OK] publish\framework\PetitPlanetTool_with-net.exe
exit /b 0

:done
echo.
echo === output ===
if exist "%ROOT%publish\self-contained\*.exe" (
    echo   publish\self-contained\PetitPlanetTool_without-net.exe   no .NET runtime needed
    for %%f in ("%ROOT%publish\self-contained\*.exe") do echo     self-contained: %%~nxf  %%~zf bytes
)
if exist "%ROOT%publish\framework\*.exe" (
    echo   publish\framework\PetitPlanetTool_with-net.exe          needs .NET 10 Desktop Runtime
    for %%f in ("%ROOT%publish\framework\*.exe")      do echo     framework:      %%~nxf  %%~zf bytes
)
endlocal
