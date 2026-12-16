#!/usr/bin/env bash
# NativeAOT and footprint check (PRD §9): publishes samples/Rarugitu.EfMicro.AotSample with NativeAOT (the sample is
# not modified; output goes to artifacts/aot-sample), reports the native binary size and the IL size of the core and
# provider assemblies (target: core + one provider < 1 MB of IL), and times the sample's start-up.
#
#   benchmarks/aot-size.sh [runs]      # default 10 runs
#
# Without EFMICRO_PG_CONNECTION the sample runs only its model, expression-tree and SQL sections (no database), which
# is what the start-up timing measures. Set EFMICRO_PG_CONNECTION to also run the database sections once (pass/fail).
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
runs="${1:-10}"
out="$root/artifacts/aot-sample"
rid="$(dotnet --info | awk '/^ *RID:/ { print $2; exit }')"

echo "== Build (Release)"
dotnet build "$root/src/Rarugitu.EfMicro.PostgreSql" -c Release -v quiet -nologo > /dev/null
dotnet build "$root/src/Rarugitu.EfMicro.SqlServer" -c Release -v quiet -nologo > /dev/null

size() { stat -c %s "$1" 2>/dev/null || stat -f %z "$1"; }
kib() { awk -v b="$1" 'BEGIN { printf "%.1f KiB", b / 1024 }'; }

core="$root/src/Rarugitu.EfMicro/bin/Release/net10.0/Rarugitu.EfMicro.dll"
pg="$root/src/Rarugitu.EfMicro.PostgreSql/bin/Release/net10.0/Rarugitu.EfMicro.PostgreSql.dll"
sql="$root/src/Rarugitu.EfMicro.SqlServer/bin/Release/net10.0/Rarugitu.EfMicro.SqlServer.dll"
gen="$root/src/Rarugitu.EfMicro.Generator/bin/Release/netstandard2.0/Rarugitu.EfMicro.Generator.dll"
total=$(( $(size "$core") + $(size "$pg") ))
echo
echo "== IL size (Release)"
echo "Rarugitu.EfMicro.dll             $(kib "$(size "$core")")"
echo "Rarugitu.EfMicro.PostgreSql.dll  $(kib "$(size "$pg")")"
echo "Rarugitu.EfMicro.SqlServer.dll   $(kib "$(size "$sql")")"
echo "Rarugitu.EfMicro.Generator.dll   $(kib "$(size "$gen")")  (build time only, ships under analyzers/)"
verdict=$([ "$total" -lt 1048576 ] && echo PASS || echo FAIL)
echo "core + PostgreSQL provider       $(kib "$total")  (target < 1024 KiB: $verdict)"

echo
echo "== NativeAOT publish ($rid)"
rm -rf "$out"
publish_log="$(mktemp)"
if ! dotnet publish "$root/samples/Rarugitu.EfMicro.AotSample" -c Release -r "$rid" -o "$out" -nologo > "$publish_log" 2>&1; then
  cat "$publish_log"
  exit 1
fi
warnings=$(grep -c -E 'warning (IL|CS|EFM)' "$publish_log" || true)
rm -f "$publish_log"
bin="$out/Rarugitu.EfMicro.AotSample"
echo "Native binary                    $(kib "$(size "$bin")") ($(awk -v b="$(size "$bin")" 'BEGIN { printf "%.1f MiB", b / 1048576 }'))"
echo "Publish warnings                 $warnings"

echo
echo "== Start-up: model + SQL sections, no database ($runs runs)"
times=()
for _ in $(seq "$runs"); do
  start=$(date +%s%N)
  env -u EFMICRO_PG_CONNECTION "$bin" > /dev/null
  end=$(date +%s%N)
  times+=( $(( (end - start) / 1000 )) )
done
printf '%s\n' "${times[@]}" | sort -n | awk '{ a[NR] = $1 } END { m = (NR % 2) ? a[(NR + 1) / 2] : (a[NR / 2] + a[NR / 2 + 1]) / 2; printf "Median %.1f ms (min %.1f, max %.1f)\n", m / 1000, a[1] / 1000, a[NR] / 1000 }'

if [ -n "${EFMICRO_PG_CONNECTION:-}" ]; then
  echo
  echo "== Database sections (EFMICRO_PG_CONNECTION is set)"
  start=$(date +%s%N)
  if "$bin" > /dev/null; then result=PASS; else result="FAIL (exit $?)"; fi
  end=$(date +%s%N)
  echo "All sections: $result in $(( (end - start) / 1000000 )) ms"
fi
