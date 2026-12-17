#!/bin/bash
# EXPERIMENT: dynamic mode (authored placement) but all five dancers START on
# the practice room's even lane line (the static-mode lineup), then let the
# choreography carry them. Toggle: DANCE_EVEN_OPENING=1 (default off).
# Same cadence/framing as the accepted weight2 reference: 15 fps, 450 frames.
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
  export DANCE_POS_LOG="Z:\\logs\\place_evenopen_${song}.log"
  echo "=== START ${song} $(date -Is) ==="
  bash scripts/dance_wine_run.sh "evenopen_${song}" 600 600 official 0 0
  echo "=== DONE ${song} $(date -Is) ==="
  grep -m1 'captime done' "wine_logs/player_evenopen_${song}.log" 2>/dev/null
}
for s in "$@"; do run "$s"; done
echo ALL_EVENOPEN_CAPTURES_DONE
