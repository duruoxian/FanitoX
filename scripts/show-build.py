"""Prints the distinct errors and warnings from a dotnet build log (dotnet writes GBK on a zh-CN console)."""
import re
import sys

raw = open(sys.argv[1], "rb").read()
try:
    text = raw.decode("gbk")
except UnicodeDecodeError:
    text = raw.decode("utf-8", "replace")

seen = set()
for line in text.splitlines():
    if not re.search(r"error|warning|成功|失败", line):
        continue
    line = re.sub(r"\s+\[.*\]\s*$", "", line)  # drop the project suffix
    line = re.sub(r"^.*/Fanito/", "", line)
    line = re.sub(r"^.*\\Fanito\\", "", line)
    if line not in seen:
        seen.add(line)
        print(line[:280])
print(f"--- {len(seen)} distinct lines")
