@echo off
REM Builds dist\XProtectAssistant.exe (run on Windows with Python 3.10+ installed)
cd /d "%~dp0"

if not exist .venv-build (
    python -m venv .venv-build || goto :fail
)
call .venv-build\Scripts\activate.bat
python -m pip install --upgrade pip || goto :fail
pip install -r requirements.txt pyinstaller || goto :fail

pyinstaller --noconfirm --clean --onefile --name XProtectAssistant ^
  --icon "static\icon.ico" ^
  --add-data "static;static" ^
  --add-data "data;data" ^
  --add-data ".env.example;." ^
  --add-data "VERSION;." ^
  --collect-all anthropic ^
  --collect-all openai ^
  --hidden-import uvicorn.logging ^
  --hidden-import uvicorn.loops.auto ^
  --hidden-import uvicorn.protocols.http.auto ^
  --hidden-import uvicorn.protocols.websockets.auto ^
  --hidden-import uvicorn.lifespan.on ^
  launcher.py || goto :fail

copy /Y .env.example dist\.env.example >nul
echo.
echo Done: dist\XProtectAssistant.exe
echo Put your .env next to the exe (copy the one in this folder), or just run it and it will create one.
pause
goto :eof

:fail
echo.
echo Build failed. See the messages above.
pause
exit /b 1
