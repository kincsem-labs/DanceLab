#!/bin/bash
# Runs the dance lab windows player under wine + dxvk inside a container and
# collects the screenshots the in-game ShotRecorder writes.
#
#   dance_wine_run.sh TAG [SECONDS] [COUNT] [STYLE] [MIRROR] [START]
#
# the player writes PNGs into $SHOT_DIR (mounted from the host) and logs to
# $LOG_DIR. Everything runs inside the uv2-wine-dxvk image.
set -u

TAG=${1:-run}
SECS=${2:-16}
COUNT=${3:-12}
STYLE=${4:-official}
MIRROR=${5:-0}
START=${6:-0}

ROOT=$(cd "$(dirname "$0")/.." && pwd)
PLAYER=${DANCE_PLAYER_DIR:-$ROOT/win_build/DanceLab-Windows-x64}
SHOT_DIR=$ROOT/shots/$TAG
LOG_DIR=$ROOT/wine_logs
CONTAINER=dancelab-wine
IMAGE=localhost/uv2-wine-dxvk:latest
GAME_DATA=${DANCE_GAME_DATA:-<game install>/umamusume_Data/Persistent}

if [ ! -d "$GAME_DATA" ]; then
  echo "MISSING_GAME_DATA $GAME_DATA"
  exit 1
fi

mkdir -p "$SHOT_DIR" "$LOG_DIR"
rm -f "$SHOT_DIR"/*.jpg "$SHOT_DIR"/*.png 2>/dev/null

if [ ! -f "$PLAYER/DanceLab.exe" ]; then
  echo "MISSING_PLAYER $PLAYER/DanceLab.exe"
  exit 1
fi

podman rm -f "$CONTAINER" >/dev/null 2>&1

podman run --name "$CONTAINER" \
  --rm \
  -e WINEPREFIX=/wp \
  -e WINEDEBUG=-all \
  -e DISPLAY=:0 \
  -e DANCE_SHOT_DIR="Z:\\shots" \
  -e DANCE_SHOT_TAG="$TAG" \
  -e DANCE_SHOT_INTERVAL="${DANCE_SHOT_INTERVAL:-1.0}" \
  -e DANCE_SHOT_COUNT="${DANCE_SHOT_COUNT:-$COUNT}" \
  -e DANCE_SHOT_WIDTH="${DANCE_SHOT_WIDTH:-1280}" \
  -e DANCE_SHOT_HEIGHT="${DANCE_SHOT_HEIGHT:-720}"\
  -e RUN_TAG="$TAG" \
  -e DANCE_STYLE="$STYLE" \
  -e DANCE_MIRROR="$MIRROR" \
  -e DANCE_START="$START" \
  -e DANCE_CAP_START="$START" \
  -e DANCE_DATA_ROOT="Z:\\gamedata" \
  -e DANCE_ROUTINE_ID="${DANCE_ROUTINE_ID:-}" \
  -e DANCE_STAGE="${DANCE_STAGE:-}" \
  -e DANCE_CAM="${DANCE_CAM:-}" \
  -e DANCE_TILT="${DANCE_TILT:-}" \
  -e DANCE_TILT_WHEEL_DEG="${DANCE_TILT_WHEEL_DEG:-}" \
  -e DANCE_JUMP_ARC="${DANCE_JUMP_ARC:-}" \
  -e DANCE_JUMP_CLEARANCE="${DANCE_JUMP_CLEARANCE:-}" \
  -e DANCE_JUMP_EXIT_CLEARANCE="${DANCE_JUMP_EXIT_CLEARANCE:-}" \
  -e DANCE_JUMP_LANDING_FRAMES="${DANCE_JUMP_LANDING_FRAMES:-}" \
  -e DANCE_JUMP_STALL_SECONDS="${DANCE_JUMP_STALL_SECONDS:-}" \
  -e DANCE_JUMP_ARM_WINDOW="${DANCE_JUMP_ARM_WINDOW:-}" \
  -e DANCE_JUMP_ARM_LIFT="${DANCE_JUMP_ARM_LIFT:-}" \
  -e DANCE_JUMP_ARM_RISE_MAX="${DANCE_JUMP_ARM_RISE_MAX:-}" \
  -e DANCE_MAX_AIRTIME_SECONDS="${DANCE_MAX_AIRTIME_SECONDS:-}" \
  -e DANCE_GROUND_DESCENT_STEP="${DANCE_GROUND_DESCENT_STEP:-}" \
  -e DANCE_STANCE_PERCENTILE="${DANCE_STANCE_PERCENTILE:-}" \
  -e DANCE_STANCE_CLUSTER="${DANCE_STANCE_CLUSTER:-}" \
  -e DANCE_LOG_MATERIALS="${DANCE_LOG_MATERIALS:-}" \
  -e DANCE_CAM_FOV="${DANCE_CAM_FOV:-}" \
  -e DANCE_CAM_BODY_FRACTION="${DANCE_CAM_BODY_FRACTION:-}" \
  -e DANCE_CAM_MIN_BODY_FRACTION="${DANCE_CAM_MIN_BODY_FRACTION:-}" \
  -e DANCE_CAM_MAX_BODY_FRACTION="${DANCE_CAM_MAX_BODY_FRACTION:-}" \
  -e DANCE_CAM_SPAN_FILL="${DANCE_CAM_SPAN_FILL:-}" \
  -e DANCE_CAM_HEIGHT_FRACTION="${DANCE_CAM_HEIGHT_FRACTION:-}" \
  -e DANCE_CAM_BODY_WIDTH_SHARE="${DANCE_CAM_BODY_WIDTH_SHARE:-}" \
  -e DANCE_CAM_CLEARANCE="${DANCE_CAM_CLEARANCE:-}" \
  -e DANCE_CAM_AIM_HEIGHT="${DANCE_CAM_AIM_HEIGHT:-}" \
  -e DANCE_CAM_AIM_DEPTH="${DANCE_CAM_AIM_DEPTH:-}" \
  -e DANCE_CAM_MIN_PITCH="${DANCE_CAM_MIN_PITCH:-}" \
  -e DANCE_CAM_MAX_PITCH="${DANCE_CAM_MAX_PITCH:-}" \
  -e DANCE_CAM_PITCH_LOCK_SPREAD="${DANCE_CAM_PITCH_LOCK_SPREAD:-}" \
  -e DANCE_CAM_FOLLOW_RESPONSE="${DANCE_CAM_FOLLOW_RESPONSE:-}" \
  -e DANCE_CAM_FOLLOW_MAX_SPEED="${DANCE_CAM_FOLLOW_MAX_SPEED:-}" \
  -e DANCE_CAM_FOLLOW_MAX_ACCEL="${DANCE_CAM_FOLLOW_MAX_ACCEL:-}" \
  -e DANCE_CAM_FOLLOW_FEEDFORWARD="${DANCE_CAM_FOLLOW_FEEDFORWARD:-}" \
  -e DANCE_CAM_BOX_EXPAND="${DANCE_CAM_BOX_EXPAND:-}" \
  -e DANCE_CAM_BOX_CONTRACT="${DANCE_CAM_BOX_CONTRACT:-}" \
  -e DANCE_CAM_BOX_EXPAND_ACCEL="${DANCE_CAM_BOX_EXPAND_ACCEL:-}" \
  -e DANCE_CAM_BOX_FEEDFORWARD="${DANCE_CAM_BOX_FEEDFORWARD:-}" \
  -e DANCE_CAM_CEILING_MAX_SPEED="${DANCE_CAM_CEILING_MAX_SPEED:-}" \
  -e DANCE_CAM_WORLD_MAX_SPEED="${DANCE_CAM_WORLD_MAX_SPEED:-}" \
  -e DANCE_CAM_WORLD_MAX_ACCEL="${DANCE_CAM_WORLD_MAX_ACCEL:-}" \
  -e DANCE_CAM_CUT_HORIZON="${DANCE_CAM_CUT_HORIZON:-}" \
  -e DANCE_CAM_PITCH_RESPONSE="${DANCE_CAM_PITCH_RESPONSE:-}" \
  -e DANCE_CAM_PITCH_MAX_SPEED="${DANCE_CAM_PITCH_MAX_SPEED:-}" \
  -e DANCE_CAM_PITCH_MAX_ACCEL="${DANCE_CAM_PITCH_MAX_ACCEL:-}" \
  -e DANCE_CAM_TRACE="${DANCE_CAM_TRACE:-}" \
  -e DANCE_POSTFX_OFF="${DANCE_POSTFX_OFF:-}" \
  -e DANCE_HIDE_GUI="${DANCE_HIDE_GUI:-}" \
  -e DANCE_POSTFX_STAGES="${DANCE_POSTFX_STAGES:-}" \
  -e DANCE_POSTFX_SONG="${DANCE_POSTFX_SONG:-}" \
  -e DANCE_PLACEMENT="${DANCE_PLACEMENT:-}" \
  -e DANCE_EVEN_OPENING="${DANCE_EVEN_OPENING:-}" \
  -e DANCE_HUD_PIN="${DANCE_HUD_PIN:-}" \
  -e DANCE_HUD_DEBUG="${DANCE_HUD_DEBUG:-}" \
  -e DANCE_NATIVE_RES="${DANCE_NATIVE_RES:-}" \
  -e DANCE_TOGGLE_SPAM="${DANCE_TOGGLE_SPAM:-}" \
  -e DANCE_SEEK_PROBE="${DANCE_SEEK_PROBE:-}" \
  -e DANCE_MAXIMIZE_RETRY="${DANCE_MAXIMIZE_RETRY:-}" \
  -e DANCE_ZOOM="${DANCE_ZOOM:-}" \
  -e DANCE_LIST_ASSETS="${DANCE_LIST_ASSETS:-}" \
  -e DANCE_LIST_OUT="${DANCE_LIST_OUT:-}" \
  -e DANCE_LIST_LIMIT="${DANCE_LIST_LIMIT:-}" \
  -e DANCE_LOG_MATERIALS="${DANCE_LOG_MATERIALS:-}" \
  -e DANCE_CAP_LEN="${DANCE_CAP_LEN:-}" \
  -e DANCE_CAP_START="${DANCE_CAP_START:-}" \
  -e DANCE_CAP_FPS="${DANCE_CAP_FPS:-30}" \
  -e DANCE_PLACE_EVERY="${DANCE_PLACE_EVERY:-}" \
  -e DANCE_TOGGLE_SPAM="${DANCE_TOGGLE_SPAM:-}" \
  -e DANCE_SEEK_PROBE="${DANCE_SEEK_PROBE:-}" \
  -e DANCE_POS_LOG="${DANCE_POS_LOG:-}" \
  -e DANCE_PHYSICS="${DANCE_PHYSICS:-}" \
  -e DANCE_PHYSICS_LOG="${DANCE_PHYSICS_LOG:-}" \
  -e DANCE_ROOM_INFINITE="${DANCE_ROOM_INFINITE:-}" \
  -e DANCE_FLOOR_TRACK="${DANCE_FLOOR_TRACK:-}" \
  -e DANCE_CAM_BORDER_ZOOM_K_M="${DANCE_CAM_BORDER_ZOOM_K_M:-}" \
  -e DANCE_CAM_BORDER_ZOOM_EXP="${DANCE_CAM_BORDER_ZOOM_EXP:-}" \
  -e DANCE_CAM_BORDER_ZOOM_TRIGGER="${DANCE_CAM_BORDER_ZOOM_TRIGGER:-}" \
  -v "$PLAYER:/uv2" \
  -v "$SHOT_DIR:/shots" \
  -v "$LOG_DIR:/logs" \
  -v "$GAME_DATA:/gamedata:ro" \
  "$IMAGE" \
  /bin/bash -lc "
    set -u
    export WINEPREFIX=/wp WINEDEBUG=-all
    TAG=\${RUN_TAG:-run}
    export XDG_RUNTIME_DIR=/tmp/xdg
    mkdir -p /tmp/.X11-unix && chmod 1777 /tmp/.X11-unix
    rm -f /tmp/.X11-unix/X* /tmp/xdg/sway-ipc.* 2>/dev/null
    mkdir -p \$XDG_RUNTIME_DIR && chmod 700 \$XDG_RUNTIME_DIR
    if [ ! -f /wp/drive_c/windows/system32/d3d11.dll ]; then
      wine wineboot -u >/dev/null 2>&1
      sleep 5
      cp /opt/dxvk/x64/d3d11.dll /opt/dxvk/x64/dxgi.dll /wp/drive_c/windows/system32/
      for d in d3d11 dxgi; do
        wine reg add 'HKCU\\Software\\Wine\\DllOverrides' /v \$d /d native /f >/dev/null 2>&1
      done
      echo PREFIX_CREATED
    fi
    WLR_BACKENDS=headless WLR_LIBINPUT_NO_DEVICES=1 sway -c /etc/sway/config > /logs/sway_\${TAG}.log 2>&1 &
    XDISPLAY=''
    for i in \$(seq 1 30); do
      XDISPLAY=\$(ls /tmp/.X11-unix/ 2>/dev/null | sed -n 's/^X\\([0-9]*\)\$/\\1/p' | head -1)
      [ -n \"\$XDISPLAY\" ] && break
      sleep 1
    done
    [ -n \"\$XDISPLAY\" ] && export DISPLAY=\":\$XDISPLAY\" || export DISPLAY=:0
    sleep 2
    cd /uv2
    timeout ${SECS} wine DanceLab.exe -screen-width ${WIN_W:-960} -screen-height ${WIN_H:-540} \
      -logFile 'Z:\\logs\\player_${TAG}.log' > /logs/stdout_${TAG}.log 2>&1
    echo PLAYER_EXIT=\$?
    wineserver -k >/dev/null 2>&1
    pkill sway >/dev/null 2>&1
    exit 0
  "

SHOTS=$(ls "$SHOT_DIR"/*.jpg 2>/dev/null | wc -l)
echo "SHOTS=$SHOTS dir=$SHOT_DIR"
ls -la "$SHOT_DIR" 2>/dev/null | head -20
