@echo off
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set NET=C:\Windows\Microsoft.NET\Framework64\v4.0.30319
set WPF=%NET%\WPF
set WINMD=C:\Windows\System32\WinMetadata

echo Mengompilasi LensaTerjemah.exe (0 MB download)...
"%CSC%" /nologo /target:winexe /optimize+ /out:"%~dp0LensaTerjemah.exe" ^
  /r:"%WPF%\PresentationFramework.dll" ^
  /r:"%WPF%\PresentationCore.dll" ^
  /r:"%WPF%\WindowsBase.dll" ^
  /r:"%NET%\System.Xaml.dll" ^
  /r:"%NET%\System.Drawing.dll" ^
  /r:"%NET%\System.Windows.Forms.dll" ^
  /r:"%NET%\System.Net.Http.dll" ^
  /r:"%NET%\System.Web.Extensions.dll" ^
  /r:"%NET%\System.Runtime.WindowsRuntime.dll" ^
  /r:"%NET%\System.Runtime.dll" ^
  /r:"%WINMD%\Windows.Foundation.winmd" ^
  /r:"%WINMD%\Windows.Globalization.winmd" ^
  /r:"%WINMD%\Windows.Graphics.winmd" ^
  /r:"%WINMD%\Windows.Media.winmd" ^
  /r:"%WINMD%\Windows.Security.winmd" ^
  /r:"%WINMD%\Windows.Storage.winmd" ^
  "%~dp0Win32Helper.cs" "%~dp0OcrService.cs" "%~dp0ConfigAndTranslate.cs" "%~dp0Program.cs"

if errorlevel 1 (
  echo.
  echo [GAGAL] Kompilasi menemukan error.
  exit /b 1
)

echo [SUKSES] LensaTerjemah.exe berhasil dibuat!
endlocal
