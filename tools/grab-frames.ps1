# Saves pictures from a camera's real video stream, so they show what a viewer gets: rendered, encoded, sent and decoded.
# Usage: tools\grab-frames.ps1 <rtsp address> <folder> [-Count 1] [-Every 5]
param([Parameter(Mandatory)][string]$Address, [Parameter(Mandatory)][string]$Folder, [int]$Count = 1, [double]$Every = 5)
$ffmpeg = Join-Path $PSScriptRoot 'bin\ffmpeg.exe'
if (-not (Test-Path $ffmpeg)) { $ffmpeg = 'ffmpeg' }
New-Item -ItemType Directory -Force $Folder | Out-Null
$rate = (1 / $Every).ToString([Globalization.CultureInfo]::InvariantCulture)
& $ffmpeg -hide_banner -loglevel error -y -rtsp_transport tcp -i $Address -vf "fps=${rate}:start_time=0:round=up,scale=in_color_matrix=bt709,format=gbrp" -frames:v $Count -q:v 2 "$Folder/$(Get-Date -Format HHmmss)-%03d.jpg"
Get-ChildItem $Folder -Name
