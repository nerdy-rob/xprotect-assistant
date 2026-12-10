"""Entry point for the packaged XProtect Assistant (also works as `python launcher.py`).

First run: creates .env next to the program, opens it for editing, then starts the server
and opens your browser.
"""
from __future__ import annotations

import os
import shutil
import socket
import sys
import threading
import time
import webbrowser
from pathlib import Path

FROZEN = getattr(sys, "frozen", False)
APP_DIR = Path(sys.executable).parent if FROZEN else Path(__file__).parent
RESOURCE_DIR = Path(getattr(sys, "_MEIPASS", APP_DIR))


def open_in_editor(path: Path) -> None:
    """Open a file for editing. Windows has no default app for .env files, so use Notepad there."""
    try:
        if os.name == "nt":
            import subprocess
            subprocess.Popen(["notepad.exe", str(path)])
        else:
            print(f"Edit it with any text editor: {path}")
    except OSError:
        print(f"Could not open an editor. Edit this file by hand: {path}")


def ensure_env() -> None:
    env = APP_DIR / ".env"
    if env.exists():
        return
    example = next((p for p in (APP_DIR / ".env.example", RESOURCE_DIR / ".env.example") if p.exists()), None)
    if example:
        shutil.copyfile(example, env)
    else:
        env.write_text("AI_PROVIDER=anthropic\nANTHROPIC_API_KEY=\nOPENAI_API_KEY=\n", encoding="utf-8")
    print(f"\nFirst run: created {env}")
    print("Set AI_PROVIDER and add your API key (ANTHROPIC_API_KEY or OPENAI_API_KEY),")
    print("or for a local model set AI_PROVIDER=local and LOCAL_MODEL (for example qwen3.5:4b).")
    print("Save the file, then come back here.")
    open_in_editor(env)
    try:
        input("Press Enter to start the app... ")
    except EOFError:
        pass


def wait_and_open(host: str, port: int) -> None:
    for _ in range(100):
        try:
            with socket.create_connection((host, port), timeout=0.3):
                webbrowser.open(f"http://{host}:{port}")
                return
        except OSError:
            time.sleep(0.2)


def port_in_use(host: str, port: int) -> bool:
    with socket.socket() as s:
        return s.connect_ex((host, port)) == 0


def main() -> int:
    ensure_env()

    import uvicorn
    from main import app, key_configured, PROVIDER, APP_VERSION  # noqa: E402  (imports after .env exists)

    # Imported lazily inside main.py; naming them here lets PyInstaller bundle them.
    import anthropic  # noqa: F401
    import openai  # noqa: F401

    host = os.getenv("HOST", "127.0.0.1")
    port = int(os.getenv("PORT", "8000"))

    if port_in_use(host, port):
        print(f"Port {port} is already in use. If XProtect Assistant is already running, "
              f"open http://{host}:{port}. Otherwise change PORT in .env.")
        input("Press Enter to close... ")
        return 1

    if not key_configured():
        print(f"Warning: '{PROVIDER}' is not configured (API key or LOCAL_MODEL missing). Edit {APP_DIR / '.env'} and restart.")

    print(f"XProtect Assistant {APP_VERSION} running at http://{host}:{port}  (close this window or press Ctrl+C to stop)")
    threading.Thread(target=wait_and_open, args=(host, port), daemon=True).start()
    uvicorn.run(app, host=host, port=port, log_level="info", use_colors=False)  # old consoles print raw colour codes
    return 0


if __name__ == "__main__":
    sys.exit(main())
