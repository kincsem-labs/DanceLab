#!/bin/bash
# Encode one capture's frames and mux the game's own instrumental bank.
#   mux_delivery.sh TAG SONG OUT [START]
#
# the frames are the capture's indexed series, so frame index / fps is the
# song time from song zero and the audio slice starts at the song window's
# own timestamp with no added offset.
set -euo pipefail
ROOT=/home/ebarleb/Bots/DanceLab
FF=${DANCE_FFMPEG:-/home/ebarleb/.hermes/tools/ffmpeg-9.0.1-linux-x64/bin/ffmpeg}
TAG=$1
SONG=$2
OUT=$3
FPS=${DANCE_CAP_FPS:-15}
LEN=${DANCE_CAP_LEN:-60}
START=${4:-0}
SRC="$ROOT/shots/$TAG"
WAV=${DANCE_AUDIO_BANK:-/home/ebarleb/dancelab-audio/song_${SONG}_full.wav}

if [ ! -f "$WAV" ]; then
  echo "NO_AUDIO_BANK $WAV"
  exit 1
fi

# the capture directory can hold BOTH the indexed series and the stamped
# series. only the indexed one matches ffmpeg's %05d pattern.
SEQ=$(mktemp -d /home/ebarleb/.hermes/cache/scratch/seq_XXXXXX)
trap 'rm -rf "$SEQ"' EXIT
i=0
for f in $(ls "$SRC"/${TAG}_[0-9][0-9][0-9][0-9][0-9].jpg 2>/dev/null | sort); do
  ln "$f" "$SEQ/$(printf '%05d' $i).jpg"
  i=$((i+1))
done
echo "SEQ_FRAMES=$i"
if [ "$i" -lt 100 ]; then echo "TOO_FEW_FRAMES"; exit 1; fi

"$FF" -y -hide_banner -loglevel error -framerate $FPS -i "$SEQ/%05d.jpg" \
  -ss "$START" -i "$WAV" \
  -map 0:v:0 -map 1:a:0 \
  -c:v libx264 -pix_fmt yuv420p -crf 20 -preset fast \
  -c:a aac -b:a 160k \
  -t "$LEN" -movflags +faststart "$OUT"

"$FF" -v error -i "$OUT" -f null - 2>&1 | head -5
echo "MUX_DONE $OUT"
