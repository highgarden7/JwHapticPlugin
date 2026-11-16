#!/bin/sh
# JwHapticMapper forwarding only. Never emit a tool/permission decision.
case "$1" in claude|codex) ;; *) exit 0 ;; esac
/usr/bin/curl -s -m 1 -X POST "http://127.0.0.1:47801/agent/$1" -H 'Content-Type: application/json' --data-binary @- >/dev/null 2>&1
exit 0
