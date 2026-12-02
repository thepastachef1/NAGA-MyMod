#!/bin/bash
cd "$(dirname "$0")"
perl -ni -e 'print unless /^panel_above/ || /^test_score/ || /^# DEBUG/' scorebug.txt
echo "debug view OFF"
