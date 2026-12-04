#!/bin/sh
# PhoneBox: a Claude Code status line that saves how full each chat's context window is, for the AI sessions widget.
#
# Claude Code runs its status line command after every reply and hands it the chat's details as JSON on stdin,
# including context_window (used_percentage, context_window_size, current_usage). This saves that JSON as
# context/<session id>.json in the folder this script is in; the agent reads only its context_window part.
# It prints nothing, so the terminal shows no status line. tools/install-claude-context.py puts it in place.

dir="$(dirname "$0")/context"
mkdir -p "$dir" 2>/dev/null || exit 0
tmp="$dir/.incoming.$$"
trap 'rm -f "$tmp"' EXIT
cat > "$tmp" 2>/dev/null || exit 0

# the chat's id names the file; it is a UUID, so anything else is left alone
id=$(tr -d '\n' < "$tmp" | sed -n 's/.*"session_id"[[:space:]]*:[[:space:]]*"\([A-Za-z0-9-]\{1,80\}\)".*/\1/p')
[ -n "$id" ] || exit 0

# a chat seen for the first time: forget the ones not updated for a week
[ -f "$dir/$id.json" ] || find "$dir" -type f -name '*.json' -mtime +7 -exec rm -f {} + 2>/dev/null

# renamed into place, so the agent never reads a half-written file
mv -f "$tmp" "$dir/$id.json"
exit 0
