# Imágenes estrechas, memoria y reparaciones sin texto

Fecha: 19 de octubre de 2026, America/Cancun. Una sola instalación operativa: `app/Scout.exe`; trabajo sin delegación.

## Causa comprobada

La imagen señalada, `Qt-gradient.png`, es un recurso gráfico RGBA de 1 × 150 píxeles, negro con alfa entre 3 y 35 sobre 255. Su aspecto casi vacío no demuestra que el archivo esté corrupto. El visor solicitaba `DecodePixelWidth=1600` y la miniatura `360`, ampliando desproporcionadamente las imágenes estrechas: hasta 1600 × 240000 píxeles en este caso. Esto explica el riesgo de gran asignación de memoria y la parada protectora observada; no se desactivó ni aumentó el presupuesto para ocultarla.

## Cambios

- Decodificador compartido para imágenes y miniaturas. Lee dimensiones antes de decodificar, no amplía el original y limita ambos lados a 1600 o 360 píxeles. Usa un stream local que se cierra al completar la carga.
- La miniatura de PDF también limita el lado más largo.
- El visor muestra fondo cuadriculado, dimensiones originales y ruta para identificar transparencia y recursos muy estrechos.
- Las reparaciones de una revisión cuyo nuevo extractor devuelve `Empty/no_text` conservan el texto anterior y guardan un intento ligado a ruta, tamaño, fecha, época del catálogo y versión del extractor. No se repite en cada barrido; cambiar archivo o extractor admite una nueva lectura. No se marca el texto antiguo como extracción nueva ni se borran originales.
- Fallos reales, límites de lectura y excepciones siguen siendo visibles; no se convierten indiscriminadamente en archivos vacíos. La exclusión explícita elimina también el registro nuevo de reparación.
- El diagnóstico incluye cuántas reparaciones conservan el texto anterior.

## Evidencia

21 comprobaciones WPF aprobadas con 1×150, 150×1, 4096×64, 64×4096 y la imagen Qt original: límites de imagen/miniatura, superficie de transparencia, originales idénticos y asignación de memoria acotada. Aumento máximo de commit observado en el proceso de prueba: aproximadamente 77,2 MiB. Resultado: `.evaluation/image-memory-current/result.json`.

6 comprobaciones de reparación aprobadas: persistencia, texto conservado, reapertura, ausencia de falso error, reintento al cambiar extractor y reanudación al modificar el HTML. La batería incremental existente mantiene 34 comprobaciones aprobadas.

Computer Use en el ejecutable publicado abrió la imagen Qt original y confirmó imagen presente, caption 1×150 y fondo cuadriculado mientras continuaba la indexación. Árbol de accesibilidad: `.evaluation/image-memory-current/computer-use.json`. El proceso principal mostraba aproximadamente 185 MiB privados y 195 MiB de commit máximo en esa comprobación puntual. Esto no es una prueba de resistencia prolongada ni de todo el corpus.

El barrido completo sigue en curso. No se afirma que todos los archivos personales se hayan comprobado ni que todos los errores futuros hayan desaparecido. El límite de memoria continúa activo. La relevancia multimedia y la carga en frío de la búsqueda conservan sus pendientes en `VALIDACION_BUSQUEDA_REAL_Y_PREVIA.md`; la sección 1 sigue abierta.
