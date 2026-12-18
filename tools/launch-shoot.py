"""Launches Fanito without elevation with arbitrary app args, waits, captures one window by title, exits.

Usage: python launch-shoot.py <exe> <mode: demo|no-elevate> <out.png> <seconds> <window-title> [app args...]
"""
import os
import subprocess
import sys
import time

exe, mode, out, wait, title = sys.argv[1], sys.argv[2], sys.argv[3], float(sys.argv[4]), sys.argv[5]
app_args = sys.argv[6:]
here = os.path.dirname(os.path.abspath(__file__))
env = os.environ.copy()  # set DOTNET_ROOT in the environment when using a portable SDK
flags = ["--demo"] if mode == "demo" else ["--no-elevate"]

proc = subprocess.Popen([exe, *flags, *app_args], env=env, cwd=os.path.dirname(exe),
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
time.sleep(wait)
alive = proc.poll() is None
print("alive after", wait, "s:", alive, "" if alive else f"(exit code {proc.returncode})")
subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                os.path.join(here, "screenshot.ps1"), "-Out", out, "-WindowTitle", title], check=False)
subprocess.run([exe, *flags, "--exit"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
try:
    proc.wait(timeout=8)
    print("closed cleanly")
except subprocess.TimeoutExpired:
    proc.kill()
    print("had to kill")
