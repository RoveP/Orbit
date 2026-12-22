#!/usr/bin/env bash
# Smoke test for the cross-platform parts of Orbit: orbitx (tag store, file ids, search) and Orbit.Desktop (headless render).
# Runs on macOS and on Windows (Git Bash), locally or on CI. Uses a throwaway tag database: your own tags are never touched.
#
#   tools/smoke-test.sh [work-folder]
#
# Builds into <work-folder>/build and leaves screenshots in <work-folder>/screenshots.
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
work="${1:-$(mktemp -d)}"
mkdir -p "$work"
work="$(cd "$work" && pwd)"
# Windows programs need Windows paths; Git Bash only converts arguments, not ones inside variables like ORBIT_DB.
native() { if command -v cygpath >/dev/null 2>&1; then cygpath -m "$1"; else printf '%s' "$1"; fi; }
# orbitx prints native paths: compare them with forward slashes. Plain bash matching (no grep -i, no ${x,,}), which
# also works in macOS's bash 3.2.
has() { local hay="${1//\\//}"; [[ "$hay" == *"$2"* ]]; }

failures=0
pass() { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failures=$((failures + 1)); if [ -n "${GITHUB_ACTIONS:-}" ]; then echo "::error::$1"; fi; }
warn() { echo "  warn  $1"; if [ -n "${GITHUB_ACTIONS:-}" ]; then echo "::warning::$1"; fi; }
oneline() { printf '%s' "$1" | tr '\n' ' '; }
expect_contains() { # <description> <output> <text>
  if has "$2" "$3"; then pass "$1"; else fail "$1 (expected '$3' in: $(oneline "$2"))"; fi
}
expect_missing() {
  if has "$2" "$3"; then fail "$1 ('$3' should be gone: $(oneline "$2"))"; else pass "$1"; fi
}

echo "== Build"
build="$work/build"
dotnet build "$(native "$repo/src/orbitx/orbitx.csproj")" -c Release --artifacts-path "$(native "$build")" -nologo -v q
dotnet build "$(native "$repo/src/Orbit.Desktop/Orbit.Desktop.csproj")" -c Release --artifacts-path "$(native "$build")" -nologo -v q
orbitx() { dotnet "$(native "$build/bin/orbitx/release/orbitx.dll")" "$@"; }
desktop() { dotnet "$(native "$build/bin/Orbit.Desktop/release/Orbit.Desktop.dll")" "$@"; }

echo "== Tags follow files (file ids)"
data="$work/data"
rm -rf "$data"
mkdir -p "$data/a/sub" "$data/b"
export ORBIT_DB="$(native "$data/tags.db")"
export ORBIT_SETTINGS="$(native "$data/settings.json")"
echo one > "$data/a/one.txt"
echo two > "$data/a/sub/two.md"
echo three > "$data/a/three.txt"

orbitx tag "$(native "$data/a/one.txt")" "$(native "$data/a/sub")" --tag "Team: Red" >/dev/null
orbitx tag "$(native "$data/a/three.txt")" --tag "Team: Blue" --tag "Urgent" >/dev/null
out="$(orbitx find --tag "Team: Red")"
expect_contains "tagged file is found" "$out" "a/one.txt"
expect_contains "tagged folder is found" "$out" "a/sub"

mv "$data/a/one.txt" "$data/b/renamed.txt"
mv "$data/a/sub" "$data/b/sub2"
out="$(orbitx find --tag "Team: Red")"
expect_contains "file keeps its tag after rename and move" "$out" "b/renamed.txt"
expect_contains "folder keeps its tag after rename and move" "$out" "b/sub2"
expect_missing "old path is gone" "$out" "a/one.txt"

out="$(orbitx find --tag "Team: Red" --under "$(native "$data/b")")"
expect_contains "--under finds items in the folder" "$out" "b/renamed.txt"
out="$(orbitx find --tag "Team: Red" --under "$(native "$data/a")")"
expect_contains "--under leaves out items elsewhere" "$out" "(nothing found)"

# A save that replaces the file (write a new file, rename it over the old one) keeps the tag through its path.
echo new > "$data/a/three.txt.tmp"
mv -f "$data/a/three.txt.tmp" "$data/a/three.txt"
out="$(orbitx find --tag "Team: Blue")"
expect_contains "tag survives a replacing save" "$out" "a/three.txt"

out="$(orbitx find --attr Team)"
expect_contains "--attr finds every value of an attribute" "$out" "a/three.txt"

rm "$data/b/renamed.txt"
orbitx prune >/dev/null
out="$(orbitx find --tag "Team: Red")"
expect_missing "prune forgets deleted files" "$out" "renamed.txt"
expect_contains "prune keeps files that still exist" "$out" "b/sub2"

orbitx orbit add "Red team" --tag "Team: Red" >/dev/null
orbits_json="$(orbitx orbits --json)"
orbit_id=""
if [[ "$orbits_json" =~ \"Id\":\ *\"([^\"]+)\" ]]; then orbit_id="${BASH_REMATCH[1]}"; fi
[ -n "$orbit_id" ] && pass "an Orbit is saved" || fail "an Orbit is saved"

echo "== Whole-computer search"
# Spotlight and Everything need an index; CI runners often have none. Missing results are a warning, not a failure.
marker="orbit-smoke-$$-$RANDOM"
search_dir="$HOME/$marker"
mkdir -p "$search_dir"
touch "$search_dir/$marker.txt"
found=""
for _ in $(seq 1 15); do
  if out="$(orbitx search "$marker" 2>&1)" && has "$out" "$marker.txt"; then found=1; break; fi
  sleep 2
done
if [ -n "$found" ]; then pass "search finds a new file"; else warn "search didn't find a new file (no index on this machine?): $(oneline "$out")"; fi
rm -rf "$search_dir"

echo "== Orbit.Desktop renders"
shots="$work/screenshots"
mkdir -p "$shots"
render() { # <name> <args...>
  local name="$1"; shift
  if desktop --screenshot "$(native "$shots/$name.png")" "$@" && [ -s "$shots/$name.png" ]; then pass "renders $name"; else fail "renders $name"; fi
}
render folder-light "$(native "$data/b")"
render folder-dark "$(native "$data/a")" --dark
[ -n "$orbit_id" ] && render orbit-dark "orbit:$orbit_id" --dark

echo
if [ "$failures" -eq 0 ]; then echo "All checks passed."; else echo "$failures check(s) failed."; fi
exit "$failures"
