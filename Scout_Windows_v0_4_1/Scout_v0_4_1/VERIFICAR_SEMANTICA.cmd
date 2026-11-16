@echo off
setlocal
set "SCOUT_PYTHON=%LOCALAPPDATA%\Scout\semantic-runtime\.venv\Scripts\python.exe"
if not exist "%SCOUT_PYTHON%" (
  echo Falta el modulo opcional. Ejecuta INSTALAR_SEMANTICA.cmd primero.
  pause
  exit /b 1
)
"%SCOUT_PYTHON%" "%~dp0semantic\verify_runtime.py"
set "SCOUT_RESULT=%ERRORLEVEL%"
pause
exit /b %SCOUT_RESULT%
