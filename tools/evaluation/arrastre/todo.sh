# SCOUT_BUILD=<carpeta de la compilacion> bash todo.sh
# Antes: dotnet build -c Release en hook, driver y vigia. Crea perfiles aislados en out/.
# toda la medicion, en orden. Se para sola si alguien toca la laptop.
./vigia/bin/Release/net10.0-windows/vigia.exe "$(cygpath -w "$PWD")\\humano.txt" 60 & V=$!
trap 'kill $V 2>/dev/null' EXIT; sleep 2
GPU=0 bash modos.sh ventana0 1 F || exit 1; python modsum.py ventana0
grep -q '"modo":"F"' out/ventana0F-1/hook.jsonl || { echo "el modo F no llego a correr: paro"; exit 1; }
bash modos.sh ventana1 4 ABCDEF || exit 1; python modsum.py ventana1
GPU=0 bash modos.sh ventana2 2 AEF 1 || exit 1; python px.py out/ventana2*
GPU=0 bash modos.sh ventana3 2 AF 1 salto || exit 1; python salto.py out/ventana3*
