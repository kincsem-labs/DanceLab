#!/bin/bash
# Verification captures for the teleport-clamp latch fix: 30 s windows at the
# delivery cadence (30 fps, authored placement, dynamic cam, GUI hidden).
set -u
cd /home/ebarleb/Bots/DanceLab
export DANCE_GAME_DATA=/home/ebarleb/Umamusume/umamusume_Data/Persistent
export DANCE_PLACEMENT=authored
export DANCE_CAM=dynamic
export DANCE_HIDE_GUI=1
export DANCE_CAP_FPS=30
export DANCE_SHOT_INTERVAL=1000
run() {
  local song=$1
  export DANCE_ROUTINE_ID="${song}_1st"
  export DANCE_CAP_LEN=30
  export DANCE_POS_LOG="Z:\\logs\\place_fixclamp_${song}.log"
  echo "=== START ${song} $(date -Is) ==="
  bash scripts/dance_wine_run.sh "fixclamp_${song}" 600 1200 official 0 0
  echo "=== DONE ${song} $(date -Is) ==="
  grep -m1 'captime done' "wine_logs/player_fixclamp_${song}.log" 2>/dev/null
}
run 1081
run 1048
echo ALL_FIXCLAMP_CAPTURES_DONE