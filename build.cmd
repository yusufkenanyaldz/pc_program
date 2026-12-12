@echo off
rem Modern Fences'i kendi Windows bilgisayarinda derler.
rem   build.cmd          -> publish\ klasorune calisan surumu uretir
rem   build.cmd setup    -> ayrica kurulum sihirbazini derler (Inno Setup gerekir)
setlocal

echo [1/2] Yayinlaniyor (self-contained, win-x64)...
dotnet publish ModernFences\ModernFences.csproj -c Release -r win-x64 --self-contained true -p:DebugType=none -o publish
if errorlevel 1 goto hata

if /i not "%~1"=="setup" goto atla

echo [2/2] Kurulum sihirbazi derleniyor...
set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" goto yokinno

rem OneDrive kilitleme hatasini (EndUpdateResource 110) onlemek icin gecici klasore derleyip kopyalar
set "TMP_OUT=%TEMP%\ModernFences-Setup-Out"
if not exist "%TMP_OUT%" mkdir "%TMP_OUT%"
"%ISCC%" /O"%TMP_OUT%" installer\ModernFences.iss
if errorlevel 1 goto hata

if not exist "installer\Output" mkdir "installer\Output"
copy /Y "%TMP_OUT%\ModernFences-Setup-x64.exe" "installer\Output\ModernFences-Setup-x64.exe" >nul
if errorlevel 1 goto hata
echo Kurulum dosyasi: installer\Output\ModernFences-Setup-x64.exe
goto bitti

:atla
echo [2/2] Atlandi. Calistirmak icin: publish\ModernFences.exe
goto bitti

:yokinno
echo Inno Setup 6 bulunamadi.
echo https://jrsoftware.org/isdl.php adresinden kurup tekrar deneyin.
goto hata

:bitti
echo Bitti.
exit /b 0

:hata
echo HATA: islem tamamlanamadi.
exit /b 1
