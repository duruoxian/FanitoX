"""Runs Fanito without elevation in a chosen mode, waits, captures the panel window and exits the app.

Usage: python run-and-shoot.py <exe> <mode: demo|no-elevate> <out.png> [seconds] [extra app args...]
The optional extra args let a second instance drive the running one (e.g. --settings or --exit).
"""
import os
import subprocess
import sys
import time

exe, mode, out = sys.argv[1], sys.argv[2], sys.argv[3]
wait = float(sys.argv[4]) if len(sys.argv) > 4 else 6.0
extra = sys.argv[5:]
here = os.path.dirname(os.path.abspath(__file__))
env = os.environ.copy()  # set DOTNET_ROOT in the environment when using a portable SDK
flags = ["--demo"] if mode == "demo" else ["--no-elevate"]

proc = subprocess.Popen([exe, *flags, "--panel"], env=env, cwd=os.path.dirname(exe),
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
time.sleep(wait)
alive = proc.poll() is None
print("alive after", wait, "s:", alive, "" if alive else f"(exit code {proc.returncode})")
if extra:
    subprocess.run([exe, *flags, *extra], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(2.5)
subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                os.path.join(here, "screenshot.ps1"), "-Out", out, "-WindowTitle", "Fanito"], check=False)
if extra and "--exit" in extra:
    try:
        proc.wait(timeout=8)
        print("closed cleanly")
    except subprocess.TimeoutExpired:
        proc.kill()
        print("had to kill")
else:
    subprocess.run([exe, *flags, "--exit"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        proc.wait(timeout=8)
        print("closed cleanly")
    except subprocess.TimeoutExpired:
        proc.kill()
        print("had to kill")
