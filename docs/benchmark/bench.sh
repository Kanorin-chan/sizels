# Usage: bash bench.sh 'X:\folder' path/to/sizels.exe [rounds]
# Run once first so Windows has the folder's file list in memory; that run is not counted.
here=$(cd "$(dirname "$0")" && pwd); dir="$1"; exe="$2"; rounds="${3:-3}"; unix=$(cygpath -u "$dir")
run() { local n="$1"; shift; local a=$(date +%s.%N); local out; out=$("$@" 2>/dev/null | tail -1); local b=$(date +%s.%N)
  printf '%-11s %7.2f s   %s\n' "$n" "$(awk "BEGIN{print $b-$a}")" "$out"; }
total() { find "$1" -type f -printf '%s\n' 2>/dev/null | awk '{s+=$1;n++} END {printf "%d files %.1f GiB\n",n,s/2^30}'; }
"$exe" "$dir" -limit 1 > /dev/null
for i in $(seq "$rounds"); do
  run sizels "$exe" "$dir" -limit 1
  run powershell pwsh -NoProfile -File "$(cygpath -w "$here/gci.ps1")" "$dir"
  run python python "$(cygpath -w "$here/walk.py")" "$dir"
  run find total "$unix"
  run du du -sb "$unix"
done
