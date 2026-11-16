# Multimedia local-17: evidencia de implementación y límites

18 de octubre de 2026, America/Cancun. Trabajo sobre fuentes; no instala modelos ni ejecuta el corpus personal.

## Recorrido incorporado

`ContentReader.ReadDetailed` conserva primero texto nativo y llama al adaptador opcional para imágenes/audio/video y PDF sin palabras recuperadas. La aplicación configura un snapshot de `ScoutSettings.Media`. `IndexStore` publica texto OCR/ASR en FTS y conserva la evidencia en `catalog_extraction.media_json`. Activar/cambiar cobertura produce versión de extracción distinta; no requiere borrar índices ni recalcular nombres.

- Imagen: OCR de Windows con idiomas ya instalados, orientación EXIF respetada y bbox por palabra en el bitmap orientado/escalado. No inventa confianza: Windows OCR no la proporciona. El primer frame de GIF/TIFF multipágina figura parcial.
- PDF sin texto recuperado: render de Windows y OCR por página. Conserva página, bbox y tamaño del bitmap. El texto digital existente tiene prioridad. No duplica el texto digital con OCR.
- Audio y audio de video: adaptador opcional FFmpeg + whisper.cpp CPU para la primera pista y primera ventana. Conserva timestamps originales, y declara `Partial(first_audio_track_bounded_window_unvalidated_asr)` incluso cuando el archivo parece corto: no conoce cobertura total ni acredita calidad de reconocimiento.
- Artefactos externos: rutas absolutas, SHA-256 exacto, identificación de build y licencia declarada obligatorios para ejecutable FFmpeg, ejecutable whisper.cpp y pesos. Nunca busca ejecutables automáticamente ni descarga modelos/idiomas. Cambios de artefacto/configuración cambian el perfil.

## Límites efectivos

Desactivado inicialmente. OCR y ASR se activan por separado; ASR exige además `AllowExternalProcesses`. Cuotas predeterminadas: archivo 25 MiB, 20 páginas, 20 millones de píxeles, 60 segundos, 120 segundos de timeout, texto 500 000 caracteres. Se validan rangos de configuración.

FFmpeg acepta exclusivamente protocolos `file` y formatos locales `wav,mp3,mov,matroska,webm,flac,ogg,aac,asf`; excluye playlists HLS/concat. Usa una pista, mono PCM 16 kHz y límite de archivo PCM 20 MB. Whisper tiene dos hilos y CPU; JSON máximo 8 MB. El supervisor drena salida sin almacenar transcripciones en logs, revisa memoria residente de 2 GiB y temporales de 32 MB cada 100 ms, aplica timeout/cancelación y termina únicamente su propio árbol de procesos. Borra temporales propios al salir normalmente o por fallo controlado. Se comprueba tamaño/fecha de la fuente antes de publicar. Las cuotas de proceso son supervisión periódica, no aislamiento de kernel.

No se ha creado una sandbox de red del sistema operativo para ejecutables externos ni un Job Object que garantice memoria límite del árbol. El bloqueo de protocolos de FFmpeg y el recorrido local conocido de whisper.cpp no equivalen a ese aislamiento. Los SHA fijan los tres archivos configurados, no todas sus DLL transitivas; licencia/build son metadatos declarados por el operador, no una auditoría legal automatizada. No se redistribuyen binarios.

Si una capacidad falta, devuelve código explícito como `ocr_language_not_installed`, `asr_disabled`, `media_artifact_missing_or_mismatch`, `pixel_limit` o `media_timeout`; nombres continúan disponibles. OCR no valida fórmulas, tablas ni medidas técnicas.

## Verificación ejecutada

`dotnet build src/Scout.App/Scout.App.csproj -c Release --no-restore`: correcto, cero errores y cero advertencias en el build de integración inicial del adaptador.

`dotnet run --project tests/Scout.Media.Checks -c Release --no-restore`: **20 assertions correctas, ejecución global fallida al cerrar**. Incluye OCR nativo real de PNG y PDF con imagen, bbox/página, rechazo de exceso de píxeles, parser ASR/timestamps, cuota UTF-16, pin alterado, defaults opt-in, serialización, publicación OCR en búsqueda FTS, persistencia de evidencia y reparación de perfil sin editar archivo. Después de imprimir los resultados, el proceso termina con `-1073741819` (`0xC0000005`, access violation). No se considera una suite verde ni acredita estabilidad de producción.

Diagnóstico acotado: `--skip-index` (16 checks, OCR de imagen y PDF una vez) terminó con exit 0. `--skip-index --repeat-ocr` reprodujo el mismo fallo al cerrar, por tanto no se atribuye a SQLite ni a persistencia FTS. Reutilizar engines por idioma y serializar `RecognizeAsync` no eliminó el fallo. Tampoco lo hizo forzar GC ni limpiar pools SQLite. Se conserva el fallo visible para reparación; no se lo oculta mediante `Environment.Exit`. OCR permanece opt-in y desactivado por defecto; antes de considerarlo estable se requiere resolver el ciclo de vida nativo o aislar OCR/render en proceso supervisado. Las fixtures son sintéticas y se conservan en el temporal único impreso por la prueba.

Idiomas detectados: `en-US`, `es-MX`. NuGet informó NU1900 por consulta de vulnerabilidades sin acceso a nuget.org; los paquetes ya presentes permitieron compilar/ejecutar.

Se detectó FFmpeg en PATH mediante consulta de comandos, sin ejecutarlo ni aprobarlo como artefacto. No se encontró whisper-cli en esa consulta. No se ejecutó ninguna inferencia ASR, ningún modelo externo ni ningún archivo personal. Por tanto ASR es una integración implementada pendiente de validación con build/pesos seleccionados, no una función de calidad acreditada.

## Pendientes frente a sección 12 / F7

| Punto | Estado y límite |
|---|---|
| Texto y PDF digital | Continúan en extractor existente; esta entrega añade fallback OCR |
| PDF escaneado | OCR utilizable y probado; límite de páginas visible |
| PDF mixto digital/escaneado | Pendiente OCR selectivo por página; fallback actual solo si todo el documento carece de palabras recuperadas |
| Imagen | OCR probado; embeddings visuales y búsqueda por contenido visual pendientes |
| Audio | Adaptador ASR con timestamps implementado; falta motor/pesos aprobados y evaluación ES/EN/silencio/ruido; VAD no implementado |
| Video | Audio ASR integrado si configurado; muestreo de frames, escenas y fusión temporal pendientes |
| Evidencia | Bbox/timestamps persistidos; visor de regiones y seek temporal desde resultado pendientes |
| Licencias | Pins y metadatos exigidos; falta auditoría de cada build redistribuible y dependencias |
| Aislamiento | Timeout/cuotas/cancelación; resolver access violation nativa al cierre tras OCR repetido; sandbox kernel/red, cuota total de árbol, TTL de temporales tras crash pendientes |
| Cobertura/versiones | Perfil explícito y reparación por desigualdad. PDF digital conserva versión nativa1; fallback OCR devuelve hash media. Índice debe considerar perfil guardado al seleccionar pendientes para evitar reextraer digital |
| CAD/BIM | Continúa descubrimiento por nombre; ningún plugin ni medición inferida |
| Embeddings acústicos, diarización y confianza ASR | Pendientes; no se anuncian como consecuencia de instalar Whisper |

Fuente primaria consultada para flags y formato de JSON whisper.cpp: [CLI oficial](https://github.com/ggml-org/whisper.cpp/blob/master/examples/cli/cli.cpp). La revisión efectiva del ejecutable se fija en configuración y debe validarse al seleccionar un build; no se instala la revisión del enlace.
