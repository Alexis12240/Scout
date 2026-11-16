# Multimodalidad nativa de Scout — validación del 18 de octubre de 2026

Actualización de planificación y progreso: [porcentajes e indexación automática por lotes](VALIDACION_INDEXACION_AUTOMATICA.md).
Se implementa en el desarrollo principal y se publica en el mismo `app/Scout.exe`. Trabajo del agente principal, sin delegación. El PDF maestro permanece intacto. Esta entrega incorpora los canales conjuntamente; no declara terminados todos los requisitos de la arquitectura ni indexado todo el corpus personal.

## Implementación

- EmbeddingGemma 2 Q8 existente + proyector multimodal Q8 emparejado, mediante llama.cpp b11671. No se incorpora Python al procesamiento multimedia de la aplicación.
- Imágenes completas y páginas PDF renderizadas en procesos hijos de Windows; audio local directo en ventanas de hasta 30 segundos, con solapamiento; video mediante frames y ventanas de audio. FFmpeg/ffprobe están fijados por SHA256 en el manifiesto local de herramientas.
- El servidor recibe bytes por HTTP loopback autenticado. Se fija explícitamente `LLAMA_MEDIA_MARKER`; el servidor usa un marcador aleatorio si no se configura, aunque la biblioteca tenga otro predeterminado.
- «Indexar por significado» incorpora primero los medios pendientes y continúa el plan textual. El buscador reúne ambos tipos de resultados. Las unidades conservan canal, página o tiempos, y la interfaz muestra esa evidencia.
- Índice adicional `semantic-multimodal.sqlite`; se conservan el perfil textual y sus vectores. Las unidades exactas se reutilizan por hash y contrato, incluso al reubicar un archivo. Cola durable y checkpoint por unidad; publicación del documento en una transacción, con revisión y acceso comprobados nuevamente.
- Vectores float32 binarios de 256 dimensiones normalizadas, búsqueda con el producto escalar SIMD existente y caché limitada a 65.536 vectores reutilizables (64 MiB de payload, más metadatos). No se almacenan vectores como arrays JSON en el índice.
- Lectores limitados a un derivado por vez: imagen hasta 1280 px de lado, límite de píxeles configurado, páginas/segundos configurados y hasta 120 frames. Las coberturas parciales se declaran, sin presentar un frame muestreado como evidencia continua de una escena.

OCR y ASR siguen como canales complementarios. Los embeddings de imagen/audio no exigen transcribirlos antes; esta implementación no declara validada la transcripción literal ASR.

## Artefactos y compatibilidad

| Artefacto | SHA256 |
|---|---|
| Backbone `embeddinggemma-2-Q8_0.gguf` | `2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135` |
| Proyector `mmproj-embeddinggemma-2-Q8_0.gguf` | `c4a8a52691ecef40618438928bdf9e68379b854e24166f292592353db0aab64f` |

El CDN no permitió descargar el proyector completo durante la primera preparación. Se reprodujo con el conversor oficial b11671 a partir de los pesos originales ya guardados en el equipo. Tras comprobar que el directorio de tensores era idéntico, se sustituyó únicamente la cabecera por la publicada. El archivo completo resultante, 554.821.024 bytes, coincide con el SHA256 oficial: no es una variante del modelo. Procedencia, cabecera de referencia y registro de conversión: `.evaluation/multimodal-current/projector-provenance.json` y archivos contiguos.

La referencia de implementación es DigUp, commit `7db9537712995d14e50e0e44baa00f721b98f1c6`. La revisión de fuentes está en `.evaluation/digup-reference-current/REVISION_SCOUT.md`. Sus pruebas se utilizaron como referencia independiente; se ejecutaron las comprobaciones propias de Scout con el runtime de Scout.

## Pruebas realizadas

| Prueba | Resultado y alcance |
|---|---|
| Protocolo y artefactos nativos | 59 comprobaciones: hashes, marcador, separación del contrato multimedia, perfil textual, cancelación, respuestas inválidas y supervisión. Son fixtures de protocolo, distintos de las pruebas del modelo real. |
| Lectores y almacenamiento | 25 comprobaciones con archivos reales de prueba: imagen, PDF de dos páginas limitado a una, voz, silencio y MP4 con audio; persistencia, acceso, cambio de revisión y rollback. |
| Modelo real CPU | Consulta con/sin proyector: coseno 1. Referencia de DigUp: consulta 0,999927 y audio 0,999872. Imagen y audio producen vectores finitos y normalizados; imágenes diferentes producen vectores distintos. |
| Modelo real NVIDIA | 9 comprobaciones con backbone y encoders en Vulkan1. Consulta con/sin proyector: coseno 1. Referencia: consulta 0,9999975 y audio 0,9999957. Repeticiones calientes conservan vectores con coseno mayor a 0,9999. |
| Flujo completo WPF | 10 comprobaciones: seis archivos, seis unidades calculadas, cero errores; silencio sin vector inventado; las cinco consultas en español sitúan imagen, interfaz, PDF rojo, video azul y voz en el primer puesto. Segunda pasada: cero unidades calculadas. |
| Reapertura | Nueva ejecución del proceso recupera el índice multimedia y vuelve a consultar sin generar embeddings de documentos. |
| Computer Use | Ejecutable canónico con perfil de prueba aislado: imagen, audio, video y PDF recuperados; audio y video muestran tiempos, PDF muestra página. Tras reabrir, el panel conserva 6 archivos, 6 unidades y 2 coberturas parciales. Evidencia textual en `.evaluation/multimodal-current/computer-use.json`. |
| Regresión | Engine 42, Preferences 26, OCR aislado 13; pruebas de retención conservan su política de eliminación explícita de enlaces y caché compartida. |

La muestra incluye ilustraciones y audio de referencia de DigUp y fixtures PDF/video locales. No es una evaluación estadística de imágenes, idiomas, sonidos o escenas del corpus personal. Evidencia ejecutable: `tests/Scout.Llama.Checks`, `tests/Scout.Multimodal.Checks` y `tests/Scout.Startup.Checks --multimodal`.

## Recursos y optimización medida

El límite duro de memoria comprometida sigue en 2 GiB para texto y para multimedia CPU. Multimedia con GPU necesita 3 GiB; el intento con 2 GiB falló y queda registrado. El límite supervisado de GPU es 1,5 GiB para texto y 3 GiB con el modelo multimedia cargado. Working set del árbol: 2 GiB; memoria privada del host: 1 GiB. Son controles distintos; la supervisión de GPU se ejecuta en fronteras y no constituye un límite duro del asignador.

La pasada WPF NVIDIA observó aproximadamente 1.739.980.800 bytes de GPU dedicada + 126.754.816 compartida, 549.175.296 de working set del motor y 112.959.488 privados del host. Es una muestra de la pasada, no un máximo sostenido. Una infracción detiene la tarea conservando el checkpoint; no se repite el mismo fallo en cada archivo. Auto conserva la alternativa CPU ante fallos admisibles del backend; la elección explícita de GPU no se sustituye silenciosamente.

Con los fixtures de referencia y el modelo ya caliente, dos solicitudes NVIDIA midieron imágenes en 193–195 ms y audio en aproximadamente 39 ms. Incluyen la solicitud de embeddings; no son tiempos completos de indexación, arranque ni una promesa para otros tamaños o equipos. Se verificó también la combinación de encoders CPU con backbone NVIDIA.

### Evaluación INT8 sobre el índice existente

Lectura sin modificaciones de 295.932 vectores, 19.094 documentos y 16 consultas existentes. La simulación INT8 simétrica reduce el payload de 303.034.368 a 76.942.320 bytes, incluyendo normalización. Conserva el primer documento en 11/16 consultas; intersección media top 5: 96,25 %; top 100: 97,3125 %.

**Decisión: mantener float32 en producción.** La reducción de memoria no justifica activar una migración que cambia ese orden sin más aceptación. Es una comparación numérica con máximo por documento, sin filtros de acceso/vigencia ni fusión híbrida; sus tiempos Python/NumPy no son un benchmark del buscador C#. Evidencia: `.evaluation/multimodal-current/int8-corpus-audit.json`.

## Límites que siguen abiertos

- Cobertura completa del corpus personal, archivos complejos, audio largo/múltiples pistas, distintas escenas y otras GPU requieren aceptación adicional. Lo guardado con límites sigue identificado como parcial.
- No se ha ejecutado resistencia prolongada ni una nueva prueba física de apagado/suspensión en esta entrega.
- ANN/HNSW y un planificador heterogéneo general siguen fuera de lo validado. No se cambian los vectores textuales por cuantización INT8 ni se declara energía/velocidad sostenida.
- La aplicación sigue siendo una sola versión canónica. Los perfiles y archivos de pruebas están aislados bajo `.evaluation`; no se incorporan como documentos al índice personal.

Fuentes: [Google, EmbeddingGemma 2 multimodal](https://ai.google.dev/gemma/docs/embeddinggemma/multimodal-embeddinggemma-with-sentence-transformers), [artefactos de DigUp](https://github.com/ARahim3/DigUp/blob/7db9537712995d14e50e0e44baa00f721b98f1c6/Sources/DigUpKit/ModelFiles.swift), [API llama.cpp b11671](https://github.com/ggml-org/llama.cpp/blob/b11671/tools/server/README.md).
