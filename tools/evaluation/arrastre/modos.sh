# modos.sh <prefijo> <rondas> <modos> [offset 0/1] [drag|salto]: los modos se alternan y cada ronda empieza por uno distinto.
mkdir lock 2>/dev/null || { echo "ya hay una tanda"; exit 1; }
trap 'rmdir lock' EXIT
M=$3; N=${#M}
for n in $(seq $2); do for i in $(seq 0 $((N-1))); do v=${M:$(( (i+n-1)%N )):1}
 for k in 1 2 3; do powershell -NoProfile -ExecutionPolicy Bypass -File idle.ps1 10 240 || { echo "PC en uso o sin vigia"; exit 1; }
  [ "${GPU:-1}" = 1 ] && { powershell -NoProfile -ExecutionPolicy Bypass -File gpu.ps1 $1$v-$n-gpu.txt 22 & G=$!; }
  o=$(SCOUT_DRAG_TEST=$v SCOUT_BENCH_OFFSET=${4:-0} SCOUT_BENCH_DRAGMS=3000 GATE=40 bash run.sh "${SCOUT_BUILD:?carpeta de la compilacion de prueba}" $1$v-$n ${5:-drag} 1 - 0 1 0); [ "${GPU:-1}" = 1 ] && wait $G
  echo "$1$v-$n $o" | cut -c1-90
  grep -q 'PC EN USO' out/$1$v-$n/hook.jsonl && { echo "alguien usa la laptop: paro"; exit 1; }
  case "$o" in ok=True*) break;; esac; done; done; done
