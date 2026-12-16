#!/bin/bash
# Verification captures at the ACCEPTED reference cadence (15 fps, same as
# weight2.mp4): 30 s windows -> 450 frames, authored placement, dynamic cam.
set -u
cd /home/ebarleb/Bots/DanceLab
export DANCE_GAME_DATA=/home/ebarleb/Umamusume/umamusume_Data/Persistent
export DANCE_PLACEMENT=authored
export DANCE_CAM=dynamic
export DANCE_HIDE_GUI=1
export DANCE_CAP_FPS=15
export DANCE_SHOT_INTERVAL=1000
run() {
  local song=$1
  export DANCE_ROUTINE_ID="${song}_1st"
  export DANCE_CAP_LEN=30
  export DANCE_POS_LOG="Z:\\logs\\place_cap15_${song}.log"
  echo "=== START ${song} $(date -Is) ==="
  bash scripts/dance_wine_run.sh "cap15_${song}" 600 600 official 0 0
  echo "=== DONE ${song} $(date -Is) ==="
  grep -m1 'captime done' "wine_logs/player_cap15_${song}.log" 2>/dev/null
}
run 1081
run 1048
echo ALL_CAP15_CAPTURES_DONE