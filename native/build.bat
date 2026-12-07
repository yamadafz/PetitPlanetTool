@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
cl /nologo /utf-8 /LD /O2 /MT gamepad_hook.c /Fe:gamepad_hook_v6.dll /link user32.lib advapi32.lib hid.lib cfgmgr32.lib
