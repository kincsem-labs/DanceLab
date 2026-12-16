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
# owner's settled wide framing: padding 0.8 -> centres reach 1/(1+0.8)=0.556
# of the half width (same constraint the pre-rework runtime shipped)
export DANCE_CAM_SPAN_FILL=0.556
run() {
  local song=$1
  export DANCE_ROUTINE_ID="${song}_1st"
  export DANCE_CAP_LEN=30
  export DANCE_POS_LOG="Z:\\logs\\place_camwide_${song}.log"
  echo "=== START ${song} $(date -Is) ==="
  bash scripts/dance_wine_run.sh "camwide_${song}" 600 600 official 0 0
  echo "=== DONE ${song} $(date -Is) ==="
  grep -m1 'captime done' "wine_logs/player_camwide_${song}.log" 2>/dev/null
}
run 1081
run 1048
echo ALL_CAP15_CAPTURES_DONE