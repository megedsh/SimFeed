@echo off
rem Builds and starts the server and the tester. Give the name of a sample to start with: run-tester "Munich airport traffic"
cd /d "%~dp0.."
dotnet build src\SimFeed.Server -c Release -v q --nologo || goto failed
dotnet build clients\SimFeed.Tester -c Release -v q --nologo || goto failed
start "SimFeed server" /min /d "%cd%\src\SimFeed.Server" "%cd%\src\SimFeed.Server\bin\Release\net10.0\SimFeed.Server.exe"
timeout /t 4 /nobreak >nul
if "%~1"=="" (start "" clients\SimFeed.Tester\bin\Release\net10.0-windows\SimFeed.Tester.exe) else (start "" clients\SimFeed.Tester\bin\Release\net10.0-windows\SimFeed.Tester.exe --sample "%~1")
exit /b
:failed
pause
