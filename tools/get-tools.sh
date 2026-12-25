#!/bin/sh
# Downloads ffmpeg (an LGPL build) into tools/bin on Linux x64. Not needed when ffmpeg is already installed.
set -eu
bin="$(cd "$(dirname "$0")" && pwd)/bin"
temp="$(mktemp -d)"
trap 'rm -rf "$temp"' EXIT
mkdir -p "$bin"
curl -fsSL -o "$temp/ffmpeg.tar.xz" https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n8.1-latest-linux64-lgpl-8.1.tar.xz
tar -xJf "$temp/ffmpeg.tar.xz" -C "$temp" --strip-components=1
cp "$temp/bin/ffmpeg" "$bin/ffmpeg"
cp "$temp/LICENSE.txt" "$bin/ffmpeg-LICENSE.txt"
"$bin/ffmpeg" -hide_banner -version | head -n 1
