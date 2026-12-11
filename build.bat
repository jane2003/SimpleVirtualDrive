@echo off
chcp 65001 >nul
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ ^
  /out:"%~dp0SimpleVirtualDrive.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll ^
  "%~dp0Program.cs" "%~dp0MainForm.cs" "%~dp0IsoMounter.cs" "%~dp0IsoCreator.cs" "%~dp0AudioCdCreator.cs"
if %errorlevel% equ 0 (
  echo 编译成功: %~dp0SimpleVirtualDrive.exe
) else (
  echo 编译失败!
)
pause
