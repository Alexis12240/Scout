# SCOUT CORE 01 — implementación y candidata de prueba

Fecha: 20 de octubre de 2026. Árbol: `C:\Work\active\Scout\Scout-dev`.

Se entrega una integración grande compilada y ejecutada. **El hito integral sigue abierto**: esta evidencia no acredita todos los criterios del plan ni relevancia sobre la colección habitual. La instalación cotidiana y sus datos no se han sustituido. Las decisiones de alcance proceden de la conversación; los documentos adjuntos se trataron como referencias técnicas.

## Ejecución y conservación

- Candidata única: `candidates/core01/Scout.exe`. Se actualiza esa carpeta.
- Iniciar: `powershell -NoProfile -File tools/Start-Core01.ps1`. Usa exclusivamente `.evaluation/core01-data`; se niega a iniciar si falta ese perfil.
- Compilar: `powershell -NoProfile -File tools/Build-Core01.ps1`. Rechaza sobrescribir la candidata mientras sigue ejecutándose. Cerrar mediante **Salir de Scout**, no ocultar la ventana.
- El modelo y proyector existentes en `.evaluation` se referencian directamente. No se copian por compilación. La transcripción añade un único modelo Whisper base y un runtime fijado.
- Respaldo previo de fuentes: `C:\Work\active\Scout\backups\CORE01-pre-desarrollo-2026-10-20.zip`. El manifiesto `CORE01_EVIDENCIA_2026-10-20.json` compara contra ese respaldo, porque el árbol ya contenía numerosas modificaciones anteriores. No se ha restaurado Git ni sobrescrito ese trabajo.
- La reversión de fuentes no se debe aplicar sobre cambios posteriores sin comparar el manifiesto. El perfil aislado se conserva; no se ha ensayado una restauración/migración de la base cotidiana.

## Cambios integrados

| Área | Resultado y fuentes principales | Límite concreto |
|---|---|---|
| Consulta general | `SearchQuery.cs`: filtros de tipo, extensión, carpeta y destino; alias de varios idiomas, texto entre comillas y prefijos desconocidos literales. Ejemplos: `imagen: plano`, `type:pdf identidad`, `ext:txt`, `in:"C:\Mis documentos" control`, `código: recursos`, `application: editor`, `commande: son`. Se filtra antes del cupo de admisión. | El registro tiene alias explícitos, no una traducción automática de todos los idiomas. No se excluye globalmente el código del ámbito Todo. |
| Worker nativo | `NativeWorkerBackend.cs`, `NativeLlamaApi.cs`: proceso propio con IPC binario en stdin/stdout, sin servidor HTTP obligatorio. Carga directa de llama.dll/mtmd b11671, hashes de artefactos, Job Windows, entradas acotadas, CPU/GPU e inventario por API nativa. | ABI x64 fijada a esa revisión. No se permite sustituir DLL arbitraria. Una consulta en marcha termina o agota su plazo antes de reutilizar el canal. |
| Equivalencia multimodal | Un lote nativo conjunto de texto y medios conserva pooling/proyección; CPU selecciona la variante compatible sin cargar Vulkan para inferencia CPU. Se mantiene ggml-base cargado para evitar reejecutar su inicializador al puntuar variantes. | La comparación de vectores no es una evaluación de relevancia ni de rendimiento general. |
| Persistencia | `DurableWorkGraph.cs`, `DerivedWorkSession.cs`, `SemanticDocumentProcessor.cs`: dependencias, propietarios PID/fecha de inicio, leases con fencing, checkpoints y recibos tras publicación idempotente. Reconciliación cuando el sidecar ya se confirmó; invalidación si falta la materialización. | No hay una transacción distribuida entre todas las bases. Las etapas extract/FTS de texto certifican el contenido ya confirmado por el indexador existente; no constituyen un nuevo extractor universal independiente. |
| Identidad | `IndexStore.ContentProof.cs`, `ContentIdentity.cs`: asociación de hash fuerte a revisión durante extracción y antes de derivados cuando procede; bloqueo compartido de lectura, comprobaciones de vigencia y rechazo de cambios. | Archivos grandes/no accesibles pueden conservar identidad sólo por metadatos. No se ha vuelto a leer todo el índice cotidiano para rellenar hashes. |
| Recursos | `ResourceGovernor.cs` y sus puntos de integración: admisión, lotes y esperas por actividad, alimentación, CPU, memoria y presión comunicada por el monitor GPU. Consultas prioritarias; lecturas de hashing y estimaciones de extracción/escritura dosificadas. | Los MiB/s son presupuestos propios estimados, no cuotas físicas del disco. No se mide todavía cola física de disco, desgaste SSD ni cada E/S realizada por librerías/procesos. GPU/VRAM se supervisan en fronteras seguras, sin límite duro del asignador. No garantiza evitar desgaste del hardware. |
| NTFS | `NtfsAccessBroker.cs`, `NativeNtfs.cs`, `MftDiscovery.cs`, `NtfsChangePump.cs`: auxiliar de lectura autorizado por UAC, autenticación de extremos IPC/PID/ruta, transferencia de handle al Scout normal; reintentos con backoff e invalidación tras autorización. USN durable con reconciliación ante gaps. | **Auxiliar por sesión, no servicio permanente instalado.** MFT sigue siendo descubrimiento acotado; Win32 reconcilia rutas, permisos, alias y cambios concurrentes. |
| Acceso visible a NTFS | `NtfsSettings.cs`: explicación, estado compatible/activo y botón de activación en Opciones → Indexación rápida NTFS y Preferencias → General. Presentación inicial cuando corresponde, sin lanzar UAC automáticamente. | El reinicio termina la capacidad. Una instalación permanente con autorización inicial y mantenimiento seguro sigue pendiente. El comando se conserva sólo como acceso adicional. |
| Audio/vídeo | `WhisperWindowSession.cs`, `TranscriptStore.cs`, `NativeMediaTimeline.cs`: ASR local por ventanas acotadas, artefactos verificados una vez por sesión de documento, publicación/reanudación de transcripciones, FTS y evidencia temporal absoluta. Vídeo combina audio y fotogramas muestreados. | Validado con un audio breve real y un vídeo compuesto de integración. Quedan grabaciones largas, varios idiomas, silencio/ruido, codecs y casos personales. El muestreo de fotogramas no acredita comprender cada instante. |
| Navegación | Vista multimedia abre el intervalo ganador. PDF usa caja/altura de evidencia y contexto vertical, conserva zoom y virtualización. Código semántico legible con líneas y pista de declaración. | Si la evidencia sólo identifica una página, no se inventa una región. Las pistas de código no son un AST completo ni contexto exhaustivo del repositorio. |
| Recuperación/ranking | `HybridSearch.cs`: cabeza independiente multimedia y bonos acotados de evidencia; cien frases textuales ya no borran mecánicamente la imagen de prueba. Reutilización de perfiles antiguos de sólo lectura durante transición compatible. | Pesos provisionales; faltan consultas humanas y evaluación de relevancia sobre el corpus habitual. No se acredita que código/dependencias nunca dominen una consulta. |

## Comprobaciones realizadas

Compilación Release y publicación win-x64 correctas. El manifiesto adjunto registra los SHA-256 finales.

- `Scout.Core01.Checks`: 30 comprobaciones, incluida transcripción real local, intervalos desplazados, revisión obsoleta, dependencias, exclusión de doble propietario, recuperación de identidad de proceso desaparecida, fencing y reconstrucción de materialización.
- `Scout.Hybrid.Checks`: 83/83. `Scout.Backend.Checks`: 57. Además se ejecutaron en la integración las comprobaciones existentes Engine (42) y Changes (22). Son regresiones técnicas acotadas, no certificación de campo.
- Worker directo CPU: inicialización correcta, texto e imagen de 256 dimensiones. Comparación con llama-server del mismo runtime/modelo, usado sólo como referencia de prueba: texto coseno aproximado 1, error absoluto máximo 2.39e-8; imagen coseno aproximado 1, error máximo 3.73e-8. Modelo/proyector/plantilla/parámetros iguales. No equivalen a una mejora de latencia de toda la aplicación.
- Candidata WPF ejecutada mediante Computer Use. Se inspeccionaron búsqueda, vista PDF y visor de audio. El PDF abrió la página recuperada con su evidencia. No se reproduce sonido automáticamente.
- Compilación final: pantalla inicial de indexación rápida visible y legible; `video: country` recupera el texto transcrito del MP4, abre el intervalo 00:00:00–00:00:10 y reproduce vídeo local con sonido desactivado. Se observó fotograma y avance temporal. Los SHA-256 y las observaciones figuran en el manifiesto.
- Corpus aislado: ocho archivos; incluye el PDF adjunto de 19 páginas, texto técnico, dos archivos de código, imagen, audio público de JFK y vídeo compuesto con esa imagen/audio, más la prueba de cambios. Cinco documentos textuales y 29 fragmentos. Cuatro documentos multimedia, 44 unidades. Audio 11/11 s y vídeo 13/13 s examinados; dos ventanas de transcripción publicadas. Nueve trabajos semánticos confirmados sin error. Son entidades que se solapan, no deben sumarse como archivos distintos.
- El vídeo compuesto sólo comprueba decodificación/integración. No se ofrece como caso de relevancia real.
- USN físico: cursor guardado y creciente en volumen NTFS real; creación y renombrado de archivo de prueba observados en catálogo y contenido. Se verificó token no elevado de interfaz y worker en esa sesión. El auxiliar elevado termina tras transferir el handle.
- MFT físico en compilación anterior al cambio de pantalla: **1.000.106 registros leídos; presupuesto agotado → Win32**. No se obtuvieron candidatos de una exploración completa. El diagnóstico también informó un gap `usn-unresolved` que solicita reconciliación; no se ocultó como continuidad perfecta.
- El perfil conserva y reutiliza los cinco documentos textuales al reiniciar, sin reconstruir sus vectores. La compilación final añade la pantalla de acceso y el drenaje/cancelación de la operación NTFS al salir.

## Pendientes que impiden cerrar CORE 01

1. Instalación y ciclo de vida seguros de un auxiliar permanente: una autorización inicial, ubicación protegida, actualizaciones y desinstalación. La pantalla visible resuelve el acceso oculto, pero no elimina el UAC por sesión de esta candidata.
2. Completar descubrimiento MFT incremental/reanudable sin retener ni recorrer reiteradamente todo el volumen; demostrar recuperación de journal/gaps en el equipo real. Hoy el fallback Win32 es explícito y operativo.
3. Evaluación sobre la colección habitual: consultas representativas humanas, documentos/fotos esperados, extractos, falsos positivos, latencia fría/caliente y estabilidad de sesiones prolongadas. No se ha abierto todo el corpus ni disparado una reindexación global.
4. Validar audio/vídeo extensos y variados, cobertura OCR, cambios durante extracción, distintas pantallas/DPI y presión sostenida de CPU/GPU/disco. Completar la integración del gobernador donde todavía sólo hay estimaciones de E/S.
5. Revisar todos los criterios S01–S25 del documento base frente a evidencia física. Esta entrega no los declara aceptados por tener clases o pruebas aprobadas.

## Dependencias y reproducción

- llama.cpp [b11671](https://github.com/ggml-org/llama.cpp/releases/tag/b11671); ABI contrastada con sus headers y fuentes. [Inicializador de ggml](https://github.com/ggml-org/llama.cpp/blob/b11671/ggml/src/ggml.cpp) y [registro de backends](https://github.com/ggml-org/llama.cpp/blob/b11671/ggml/src/ggml-backend-reg.cpp).
- whisper.cpp [b5454](https://github.com/ggml-org/whisper.cpp/releases/tag/b5454), CPU Windows; modelo base de revisión HF `0b364b566045a405be7225ee1e415a073e04da77`. `tools/Prepare-Core01Speech.py` verifica ZIP/modelo y genera manifiesto de DLL; licencia MIT conservada en `.evaluation/speech`.
- FFmpeg y Poppler existentes se referencian mediante `.evaluation/media-tools.json`, con huellas fijadas. No se incluyen duplicados de esos programas en cada candidata.
- `tools/Check-Core01NativeWorker.py` comprueba el IPC real; `tools/Compare-Core01Native.py` hace la comparación temporal con el servidor anterior. `tools/Write-Core01Evidence.py` registra diferencias de fuentes, binarios y un resumen de las bases aisladas sin guardar transcripciones completas.
