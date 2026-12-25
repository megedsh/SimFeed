#!/bin/sh
# Saves pictures from a camera's real video stream, so they show what a viewer gets: rendered, encoded, sent and decoded.
# Usage: tools/grab-frames.sh <rtsp address> <folder> [pictures] [seconds between them]
set -eu
[ $# -ge 2 ] || { sed -n '2,3p' "$0"; exit 1; }
ffmpeg="$(cd "$(dirname "$0")" && pwd)/bin/ffmpeg"
[ -x "$ffmpeg" ] || ffmpeg=ffmpeg
mkdir -p "$2"
"$ffmpeg" -hide_banner -loglevel error -y -rtsp_transport tcp -i "$1" -vf "fps=1/${4:-5}:start_time=0:round=up,scale=in_color_matrix=bt709,format=gbrp" -frames:v "${3:-1}" -q:v 2 "$2/$(date +%H%M%S)-%03d.jpg"
ls "$2"
