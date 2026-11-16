# Búsqueda real y vista previa: regresiones de la sección 1

## Dictamen

La sección 1 está reabierta. Las capturas del usuario se reprodujeron en el perfil personal, con la búsqueda Todo y su índice completo. La muestra aislada anterior de ocho archivos no validaba esta experiencia; sus resultados se conservan como históricos y no se atribuyen a la biblioteca personal.

Se trabaja sin agentes, sobre `C:/Work/active/Scout/Scout-dev/app/Scout.exe`. Se mantienen el motor llama.cpp, EmbeddingGemma 2 Q8, Rust y los índices guardados. No se borran archivos originales ni se regeneran todos sus embeddings.

## Causas y correcciones

- La selección de fragmentos consultaba `semantic_chunks` mediante un JOIN de rutas NOCASE contra una clave BINARY. El plan de ejecución mostraba `SCAN c` por cada resultado. El nuevo índice `(path COLLATE NOCASE, ordinal)` permite búsquedas directas. El plan antes/después queda en `.evaluation/real-search-current/query-plan.json`.
- Las comprobaciones de acceso se hacían sobre líderes temporales mientras se recorrían vectores. Ahora se puntúan los documentos y se valida el acceso y la revisión en orden final hasta llenar el presupuesto. Se conservan exclusiones, permisos, identidad física y rechazo de revisiones antiguas.
- Las páginas visibles esperaban detrás del decodificador de indexación. Se reserva un permiso interactivo independiente: máximo un lector de primer plano y uno de fondo. El lector visible conserva límites de 384 MiB y CPU del 50%; el de fondo, 768 MiB y 20%. Esto no preempta ni marca como fallidos archivos que estaban indexándose.
- El rasterizador usaba el lado más largo aunque la vista solicitaba un ancho. Ahora usa ancho físico, incluida la escala DPI, con límite de píxeles. Para geometría se intenta el lector Windows, evitando interpretar el contenido de todas las páginas antes del primer render; se conserva PdfPig como alternativa.
- Un resultado PDF con página conocida omitía localizar palabras. Ahora se buscan glifos directamente en esa página, incluso después de la 500. OCR mantiene sus regiones reales. Una similitud visual sin texto literal solo acredita página o instante; no se inventan cajas de resaltado. Consultar `.pdf` es un filtro de extensión, no una palabra que deba resaltarse.
- Los saltos de línea de fragmentos PDF empujaban los títulos fuera de las filas. Los subtítulos se normalizan a una línea, manteniendo completo el fragmento en la vista previa.
- Google quedaba seleccionado cuando después llegaban archivos. La selección automática sigue al primer resultado disponible; una selección hecha por el usuario se conserva.
- Las consultas multimedia reutilizaban el prefijo asimétrico de documentos. Se separa el vector de búsqueda documental del texto sin prefijo usado para similitud con imágenes/audio/frames. PDF textual/OCR conserva el vector de recuperación documental. La caché distingue ambas consultas; los vectores documentales existentes no cambian.
- Texto y medios se combinaban por cosenos sin calibración entre las distribuciones. Se conservan candidatos de ambas vías por puesto antes de la fusión lexical/nombre. Descripciones explícitas de voz/audio consultan unidades de audio y las muestran aparte de las coincidencias de texto. Esto no certifica el idioma ni elimina documentos técnicos o nombres exactos.

La separación del prompt multimedia sigue el [ejemplo oficial de Google](https://ai.google.dev/gemma/docs/embeddinggemma/multimodal-embeddinggemma-with-sentence-transformers): las descripciones se codifican como texto sin el prefijo de recuperación de documentos.

## Evidencia y límites

- Reproducción por Computer Use de `voz inglesa` en la instalación anterior: documento de cierre, RFC1751.py, Multimodal.cs, CSV y locale.py, como en las capturas.
- Perfil personal: unos 40 mil nombres y 284 mil fragmentos de texto. El inventario observado tenía 102 MP4, ninguna extensión de audio independiente y una única ventana `audio_native` guardada. Las imágenes de prueba y los WAV del ensayo aislado no constituían el índice personal del usuario. No se afirma que todo video carezca de audio ni que su indexación esté terminada.
- Las métricas históricas personales mostraban semántica p50 19.950 ms y p95 51.212 ms. Las mediciones por etapa identificaron 7–18 s en recuperación textual, frente a 40–50 ms de embedding de consulta. La primera carga de modelo y caché se registra aparte; no se oculta detrás de tiempos en caliente.
- Búsqueda personal completa: `.evaluation/real-search-current/accepted/queries.json`. Registra las consultas del usuario, primeros datos de archivo local, final de búsqueda Todo, etapas y primeros resultados. El posterior sondeo semántico de diagnóstico no está incluido en `elapsed_ms` de ese archivo final.
- Las capturas no justifican excluir por nombre los archivos de QA o todo el código. No se aplicó una lista negra de archivos ni se borraron derivados útiles para mejorar artificialmente puestos.
- Sigue pendiente acreditar relevancia satisfactoria en la biblioteca personal, especialmente consultas cortas como paisaje/escena y distinción de idiomas. La muestra aislada vuelve a pasar, pero no sustituye esa aceptación. Tampoco se afirma que una consulta con el modelo descargado sea instantánea.

En la pasada personal aceptada, los primeros datos de archivo local estuvieron disponibles entre 16 y 138 ms. Con modelo/caché ya activos, la búsqueda Todo terminó entre 150 y 1.494 ms para las consultas registradas. La primera consulta tardó 21.658 ms: aproximadamente 13.080 ms de preparación y 7.253 ms de primera carga/recuperación. Ese coste en frío sigue abierto; no se atribuye al embedding, que tomó unos 37 ms. `timing-summary.json` conserva los valores.

## Comprobaciones

- Recuperación: 41 aprobadas, incluyendo permisos, perfiles, fuentes obsoletas, empate, cancelación, equivalencia de caché/streaming e invalidación externa.
- Fusión híbrida: 73 aprobadas, incluyendo conservación del candidato multimedia y consulta explícita de audio.
- Contratos llama.cpp: 60 aprobadas; servidor simulado en esta batería. Incluye prompt documental, consulta multimedia sin prefijo, artefactos fijados, dimensiones y liberación.
- Arranque WPF: 12 aprobadas; Rust ejecutado e índice aislado accesible durante tarea semántica.
- PDF: 21 aprobadas con 620 páginas; glifos localizados en página 619 y originales idénticos.
- Vista previa WPF: 10 aprobadas; página 61 visible con cola de fondo ocupada, ancho correcto, cajas de glifos y navegación de regreso.
- Integración real con llama.cpp: 32 aprobadas en `.evaluation/section1-joint-current/20261019042816/result.json`. Paisaje, interfaz, inglés y escena roja alcanzan puesto 1 en esa muestra; español queda tercero y el audio inglés sigue primero. No se convierte ese límite en éxito de identificación de idioma.

Computer Use en el ejecutable publicado: consulta `paisaje`, títulos completos visibles y primer resultado local seleccionado. Apertura de `PFC_hector_holgado_secas.pdf`: página 66/211, zoom 100 %, texto nítido y párrafo de la coincidencia resaltado mientras continúa la indexación. Árbol de accesibilidad y alcance visual: `.evaluation/real-search-current/computer-use-pdf.json`.

La publicación y las verificaciones de interfaz personal se registran en `.evaluation/real-search-current/` junto con sus hashes. El PDF maestro y el TeX originales no se modificaron. Se mantienen las excepciones acordadas de apagado/standby y resistencia formal prolongada.

Computer Use también confirmó `voz inglesa` en el ejecutable publicado: un resultado con unidades de audio en el grupo Audio y video, seguido por Coincidencias de texto. No se reprodujo el video ni se certificó el idioma. Evidencia: `.evaluation/real-search-current/computer-use-audio.json`.
