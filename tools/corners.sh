#!/usr/bin/env bash
# Enlarges the four corners of a panel capture (taken with tools/screenshot.ps1 -Padding 24).
# Usage: bash tools/corners.sh <capture.png> <output-prefix>
in="$1"; out="$2"
pwsh -NoProfile -File "$(dirname "$0")/zoom-crop.ps1" -In "$(cygpath -m "$in")" -Out "$out-tl.png" -X 18 -Y 6 -W 120 -H 70 -Scale 6
pwsh -NoProfile -File "$(dirname "$0")/zoom-crop.ps1" -In "$(cygpath -m "$in")" -Out "$out-tr.png" -X 530 -Y 6 -W 112 -H 70 -Scale 6
pwsh -NoProfile -File "$(dirname "$0")/zoom-crop.ps1" -In "$(cygpath -m "$in")" -Out "$out-bl.png" -X 18 -Y 1322 -W 120 -H 62 -Scale 6
pwsh -NoProfile -File "$(dirname "$0")/zoom-crop.ps1" -In "$(cygpath -m "$in")" -Out "$out-br.png" -X 530 -Y 1322 -W 112 -H 62 -Scale 6
