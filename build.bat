@echo off
chcp 65001 >nul
setlocal

set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo [ERROR] 未找到 Windows 内置 .NET 4.x 编译器：%CSC%
    pause
    exit /b 1
)

if not exist "dist" mkdir "dist"
echo 正在编译 阿斯兰卡嘉莉_桌面桌宠.exe ...
"%CSC%" /nologo /target:winexe /optimize+ /utf8output ^
    /win32icon:"src\pet_icon.ico" ^
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    /out:"dist\阿斯兰卡嘉莉_桌面桌宠.exe" ^
    "src\AsuCagaDesktopPet.cs" "src\SpritesData.cs"

if errorlevel 1 (
    echo [ERROR] 编译失败！
    pause
    exit /b 1
)

echo.
echo [OK] 编译成功！已输出到：dist\阿斯兰卡嘉莉_桌面桌宠.exe
pause
