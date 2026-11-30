"""Builds dist/PapersPleaseCoop-Setup.bat: a .bat that carries the PowerShell setup and the mod DLL.

Usage: py -3 -I build-installer.py <path to PapersPleaseCoop.dll> <mod version> <out dir>
"""
import base64
import hashlib
import pathlib
import sys
import textwrap

here = pathlib.Path(__file__).resolve().parent
dll = pathlib.Path(sys.argv[1]).read_bytes()
version = sys.argv[2]
out_dir = pathlib.Path(sys.argv[3])

# cmd runs the header and stops at "exit /b"; PowerShell sees the header as a block comment
# (<# ... #>) and runs the rest. %* passes the arguments through.
header = r"""<# : Papers, Please Co-op setup. Double-click to install, update or uninstall.
@echo off
setlocal
set "PPCOOP_SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "& ([ScriptBlock]::Create([IO.File]::ReadAllText($env:PPCOOP_SELF))) %*"
set "PPCOOP_RC=%ERRORLEVEL%"
if not "%PPCOOP_NOPAUSE%"=="1" pause
exit /b %PPCOOP_RC%
#>
"""

body = (here / "setup-template.ps1").read_text(encoding="utf-8")
b64 = "\n".join(textwrap.wrap(base64.b64encode(dll).decode("ascii"), 120))
body = (body.replace("@@MOD_VERSION@@", version)
            .replace("@@MOD_SHA256@@", hashlib.sha256(dll).hexdigest())
            .replace("@@MOD_BASE64@@", b64))
assert "@@" not in body, "unreplaced placeholder"

out_dir.mkdir(parents=True, exist_ok=True)
out = out_dir / "PapersPleaseCoop-Setup.bat"
out.write_bytes((header + body).replace("\r\n", "\n").replace("\n", "\r\n").encode("utf-8"))
print(f"{out}  {out.stat().st_size} bytes  mod sha256 {hashlib.sha256(dll).hexdigest()}")
