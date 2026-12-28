#!/bin/bash
# Compares the source with a released version. Usage: ./compare.sh [baseline version] [ms per scenario] [rounds] [rounds for the remote servers]
# Set NO_BUILD=1 to measure the previous build again.
# Old and new take turns, so that changes in network or server load affect both. The median round of each is reported.
cd "$(dirname "$0")" || exit 1
BASE=${1:-1.0.2}; MS=${2:-60}; ROUNDS=${3:-6}; REMOTE_ROUNDS=${4:-3}
BUILD=bin/compare; RESULTS=$BUILD/results-$(date +%Y%m%d-%H%M%S); mkdir -p "$RESULTS"
if [ -z "$NO_BUILD" ]; then
  dotnet build -c Release -p:Baseline="$BASE" -o $BUILD/old -v q --nologo 2>&1 | grep -E ' error ' && exit 1
  dotnet build -c Release -o $BUILD/new -v q --nologo 2>&1 | grep -E ' error ' && exit 1
fi
run() { # provider, rounds
  for ((r = 0; r < $2; r++)); do
    if ((r % 2)); then order="new old"; else order="old new"; fi
    for v in $order; do ./$BUILD/$v/DBN.DatabaseManager.Benchmarks.exe "$1" "$MS" >> "$RESULTS/$v-$1.csv" || echo "$v $1 failed"; done
  done
}
# The remote servers mostly wait for the network, so they can run next to the local ones, which take turns
run ORACLE $REMOTE_ROUNDS & run IRIS $REMOTE_ROUNDS &
for p in SQLITE SQLSERVER MARIADB MYSQL; do run $p $ROUNDS; done
wait
awk -F';' '
  function median(list,   x, c, i, j, h) { c = split(list, x, " "); for (i = 2; i <= c; i++) for (j = i; j > 1 && x[j - 1] + 0 > x[j] + 0; j--) { h = x[j]; x[j] = x[j - 1]; x[j - 1] = h }
    return c % 2 ? x[(c + 1) / 2] : (x[c / 2] + x[c / 2 + 1]) / 2 }
  { m = split(FILENAME, f, "/"); v = substr(f[m], 1, 3); k = $1 ";" $2
    if (!(k in seen)) { seen[k] = 1; order[++n] = k }
    t[v, k] = t[v, k] " " $3; a[v, k] = a[v, k] " " $4 }
  END { printf "%-10s %-31s %10s %10s %7s %11s %11s %7s\n", "Provider", "Scenario", "old us", "new us", "time", "old bytes", "new bytes", "memory"
    for (i = 1; i <= n; i++) { k = order[i]; split(k, p, ";"); ot = median(t["old", k]); nt = median(t["new", k]); oa = median(a["old", k]); na = median(a["new", k])
      printf "%-10s %-31s %10.0f %10.0f %+6.0f%% %11d %11d %+6.0f%%\n", p[1], p[2], ot, nt, 100 * (nt / ot - 1), oa, na, 100 * (na / oa - 1) } }' "$RESULTS"/*.csv
