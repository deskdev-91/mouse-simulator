@echo off
chcp 65001 >nul
title 发布到 GitHub - 鼠标模拟器
cd /d "%~dp0"
set "GIT=C:\Program Files\Git\cmd\git.exe"
if not exist "%GIT%" set "GIT=git"
echo 正在推送到 https://github.com/deskdev-91/mouse-simulator
echo 首次运行会弹出 GitHub 登录：设备码已自动复制到剪贴板，
echo 在打开的浏览器页面里按 Ctrl+V 粘贴，点“授权”即可，之后会自动上传。
echo.
"%GIT%" push -u origin main
echo.
if errorlevel 1 (
  echo 上传失败，把上面的报错发我。
) else (
  echo 上传完成：https://github.com/deskdev-91/mouse-simulator
)
pause