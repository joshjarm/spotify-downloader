#!/usr/bin/env bash
# Adds every SpotySync playlist (.m3u8) to Strawberry (Flatpak) as a saved playlist, so they all show up under
# Playlists without loading and saving each one by hand. Playlists Strawberry already has (same name) are skipped,
# so it's safe to run again after SpotySync makes new ones.
#
#   bash strawberry-import.sh                 uses ~/Music/Playlists
#   bash strawberry-import.sh /path/to/folder
set -euo pipefail

folder="${1:-$HOME/Music/Playlists}"
app=org.strawberrymusicplayer.strawberry
db="$HOME/.var/app/$app/data/strawberry/strawberry/strawberry.db"
running() { flatpak ps --columns=application 2>/dev/null | grep -qx "$app"; }
sql_quote() { printf "'%s'" "${1//\'/\'\'}"; }

[[ -d "$folder" ]] || { echo "No playlist folder at $folder"; exit 1; }
[[ -f "$db" ]] || { echo "Strawberry's database isn't at $db - start Strawberry once first."; exit 1; }
command -v sqlite3 >/dev/null || { echo "sqlite3 is needed (it's on Fedora/Bazzite by default)."; exit 1; }

if ! running; then
  echo "Starting Strawberry..."
  nohup flatpak run "$app" >/dev/null 2>&1 &
  for _ in $(seq 30); do running && break; sleep 1; done
  sleep 5 # let it finish opening before sending it playlists
fi

existing="$(sqlite3 -readonly "$db" "SELECT name FROM playlists;")"
added=()
shopt -s nullglob
for file in "$folder"/*.m3u8 "$folder"/*.m3u; do
  name="$(basename "${file%.*}")"
  if grep -qxF -- "$name" <<<"$existing"; then echo "  already there: $name"; continue; fi
  echo "  adding: $name"
  flatpak run "$app" --create "$name" "$file" >/dev/null 2>&1
  added+=("$name")
  sleep 0.7 # one at a time, so Strawberry doesn't mix up which songs go to which playlist
done

if [[ ${#added[@]} -eq 0 ]]; then echo "Nothing new to add."; exit 0; fi

echo
echo "Added ${#added[@]} playlist(s) as tabs. To save them all at once, Strawberry has to be closed."
echo "Wait until the songs have appeared in the new tabs, then quit Strawberry (File > Quit, not just the window's X if it stays in the tray)."
echo "Waiting for Strawberry to close..."
while running; do sleep 1; done
sleep 1

cp -- "$db" "$db.before-import"
names="$(for n in "${added[@]}"; do sql_quote "$n"; printf ','; done)"; names="${names%,}"
# Saved = favorite; ui_order -1 closes the tab so 100+ tabs don't open next time (they stay under Playlists).
sqlite3 "$db" "UPDATE playlists SET is_favorite = 1, ui_order = -1
  WHERE name IN ($names) AND rowid IN (SELECT playlist FROM playlist_items);"
empty="$(sqlite3 "$db" "SELECT name FROM playlists WHERE name IN ($names) AND rowid NOT IN (SELECT playlist FROM playlist_items);")"
saved="$(sqlite3 "$db" "SELECT count(*) FROM playlists WHERE name IN ($names) AND is_favorite = 1;")"

echo "Saved $saved playlist(s). Database backup: $db.before-import"
if [[ -n "$empty" ]]; then
  echo "These came in empty (left as tabs, not saved):"
  sed 's/^/  /' <<<"$empty"
fi
echo "Starting Strawberry again..."
nohup flatpak run "$app" >/dev/null 2>&1 &
