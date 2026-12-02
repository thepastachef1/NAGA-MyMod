#!/bin/bash
cd "$(dirname "$0")"
bash ./debug_off.sh >/dev/null
cat >> scorebug.txt <<'EOT'

# DEBUG: center lines, pink halves, test score
panel_above Away Team -29.5 0 -89.5 0 #FFFFFF
panel_above Away Team -89.5 0 -29.5 0 #FFFFFF
panel_above Home Team -29.5 0 -89.5 0 #FFFFFF
panel_above Home Team -89.5 0 -29.5 0 #FFFFFF
panel_above Away Team -60 0 0 0 #FF2D95
panel_above Home Team 0 0 -60 0 #FF2D95
test_score 14 14
EOT
echo "debug view ON"
