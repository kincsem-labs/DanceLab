#!/bin/bash
# Encode all four delivery captures under 20MB. 1004 trimmed at the routine
# wrap (frame 3680 = choreography end 122.63s); the others run full length.
set -uo pipefail
cd /home/ebarleb/Bots/DanceLab
mkdir -p shots/delivery
bash scripts/encode_delivery.sh deliver_1004 1004 shots/delivery/dance_1004.mp4 3680
bash scripts/encode_delivery.sh deliver_1048 1048 shots/delivery/dance_1048.mp4 0
bash scripts/encode_delivery.sh deliver_1081 1081 shots/delivery/dance_1081.mp4 0
bash scripts/encode_delivery.sh deliver_1083 1083 shots/delivery/dance_1083.mp4 0
echo ENCODE_ALL_DONE
