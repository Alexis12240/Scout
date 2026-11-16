# Validación de Scout 0.9

## Ejecutado en Linux, 15 de octubre de 2026

- Publicación Windows x64 con .NET SDK 10.0.402: aprobada, sin advertencias ni errores.
- Núcleo: 95 comprobaciones. Incluyen persistencia, filtros, favoritos, atajos, evidencia PDF, navegación, jerarquía de marcadores, respaldo de preferencias, migración y puntos de reanudación.
- Benchmark activa dos aserciones adicionales: consulta correcta y equivalencia entre validación individual y masiva de firmas (97 comprobaciones contando ambas).
- Instalador PowerShell: 26 comprobaciones; parsing de scripts, operaciones simuladas y errores del callback gráfico. No ejecutan instalaciones reales de dependencias.
- Worker: 10 comprobaciones con proceso Python real y respuestas simuladas; ID incorrecto, JSON inválido, EOF, error y cancelación, con reinicio correcto tras cada caso.
- Política de dispositivo: 9 pruebas con capacidades simuladas, incluido fallback Auto y microbatch GPU 1/CPU hasta 4. No son pruebas CUDA reales.
- Recursos XAML: diccionarios sin claves locales duplicadas. Se corrigió un estilo de pestañas repetido detectado durante la revisión.
- Seis iconos: transparencia PNG y nueve resoluciones ICO comprobadas.
- Integración real C# → Python → EmbeddingGemma 2 → SQLite → recuperación en CPU: aprobada. 256 dimensiones y similitudes 0.71261 / 0.54205 / 0.51202; primer documento correcto. Tiempo del primer Embed: 114.90 s, incluye carga/caché del modelo; consulta posterior: 141 ms. No es un benchmark de GPU ni un tiempo de codificación puro.
- Instalador NSIS 3.09: compilado con advertencias tratadas como error. Contiene aplicación y preparador opcional. Su ejecución interactiva queda pendiente en Windows.

## Medición repetible de optimización

Comando desde la raíz del proyecto: `dotnet run --project tests/Scout.Checks -c Release -- --benchmark`.

Última ejecución: 2.000 archivos pequeños, primer índice 0.583 s; revisión sin cambios 0.048 s; consulta 0.630 ms. Para 2.000 documentos semánticos ya actuales, mismo conjunto devuelto: validación individual 56.76 ms y consulta masiva 3.00 ms. Es una mejora de la comprobación de firmas local, no del cómputo del modelo ni de toda la indexación. Los valores dependen del disco, caché y CPU.

## Validación nativa pendiente

La matriz `OBJETIVOS_0_9.md` es la lista de aceptación. WPF, Windows.Data.Pdf, DWM, Explorer, instalación/desinstalación, WinGet, GPU y monitores no se han ejecutado aquí. Por tanto no se declara completada la aceptación de toda la versión.

Para medir en el equipo de Alexis, guardar antes/después: misma selección de archivos, mismo alcance/modo/perfil, estado frío o caliente de caché, tiempo de carga, fragmentos/s tras el primer lote, RAM del árbol de Scout y memoria PyTorch/VRAM del Administrador de tareas. Distinguir VRAM dedicada de compartida y no atribuir los 16 GB de RAM global a Scout. Repetir pausa, descarga del worker y reanudación. El 80% limita el asignador PyTorch; no incluye otros procesos ni todas las asignaciones externas.

## Comandos de pruebas adicionales

- `pwsh -NoProfile -File tests/Installer.Checks.ps1`
- `python tests/test_device_selection.py`
- `python tests/test_ui_resources.py`
- `dotnet run --project tests/Scout.Worker.Checks -c Release -- RUTA_PYTHON`
- `dotnet run --project tests/Scout.Semantic.Checks -c Release -- RUTA_PYTHON_CON_DEPENDENCIAS`

El último comando puede descargar/cargar el modelo fijado y tarda más. El de protocolo no necesita bibliotecas de ML.
