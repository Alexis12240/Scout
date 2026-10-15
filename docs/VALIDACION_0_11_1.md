# Scout 0.11.1 · Resultados de verificación

15 octubre 2026. Desarrollo/compilación en Linux; entrega candidata para pruebas en Windows.

## Automático

- Compilación WPF win-x64: sin advertencias ni errores; publicación framework-dependent .NET Desktop Runtime 10.
- **132 comprobaciones Core aprobadas**: precisión de consultas y preguntas, alias VS Code, combinación del historial antiguo/nuevo, persistencia y perfiles, favoritos, cálculo de zoom fraccional/anclado/monitores negativos, render PDF, datos y migraciones existentes.
- **34 comprobaciones incrementales aprobadas**: nombres durante extracción, carpetas movidas, extensiones parciales, exactitud de términos cortos de contenido y consultas mezcladas nombre/contenido, nombre antes de ruta previo al límite, migración de trigger FTS, cancelación y reinicios.
- **12 pruebas Python aprobadas**: selección de dispositivo/microlotes y recursos de interfaz.
- Almacenamiento aprobado: categorías, WAL detallado, enlaces, rutas superpuestas y cancelación.
- **41 comprobaciones del instalador aprobadas**. Motor de instalación/dependencias de 0.11 conservado; solo se actualiza versión y carga de aplicación.
- NSIS recompilado con la publicación final integrada.

Medición final con 2.000 archivos sintéticos: primera pasada 2.700,89 ms; pasada sin cambios 234,95 ms; consulta léxica mediana 1,527 ms, p95 4,018 ms; archivo nuevo con índice ocupado 7,62 ms. Medición de Core en Linux, con compilaciones concurrentes: no se interpreta como mejora/empeoramiento del arranque ni del render de Windows.

## Arranque

La apertura/migración SQLite y la lectura COM de accesos ya no bloquean el constructor de la ventana. La carga del índice espera fuera del hilo UI; las aplicaciones, favoritos y comandos pueden publicarse antes. Las consultas a archivos esperan de forma asíncrona y descartan revisiones antiguas. Una avería del índice permite conservar el lanzador de apps y muestra un diagnóstico.

La migración antigua actualizaba extension en todos los registros y disparaba files_au para reconstruir el texto completo. El trigger nuevo se limita a columnas name/path/body; una actualización de metadatos cambia una fila sin escribir FTS, comprobado con SQLite total_changes. No se recalculan embeddings ni se elimina información para migrar.

Los tiempos de diagnóstico distinguen evento Loaded (no primer píxel), catálogo de aplicaciones y apertura/migración SQLite. Se necesitan muestras reales de la PC para cuantificar aceleración.

## Interacción y limitaciones

- Ajustes de barra vacía: se expande el área del menú antes de medirlo; regresa a compacto al cerrar si corresponde. Probar clic, Escape y Ctrl+K con consulta vacía.
- Favoritos: Fijados/Frecuentes, fijar/descartar sugerencias, importación del historial sin sumar dos veces, selector de apps y botones según selección. No observa aperturas fuera de Scout.
- Páginas internas: encabezado único y búsqueda suspendida mientras están abiertas, sin pie de acciones anterior.
- Tarjeta automática: solo Archivo. Apps y carpetas conservan información explícita desde acciones.
- Zoom PDF: compatibilidad nativa WM_MOUSEWHEEL/MK_CONTROL, delta fraccional y actualización por fotograma. Ctrl+rueda y algunos touchpads usan esa ruta; no equivale a soporte DirectManipulation completo y requiere prueba en el hardware real. Desplazamiento vertical sin Ctrl sigue separado; se agrega rueda horizontal. Zoom 50–250%, punto anclado y raster anterior conservado durante el gesto.
- Almacenamiento: muestra cada base y WAL por separado, tamaños lógicos. No mide todavía distribución interna de tablas/espacio libre ni ejecuta limpieza.
- Borde blanco, transparencia, icono anclado, DPI, reproducción nativa, gancho Windows y CPU/GPU reales siguen requiriendo comprobación en Windows. No se declaran corregidos únicamente por esta compilación.
- Backend FP32/revisión/256 dimensiones sin cambios. No se incorpora llama.cpp, OCR ni embeddings multimedia.
