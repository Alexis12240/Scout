# Scout 0.10 · validación

15 de octubre de 2026. Entorno de pruebas Linux; publicación para Windows x64.

## Comprobaciones ejecutadas

- Compilación/publicación WPF win-x64 con .NET SDK 10.0.402: sin errores ni advertencias.
- 99 comprobaciones del núcleo, incluidas evidencia/navegación/marcadores PDF, persistencia, favoritos, atajos y nueva cola de render.
- 21 comprobaciones incrementales; 22 al activar benchmark. Nombres antes de contenido, extracción interrumpida recuperable, archivo nuevo durante cola ocupada, renombrado/borrado, exclusiones, migración, raíces anidadas, cancelación y snapshots. La prueba de reapertura bloquea el contenido sin cambios y confirma que el escaneo no intenta extraerlo.
- 34 comprobaciones del instalador: parser PowerShell, resultados/errores del preparador técnico y plan de dependencias compatible/faltante/dañado/cambio de backend. No instalan paquetes reales en Windows.
- 10 comprobaciones de proceso/protocolo con Python real y respuestas simuladas: ID incorrecto, JSON inválido, EOF, error y cancelación, seguidos de reinicio correcto.
- 9 pruebas de política de dispositivo con capacidades simuladas; no constituyen benchmark CUDA.
- Prueba estructural de recursos XAML sin claves locales duplicadas. Iconos transparentes multirresolución regenerados e inspección del PNG azul512px.
- Integración real C#→Python→EmbeddingGemma 2→SQLite→recuperación aprobada: 256 dimensiones, similitudes 0.71261 / 0.54205 / 0.51202 y primer documento correcto. Primera llamada 60.75 s incluida carga/preparación; consulta siguiente 145 ms. No mide codificación pura ni predice tu GPU.
- Instalador NSIS 3.09 compilado tras publicar la aplicación, con advertencias tratadas como error.

## Última medición incremental

`dotnet run --project tests/Scout.Index.Checks -c Release -- --benchmark`

- Insertar nombre mientras extracción permanece bloqueada: 2.87 ms.
- 2.000 archivos pequeños, metadatos+contenido:703.58 ms.
- Comprobación de los mismos 2.000 sin cambios:102.23 ms; cero actualizaciones de contenido.
- 100 consultas Core: mediana 0.112 ms, p95 0.249 ms.

Son mediciones SQLite/Core en este entorno. No incluyen FileSystemWatcher de Windows, render WPF, Shell ni latencia de teclado. El objetivo de apps/comandos visibles en <100 ms y nuevos nombres en 1–2 s sigue pendiente de medir en Windows. Los tiempos nuevos del diagnóstico llegan hasta asignar ItemsSource, no hasta pintar un frame. El debounce de 45 ms se incluye cuando la solicitud vino de la UI; se etiqueta el alcance.

## Verificación nativa pendiente

`OBJETIVOS_0_10.md` contiene la lista de aceptación. No se ha ejecutado WPF, DWM, Windows.Data.Pdf, Explorer, interacción NSIS/WinGet, interceptación de teclas ni GPU real aquí. El PDF y el contexto tienen correcciones verificables en código, pero requieren los documentos/casos del equipo de Alexis para confirmar el resultado visual.

No hay una nueva medición de throughput o RAM/VRAM en RTX 3060. Se conserva el mismo modelo/perfil y sus ajustes de 0.9. La estimación de la colección completa depende de archivos y fragmentos; esta entrega optimiza disponibilidad e incrementos, sin prometer que toda la semántica termine instantáneamente.

## Comandos

- `dotnet run --project tests/Scout.Checks -c Release`
- `dotnet run --project tests/Scout.Index.Checks -c Release -- --benchmark`
- `pwsh -NoProfile -File tests/Installer.Checks.ps1`
- `python tests/test_device_selection.py`
- `python tests/test_ui_resources.py`
- `dotnet run --project tests/Scout.Worker.Checks -c Release -- RUTA_PYTHON`
- `dotnet run --project tests/Scout.Semantic.Checks -c Release -- RUTA_PYTHON_CON_DEPENDENCIAS`
