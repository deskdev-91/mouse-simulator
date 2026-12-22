@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe

"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 ^
  /out:鼠标模拟器.exe /win32icon:source\app-mouse.ico ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  source\鼠标模拟器.cs

if errorlevel 1 (
  echo.
  echo 编译失败，看上面的错误。
) else (
  echo.
  echo 编译完成：鼠标模拟器.exe
)
pause
