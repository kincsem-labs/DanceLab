#!/bin/bash
# VERIFICATION CAPTURE: even-row opening + frame-0 seam-window fix (!discontinuous).
# Same cadence/framing as the accepted weight2 reference: 15 fps, 450 frames (30 s).
set -u
cd /home/ebarleb/Bots/DanceLab
export DANCE_GAME_DATA=/home/ebarleb/Umamusume/umamusume_Data/Persistent
export DANCE_PLACEMENT=authored
export DANCE_CAM=dynamic
export DANCE_HIDE_GUI=1
export DANCE_CAP_FPS=15
export DANCE_SHOT_INTERVAL=1000
export DANCE_CAM_SPAN_FILL=0.556
export DANCE_EVEN_OPENING=1
run() {
  local song=$1
  export DANCE_ROUTINE_ID="${song}_1st"
  export DANCE_CAP_LEN=30
  export DANCE_POS_LOG="Z:\\logs\\place_bakefix_${song}.log"
  echo "=== START ${song} $(date -Is) ==="
  bash scripts/dance_wine_run.sh "bakefix_${song}" 600 600 official 0 0
  echo "=== DONE ${song} $(date -Is) ==="
  grep -m1 'captime done' "wine_logs/player_seamguard_${song}.log" 2>/dev/null
}
for s in "$@"; do run "$s"; done
echo ALL_SEAMGUARD_CAPTURES_DONE