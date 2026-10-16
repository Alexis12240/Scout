# Candidata local 3: Máximo rendimiento

15 de octubre de 2026. Salida: `candidates/local-3/Scout.exe`.

## Implementación

Preferencias → Semántica → Procesamiento añade Máximo rendimiento. En CUDA, al recibir el primer grupo de ocho fragmentos documentales de la sesión, calienta el motor y compara lotes internos de cuatro y ocho sobre los mismos textos. Reutiliza los vectores del resultado elegido. Si falta VRAM, reduce el lote y deja de intentar aumentarlo en esa calibración. El diagnóstico informa el resultado y conserva el último microlote.

El modelo, revisión, FP32, dimensión y perfil siguen iguales. No amplía el protocolo por encima de ocho textos ni eleva el presupuesto del asignador de 80 %. CPU mantiene hasta cuatro textos internos. La calibración no se dispara en consultas ni grupos pequeños. La consulta sigue teniendo prioridad entre solicitudes; una solicitud del motor ya en curso no es interrumpible por otra consulta. El tiempo de calibración se registra en coste real pero se excluye del cálculo de velocidad para ETA.

El modo se aplica al recargar el worker. Si se cambia durante una tarea activa, aparece un aviso; el motor activo conserva su configuración hasta descargarse. No se activó este modo ni se cambiaron preferencias de Alexis durante la prueba.

## Evidencia

- 16 pruebas Python: selección de dispositivo, protocolo acotado, reducción ante OOM, comparación del mismo texto, elección de cuatro cuando ocho es más lento, una calibración por sesión y exclusión de CPU/grupos pequeños/modo normal.
- 10 comprobaciones C# de protocolo, limpieza y recuperación del worker.
- Publicación WPF Release win-x64 aprobada.
- GPU real: RTX 3060 Laptop, caché local y HF_HUB_OFFLINE=1, sin descargar modelos ni abrir bases de Scout.
- Ocho textos sintéticos de 2842 a 3030 caracteres. Una solicitud caliente por modo: Equilibrado 13,758 fragmentos/s; Máximo 13,940 fragmentos/s. Calibración 1,287 s; lote elegido ocho; pico reservado 2226 MiB.
- Coseno mínimo respecto a los vectores de Equilibrado: 0,9999999999994.

La diferencia observada ronda 1,3 %, compatible con variación entre muestras. No demuestra una aceleración sostenida ni permite extrapolar el tiempo de documentos reales, JSON, código, lectura, guardado, presión de VRAM o respuesta de UI. El coste previo de 1,51 fragmentos/s corresponde a otra carga; no se presenta esta prueba como una mejora de nueve veces.

La herramienta reproducible es tools/benchmark_maximum.py; el JSON original se conserva como docs/BENCHMARK_LOCAL_3.json. La prueba terminó y liberó su modelo. La instalación cotidiana permanece intacta. Favoritos/navegación, PDF, apariencia y almacenamiento interno siguen en SEGUIMIENTO_LOCAL.md.
