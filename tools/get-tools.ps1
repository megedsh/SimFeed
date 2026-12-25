# Downloads ffmpeg (an LGPL build, with the encoders of NVIDIA, Intel and AMD cards) into tools/bin on Windows.
# The NVIDIA encoder needs graphics driver 570 or newer. With an older one, SimFeed encodes on the CPU.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # the progress bar makes the download many times slower
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$bin = Join-Path $PSScriptRoot 'bin'
$temp = Join-Path ([IO.Path]::GetTempPath()) "simfeed-ffmpeg-$PID"
New-Item -ItemType Directory -Force $bin, $temp | Out-Null
try {
    Invoke-WebRequest -UseBasicParsing 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-n8.1-latest-win64-lgpl-8.1.zip' -OutFile "$temp\ffmpeg.zip"
    Expand-Archive "$temp\ffmpeg.zip" $temp
    $build = Get-ChildItem $temp -Directory | Select-Object -First 1
    Copy-Item "$($build.FullName)\bin\ffmpeg.exe" $bin -Force
    Copy-Item "$($build.FullName)\LICENSE.txt" "$bin\ffmpeg-LICENSE.txt" -Force
}
finally { Remove-Item -Recurse -Force $temp }
& "$bin\ffmpeg.exe" -hide_banner -version | Select-Object -First 1
