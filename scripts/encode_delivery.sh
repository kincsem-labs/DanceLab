#!/bin/bash
# Encode one delivery capture under the 20MB Discord cap with a guaranteed size.
#   encode_delivery.sh TAG SONG OUT
# Two-pass ABR: video target 850k + 128k aac -> worst case (147s song) ~18MB.
set -euo pipefail
ROOT=/home/ebarleb/Bots/DanceLab
FF=${DANCE_FFMPEG:-/home/ebarleb/.hermes/tools/ffmpeg-9.0.1-linux-x64/bin/ffmpeg}
TAG=$1
SONG=$2
OUT=$3
MAXF=${4:-0}   # optional frame cap: encode only the first MAXF frames (0 = all)
FPS=${DANCE_CAP_FPS:-30}
VID_K=850
AUD_K=128
SRC="$ROOT/shots/$TAG"
WAV=${DANCE_AUDIO_BANK:-/home/ebarleb/dancelab-audio/song_${SONG}_full.wav}
TMP=$(mktemp -d /home/ebarleb/.hermes/cache/scratch/enc_XXXXXX)
trap 'rm -rf "$TMP"' EXIT

if [ ! -f "$WAV" ]; then echo "NO_AUDIO_BANK $WAV"; exit 1; fi

i=0
for f in $(ls "$SRC"/${TAG}_[0-9][0-9][0-9][0-9][0-9].jpg 2>/dev/null | sort); do
  if [ "$MAXF" -gt 0 ] && [ "$i" -ge "$MAXF" ]; then break; fi
  ln "$f" "$TMP/$(printf '%05d' $i).jpg"
  i=$((i+1))
done
echo "SEQ_FRAMES=$i"
if [ "$i" -lt 100 ]; then echo "TOO_FEW_FRAMES"; exit 1; fi

# pass 1
"$FF" -y -hide_banner -loglevel error -framerate $FPS -i "$TMP/%05d.jpg" \
  -c:v libx264 -pix_fmt yuv420p -b:v ${VID_K}k -pass 1 -passlogfile "$TMP/2pass" \
  -preset fast -an -f null /dev/null
# pass 2 + audio mux
"$FF" -y -hide_banner -loglevel error -framerate $FPS -i "$TMP/%05d.jpg" \
  -i "$WAV" \
  -map 0:v:0 -map 1:a:0 \
  -c:v libx264 -pix_fmt yuv420p -b:v ${VID_K}k -pass 2 -passlogfile "$TMP/2pass" \
  -preset fast -c:a aac -b:a ${AUD_K}k -shortest -movflags +faststart "$OUT"

SZ=$(stat -c%s "$OUT")
echo "ENCODE_DONE $OUT ${SZ} bytes ($((SZ/1048576)) MB)"
if [ "$SZ" -gt $((20*1024*1024)) ]; then echo "OVER_20MB"; exit 1; fi
