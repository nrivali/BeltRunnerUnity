@echo off
rem Builds the Windows player with the Unity 6000.6.0f1 editor, then starts it. Close the game and the editor first.
setlocal
cd /d "%~dp0"
set "UNITY=C:\Program Files\Unity 6000.6.0f1\Editor\Unity.exe"
if not exist "%UNITY%" ( echo Unity was not found at "%UNITY%" & pause & exit /b 1 )
tasklist /fi "imagename eq BeltRunner.exe" | find /i "BeltRunner.exe" >nul && ( echo Belt Runner is running. Close it, then run this again. & pause & exit /b 1 )
if not exist Logs mkdir Logs
echo Building Belt Runner. This can take several minutes...
"%UNITY%" -batchmode -nographics -quit -projectPath "%CD%" -executeMethod Build.Player -logFile Logs\build.log
if errorlevel 1 ( echo BUILD FAILED. See Logs\build.log & pause & exit /b 1 )
echo Build finished. Starting the game.
start "" "%~dp0Builds\Windows\BeltRunner.exe" %*
