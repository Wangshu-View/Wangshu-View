@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
cd /d %~dp0
cl /nologo /O2 /EHsc /std:c++17 /utf-8 /LD wsdraw_dx.cpp /Fe:..\WSDrawDx.dll /link d3d11.lib dxgi.lib d3dcompiler.lib user32.lib gdi32.lib
