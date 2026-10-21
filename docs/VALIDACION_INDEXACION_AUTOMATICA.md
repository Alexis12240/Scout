# Porcentajes e indexación automática por lotes

Entrega sobre el mismo `app/Scout.exe`. Complementa la implementación multimodal nativa; no cambia el modelo ni reconstruye el índice textual por cambiar el planificador.

## Comportamiento

- Archivos: el descubrimiento muestra un porcentaje **estimado** respecto al catálogo anterior. Si aún no hay catálogo, declara que el total está en descubrimiento. No muestra 100% estimado antes de terminar. La extracción muestra porcentajes exactos respecto a cada lote conocido; no son una estimación del tiempo restante.
- Semántica: porcentajes separados de archivos de texto, archivos multimedia y fragmentos de texto. Se muestran cantidades, omitidos y diferidos. Un archivo con texto y canal visual participa en dos tareas; el progreso conjunto cuenta tareas, no archivos únicos ni segundos de trabajo.
- Mientras continúa el barrido, cada grupo de 100 nombres permite extraer hasta 25 contenidos. Esos contenidos se comprometen antes de continuar. La selección temprana consulta solamente los caminos de ese grupo, sin releer todos los cuerpos del catálogo cada 100 archivos. El drenaje final recoge lo restante.
- El modelo consume instantáneas ya comprometidas mientras el comprobador sigue trabajando. Ya no fuerza ni espera un barrido completo al iniciar semántica. Se mantienen las comprobaciones de revisión, identidad y acceso antes de publicar.
- Con semántica habilitada, el arranque, los cambios de archivos y los lotes extraídos solicitan trabajo automáticamente. Basta tener instalado el motor y el modelo elegidos: Scout los carga cuando corresponde; no exige mantener un proceso residente. Si faltan, queda pendiente sin lanzar el instalador.
- Las solicitudes se agrupan y se admite una sola tarea semántica. Cada pasada automática incorpora hasta ocho medios nuevos, cede tras unos 30 segundos entre archivos, y procesa hasta 16 turnos de documentos de texto. Un documento largo avanza hasta 30 fragmentos adicionales por turno, conservando sus checkpoints. El límite temporal es entre archivos; un archivo individual conserva los límites del lector multimedia.
- Si queda trabajo, solicita otra pasada, con separación mínima de diez segundos entre inicios. Reutiliza la misma sesión del modelo entre lotes pendientes y conserva los presupuestos de recursos y la prioridad de las consultas. No muestra un aviso emergente por cada lote automático.
- **Detener tarea** suspende el automático de forma persistente. **Indexar / reanudar** vuelve a habilitarlo. La pausa semántica y su recuperación durable siguen vigentes. Un fallo fatal de motor o presupuesto detiene el automático para reintento explícito. Un medio corrupto queda aislado y no bloquea los archivos sanos siguientes.
- La reconciliación de vectores usa la pertenencia al catálogo, independientemente de que un cuerpo esté momentáneamente pendiente de extracción. Conserva los vectores previos reutilizables; los filtros de consulta impiden mostrar contenido desactualizado. Los errores de extracción tampoco se confunden con una enumeración incompleta al confirmar las raíces del journal.

## Evidencia

Archivos de ejecución y regresión: `.evaluation/pipeline-current/`.

| Comprobación | Alcance |
|---|---|
| Integración real WPF / llama.cpp | Modelo y proyector Q8 nativos en NVIDIA. Retiene deliberadamente el comprobador después de 100 de 147 archivos iniciales y verifica que texto y seis medios ya se guardan antes de soltarlo. Continúa todos los textos, incluido un documento largo; verifica ausencia de inferencia repetida, detención persistente, falta de modelo y aislamiento de un PNG corrupto seguido de una imagen sana. |
| Índice incremental | Conservación de vectores reutilizables durante una sustitución pendiente, revisión de snapshots, movimientos, nombres durante indexación, cancelación, exclusiones y migración histórica. El fixture de migración elimina sus índices y triggers dependientes antes de simular la columna antigua ausente. |
| Panel WPF | Progreso determinado cuando existe porcentaje, actividad desconocida indeterminada, acciones disponibles durante el barrido y verificación real de perfil sin embeddings documentales. |
| Regresiones | Búsqueda general, journal incremental y extracción/actualización de PDF. |

Estas pruebas demuestran funcionamiento y solapamiento. No constituyen una medición del tiempo total de indexación de todas las carpetas personales ni un benchmark prolongado. Los porcentajes de archivos procesados no equivalen a porcentaje de tiempo, y los totales pueden aumentar cuando se descubren archivos nuevos.

## Resultado de la publicación

- 34 comprobaciones incrementales, 219 generales, 19 del journal, 23 del panel WPF, 17 de la integración automática real, seis pruebas de PDF y 25 de lectores/persistencia multimedia: todas aprobadas.
- La verificación del binario publicado detectó un bloqueo de contexto al ejecutar el lector visual desde `App.OnStartup`. Se corrigió ejecutando el trabajo asíncrono fuera del contexto del dispatcher. El propio `app/Scout.exe --media-visual-worker` completó la imagen en 879 ms y el PDF en 707 ms, ambos con código 0 y PNG/respuesta válidos. No son tiempos de embeddings ni de indexación completa. Prueba reproducible: `tests/check_published_media_worker.ps1`; resultados en `.evaluation/pipeline-current/published-worker/`.
- Computer Use verificó el perfil personal con comprobación de archivos e indexación semántica activas simultáneamente, porcentajes visibles por tarea, GPU NVIDIA y páginas visuales en proceso. El índice multimedia pasó de inexistente a dos archivos y 16 unidades guardadas durante esta comprobación. Son muestras iniciales; la primera pasada completa de las carpetas continúa.
- El panel se abre en su parte superior para que los porcentajes de comprobación y semántica sean visibles desde el inicio.
- Hashes de publicación en `.evaluation/pipeline-current/published-artifacts.json`, coincidentes con la compilación y con la DLL Rust. Se conserva una única aplicación operativa en `app/Scout.exe`.

## Corrección del aviso «lector multimedia terminó con error 3»

`bst-bme688-ds000.pdf`, un PDF AES-256 de 60 páginas que admite apertura sin contraseña de usuario, reproducía dos fallos del componente de Windows: excepción COM al cargarlo y terminación nativa al avanzar a una página posterior. La prueba inicial de dos páginas no bastaba para aceptar el documento completo previsto.

La ruta configurada para PDF utiliza ahora Poppler 26.07.0, disponible localmente, en procesos aislados. El manifiesto `media-tools.json`, junto al modelo, fija los hashes de `pdftoppm`, `pdfinfo` y sus 121 DLL. Se rechazan hashes distintos y cambios en el conjunto de bibliotecas antes de ejecutar el lector. Se conservan los límites de memoria/CPU por proceso, 90 segundos por lector, diez minutos por archivo y las restricciones de páginas/píxeles. No se descargan herramientas durante la indexación.

Se verificaron las 20 páginas previstas del documento real, con numeración correcta, derivados PNG y hash original idéntico. La cobertura sigue declarada como **20/60 páginas**; no se presenta como lectura de las 60. Se comprobó visualmente la página 9 y se rechazó un PDF de prueba que exige contraseña. El camino anterior de Windows permanece disponible cuando no hay lector PDF alternativo configurado; las imágenes conservan su lector aislado.

Los avisos identifican ahora el archivo, conservan un diagnóstico acotado y distinguen el fallo individual del motor. Un archivo defectuoso espera 30 minutos antes de reintentarse; no bloquea los sanos ni se vuelve a intentar en cada lote. Se liberó una vez el plazo de los reintentos PDF fallidos al instalar la corrección, conservando intentos, estados, vectores y archivos originales; queda registrado en `retry-migration.json`.

Evidencia en `.evaluation/media-error-current/`: 25 regresiones de lectores, seis comprobaciones del PDF completo previsto y verificación de herramientas, veinte de continuación automática, diez de integración WPF/calidad real con llama.cpp y pruebas negativas de contraseña. Las cinco consultas de modalidades en español mantienen el documento esperado en el puesto 1, incluido el PDF vuelto a generar con el lector nuevo. Los índices compatibles conservan su perfil y no se reconstruyen por instalar el lector.

Aceptación en el perfil personal: el PDF que originó el aviso quedó publicado con 20 unidades y cobertura 20/60, con su original intacto. Computer Use confirmó que desapareció el aviso y el siguiente archivo continuó procesándose automáticamente. Evidencia final: `.evaluation/media-error-current/validation.json`, `personal-recovered.json` y `computer-use.json`.


## Imágenes grandes, motivos y vista previa

Validación posterior y correcciones del estado: [informe](VALIDACION_IMAGENES_ESTADO_PREVIA.md). Incluye imágenes reales de 58,98 megapíxeles, vista previa PDF nativa, cobertura frente a revisión del lote y respuesta de la interfaz.
