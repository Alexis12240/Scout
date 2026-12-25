S=$(cd "$(dirname "$0")" && pwd); W=$(cygpath -w "$S")
# run.sh <exe-folder> <name> <mode> <cycles> <idle|-> <jit> <compact> [semantic]
$S/driver/bin/Release/net10.0-windows10.0.19041.0/driver.exe "$1\\Scout.exe" "$W\\hook\\bin\\Release\\net10.0-windows10.0.19041.0\\PerfHook.dll" "$W\\out\\$2" $3 $4 $5 $6 $7 ${8:-1}
