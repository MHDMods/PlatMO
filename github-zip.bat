@echo off
rem Makes platmo-iphone.zip: the source GitHub needs to build the iPhone app. Your server address, accounts, keys and passwords are not in it.
setlocal
cd /d "%~dp0"
where node >nul 2>nul
if errorlevel 1 (echo Node.js is needed. Run start-server.bat of this version once, it installs it. & goto end)
node github-zip.js %*
:end
echo.
pause
