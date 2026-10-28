# CORE01: trazabilidad contra Scout_plan.pdf

Fecha: 23 de octubre de 2026. Especificación: PDF aportado por el usuario,
«Arquitectura de búsqueda inteligente», revisión 01, edición del 19 de octubre,
19 páginas físicas. Esta matriz usa los capítulos, no la numeración física.

La instrucción vigente del usuario es integrar todo el alcance funcional del PDF
únicamente con el agente principal y abordar la instalación después. El acuerdo
anterior de multiagentes quedó sustituido el 24 de octubre. El PDF define el objetivo;
los balances históricos y el número de pruebas no lo sustituyen. El capítulo 2 es
un snapshot anterior y no autoriza a rehacer componentes ya existentes.

## Alcance de esta revisión

Inspección de fuentes al comenzar el bloque posterior a
`CORE01_NUCLEO_COORDINADO_2026-10-23.md`, seguida de revisión independiente de
dispatcher, Catalog, Inference, Maintenance y fronteras de publicación del nuevo
bloque. Las filas describen el código integrado que se pudo inspeccionar. No se
ejecutaron modelos, Windows ni NTFS real en esta auditoría. Las pruebas focalizadas
de los agentes y la validación integrada deben conservar su propio informe de fuente
identificada; esta matriz no sustituye ese informe.

«Integrado parcialmente» significa que existe un recorrido productivo comprobable
en las fuentes, pero falta parte del contrato o su validación conjunta. «Evidencia
pendiente» significa que la aceptación exige una medición que esta inspección no
aporta. Ninguna fila autoriza a declarar CORE01 aceptado.

## Matriz de requisitos y cierre

| ID / capítulo | Requisito del PDF | Recorrido o contrato existente | Brecha y evidencia necesaria para cerrar |
|---|---|---|---|
| P01 / 1 | Búsqueda local propia, progresiva e independiente del modelo | `Scout.Core/IndexStore.cs`, `SearchCoordinator.cs`, `HybridSearch.cs`; `Scout.App/MainWindow.xaml.cs` y `SearchDocumentSources.cs` conectan nombres, texto y semántica | Integrado parcialmente. Verificar recorrido visible sin modelo y con Windows Search desactivado; medir primera respuesta y enriquecimiento con indexación concurrente. |
| P02 / 1, 2 | Privacidad, acceso vigente y cancelación no destructiva | `ContentAccessPolicy.cs`, `FileIdentity.cs`, elegibilidad del índice y `NativeWorkerBackend.Request`; la consulta tiene generaciones con autoridad de publicación | Conservar barreras de acceso antes del top-k efectivo y al abrir. Probar revocación, sustitución durante lectura y cancelación rápida con el worker real; no sustituir identidad Windows por mocks para aceptar. |
| P03 / 3 | Supervisor responsable de planificación, políticas, recursos y salud | `BackendOrchestrator.cs`, `ResourceGovernor.cs`, `BackendActivityScope.cs` y `DurableWorkDispatcher.cs`; sesiones/coordinadores llaman admisión y notifican fallos | Integrado parcialmente. El dispatcher selecciona trabajo de texto y medios del grafo desde el recorrido productivo; catálogo, extracción y mantenimiento aún no comparten esa selección durable. WPF conserva vida de aplicación y parte de política de trabajo. |
| P04 / 3 | Search con clasificación, canales, cancelación y evidencia vigente | `SearchCoordinator.cs`, `SearchQuery.cs`, `SearchDocumentSources.cs` y `SemanticSearch.cs` | Pipeline de documentos ya conectado. Apps/comandos siguen en WPF; la vida del modelo se delega a InferenceSessionOwner. Probar extremo a extremo todos los modos, cambios de filtros, cancelación y fallback durante fallo nativo. |
| P05 / 3 | Catalog posee proveedores, identidad, disponibilidad y cursores | `CatalogCoordinator.cs` posee mailboxes de metadatos/descubrimiento, generaciones, `NtfsChangePump`, continuación MFT y barrera de cambio de roots/exclusiones; WPF envía solicitudes mediante `CatalogIntegration.cs` | Integración nueva verificable. El backend conserva identidad, proveedor y fallback existentes. Falta despacho DAG para catálogo y extracción; acreditar cursores y cobertura bajo fallos Windows. El barrido delega parsing/publicación en ExtractionCoordinator y PersistenceCoordinator, liberando el turno de descubrimiento antes del dominio hijo; falta acreditar cobertura/cursores Windows y el DAG completo del catálogo. |
| P06 / 3 | Extraction convierte revisiones estables en unidades/manifiestos | `ContentReader.cs`, `ContentExtraction.cs`, `PdfPageTextWorker.cs`; extracción del barrido en `IndexStore.cs`; `ExtractionCoordinator`, `MediaTimelineProcessor` y `PdfMediaProcessor`, conectados por los adaptadores App | Integrado parcialmente. Parsing de cuerpo/FTS y política temporal/PDF semántica tienen dueños en Core. PdfTextCoordinator ya posee batch, continuación, retry y drenaje de texto PDF; MediaWorkPlanner ya prepara fuentes y rutas en Core; ImageMediaProcessor y MediaUnitExecutor ya poseen imagen y ciclo/retry por unidad; las políticas globales de pasada todavía conservan decisiones WPF. Falta cerrar esas fronteras y su aceptación nativa. |
| P07 / 3, 9 | Inference posee preparación, lotes, sesión y perfiles | `InferenceCoordinator.cs` posee runtime de una sesión, mensajes Profile/Text/Media, límite de requests/bytes, validación de perfil/vectores y cierre tras drenaje; `SemanticEngineSession` lo conecta a adaptadores reales | Integración nueva verificable. Usa una sola admisión global por petición y reserva consulta. InferenceSessionOwner ya posee creación, reemplazo, retirada, cierre y política idle; WPF comunica un snapshot de actividad. Falta comparar vidas de workers y acreditar recuperación/consumo con el modelo real. |
| P08 / 3, 4 | Persistence posee commits idempotentes, leases, outbox y derivados | `DurableWorkGraph.cs`, `ChangeJournal.cs`, `ChangeJournal.Ntfs.cs`, stores, procesadores e `IReconciliationPersistence`; `PreparedSourceProof` separa lectura del original de publicación SQL | Integrado parcialmente. Maintenance ya posee una frontera journal/catálogo; persisten varias fronteras independientes para grafo/jobs/sidecars. Falta un contrato de persistencia completo y probado del conjunto. No existe transacción única entre almacenes distintos. |
| P09 / 3 | Maintenance reconcilia gaps, integridad y fallos | `MaintenanceCoordinator.cs` captura snapshot de cambios, ejecuta scan en lane Catalog y confirma únicamente run_id nuevo completo sin errores; `FileChangeJournal` lo conecta al barrido productivo | Integración nueva para journal/catálogo. Recuperación de leases, sidecars, PDF y pruebas de integridad continúa repartida; no todo mantenimiento es unidad durable del dispatcher. |
| P10 / 3.2, 11 | Mensajes tipados, canales acotados y estado con dueño | Canales de `ChangeJournal`, `CatalogCoordinator`, `InferenceCoordinator` y `MaintenanceCoordinator`; generación Search y admisión global; límites de payload/rutas y retiro de scopes | Cobertura ampliada y conectada. ExtractionCoordinator y PersistenceCoordinator ya tienen mailboxes acotados y drenaje. Falta completar la política multimedia/planificación fuera de WPF y su recuperación conjunta. Las próximas fronteras deben mantener backpressure, cancelación, fallo, drenaje y evidencia de uso productivo. |
| P11 / 4 | DAG durable: observar, verificar, extraer, FTS/vectores, publicar | `DurableWorkDispatcher.Next` consume `ReadyWork`; `SemanticSearch.IndexSemanticCore` prepara candidatos y ejecuta unidades de texto o medios; procesadores conservan `ClaimScheduled` transaccional | Integración real nueva para texto/medios. Selección es advisory y no añade un segundo lease. Extracción ejecuta su DAG real; los cinco dominios comparten turnos de proceso sin una segunda reserva. Falta el DAG completo de catálogo/mantenimiento y texto PDF. El DAG semántico textual reconoce el cuerpo ya materializado por el DAG de extracción. |
| P12 / 4.1 | Costes, prioridad interactiva, aging/equidad y presupuestos | Dispatcher aplica prioridad/coste y rotación durable; limita rachas entre rutas elegibles de prioridad comparable; texto cede por fragmentos, PDF por páginas y audio/video por ventanas | Integrado parcialmente. La pasada multimedia completa ya no precede obligatoriamente al texto. Falta incluir otros dominios y medir coste de planificar todo el catálogo, latencia de unidades, RAM/VRAM física y coeficientes en hardware real. El límite de páginas/segundos de contenido no garantiza un tiempo de cómputo fijo. |
| P13 / 4.2 | Pausa, retry, lease, checkpoint, obsolete y completed fiables | Grafo con leases/fences y recibos; trabajos semánticos y checkpoints; publicación comprueba fuente vigente | Cubierto por contratos parciales y pruebas dirigidas previas. Falta un recorrido global de crash/reinicio/suspensión que recupere todos los dominios sin doble publicación ni pérdida de progreso. |
| P14 / 5 | NTFS MFT+USN consistente con fallback Win32 | `native/scout_identity`, `NativeNtfs.cs`, broker/servicio, MFT y pump; `IndexStore` reconcilia con enumeración normal | Componentes existentes. Probar volumen real: U0, escaneo, replay, cambio de journal, gaps, offline/retorno y falta de permiso. El cursor USN se confirma junto a eventos/gaps en journal, no literalmente junto al catálogo: acreditar equivalencia del outbox o ajustar el contrato. |
| P15 / 5 | Cobertura por ámbito, hard links y ausencia segura | `catalog_scan`, `FileCatalog`, barrido Win32; `ScopedMftDiscovery` es semilla con continuación, no barrido de verdad independiente | Acreditar que escaneos parciales no purgan; probar enlaces múltiples, renombre de árbol, reemplazo atómico y reciclado de File ID. La tabla de semilla MFT tiene clave `(root,file)` y no representa por sí sola todas las ubicaciones de hard links; conservar reconciliación. |
| P16 / 6 | Identidad física, ubicación, bytes, extracción e input separados | `ContentIdentity`, `DerivedRevision`, inputs/cache/perfiles; `PreparedSourceProof` captura hash cancelable fuera del lock de checkpoint y lo persiste con la publicación ligada a revisión | Integrado parcialmente. Se corrige lectura extensa bajo lock de persistencia. El hash extenso continúa por quanta de 16 MiB en un almacén durable de checkpoints SHA-256, con revisión nativa, CAS y recibo de publicación al catálogo. El verify del DAG conserva fallback explícito mientras falta el hash completo; no confunde progreso con prueba. Falta aceptar revisión/USN/reinicio en Windows y completar reutilización segura de derivados terminados sin prueba inicial. |
| P17 / 6.2 | Invalidación mínima según cambio | `SemanticStore.Relocation`, `PendingRelocation`, `DerivedMediaRelocation`, versiones del extractor y claves de inputs/perfil | Probar tabla completa de cambios con corpus controlado. Un vector dependiente del título no puede prometer reutilización universal tras renombre; ranking no debe cambiar embeddings. |
| P18 / 7 | Intención, ámbitos, ranking calibrado y evidencia | `SearchQuery`, `DocumentNameRanking`, `HybridSearch`, `Ranking`, stores de recuperación exacta y localizadores | Implementación existente, aceptación pendiente. Qrels humanos ES/EN, nombres/código/visual, consultas reservadas y falsos positivos; comparar RRF/alternativa sobre mismo corpus. No copiar umbrales ni ajustar a un único archivo. |
| P19 / 8 | Comparación controlada 256/512/768 y precisión | `EmbeddingContractDescriptor`, perfiles independientes; `tools/evaluation/benchmark.py` valida corpus, contratos y runs externos | Herramienta de evaluación no produce por sí misma embeddings ni relevancia. Faltan experimentos reales con mismo modelo, segmentación, inputs y corpus; registrar calidad, memoria y frío/caliente. Conservar 256D hasta decisión sustentada. |
| P20 / 9 | Worker llama.dll/mtmd sin Python/HTTP obligatorio | `NativeWorkerBackend`, protocolo en stdio versionado/límite de frame, `NativeLlamaApi`, adaptador nativo; perfil de referencia no se convierte silenciosamente | Ya supera snapshot del capítulo 2. Falta aceptación con artefactos nativos reales: equivalencia, timeout/crash, reinicio acotado, consultas durante indexación y consumo. Compilar no demuestra ejecución. |
| P21 / 10 | Texto/PDF/imagen/audio/video/código con evidencia navegable | `ContentExtraction`, `MediaExtraction`, `PdfPageTextStore`, `TranscriptStore`, `MultimodalStore`, `PdfEvidence`, `CodeEvidence`; visores WPF | Integrado parcialmente. Verificar navegación página/tiempo/región/línea sobre revisión vigente, medios extensos y PDF mixtos. OCR y visual deben seguir canales/perfiles separados. |
| P22 / 10.1 | Cobertura completa, parcial, pendiente, no soportado, sin texto, error, protegido y fuera de política | Cobertura/razón en extracción y stores; continúan páginas y ventanas | Comprobar correspondencia de estados de todos los extractores con texto visible. `ContentReader` limita tamaño/páginas/caracteres y su fallback OCR básico solo se activa cuando no recuperó texto; el conjunto de recorridos debe cubrir PDF mixtos sin anunciar cobertura global falsa. |
| P23 / 11 | Contratos mantenibles, aislamiento WPF, observabilidad y runner | Search/Catalog/Inference/Maintenance core conectados, dispatcher, runners, ABI/protocolo y telemetría; aún existen recorridos multimedia productivos como métodos de `MainWindow` | La separación ha avanzado, pero no cierra arquitectura. Mover extracción/persistencia y política de vida restante con invariantes comprobables; medir SQLite/memoria/latencia. |
| P24 / 12 | Integración coherente A–D, preservando perfiles y datos | Fuentes y parches verificables; runner registra hash inicial/final; avances previos conservados | Cerrar arquitectura y comportamiento conjunto. Instalación, actualización, candidata final y rollback quedan para la etapa posterior por instrucción expresa del usuario; no bloquean implementar el núcleo. |
| P25 / 13 | Aceptación funcional, p50/p95, relevancia, recuperación, recursos | Suites portables, builds cruzados y herramientas de métricas existentes | Pendiente: Windows real, modelo/corpus/hardware identificados, casos dirigidos y sesión cotidiana 2–3 horas. Registrar build, perfil, consultas, tolerancias y resultados. Ninguna cantidad de tests sintéticos reemplaza esto. |
| P26 / 14 | Decisiones trazables y cambios compatibles | Perfiles, runtime fijado, hashes, fallback Win32 y notas de limitaciones | Mantener decisiones de workers/dimensiones/privilegios basadas en evidencia y migraciones explícitas. No mezclar limpieza de disco ni instalación en este bloque. |

## Prioridad de integración

1. **Ampliar el despacho productivo (P03, P11–P13).** Texto y multimedia ya consumen
   selección durable compartida. Falta incorporar catálogo, extracción y
   mantenimiento preservando sus fronteras de commit. El ejecutor confirma en su
   almacén, guarda checkpoint o cede/reintenta; el supervisor no implementa parsing,
   SQL de negocio ni modelos. Un catálogo de handlers sin consumidores reales no
   cierra esta prioridad.
2. **Propiedad de dominios (P05–P10, P23).** Mover políticas y estado de trabajo desde
   WPF; dejar controles, interacción y presentación como adaptadores. Los nuevos
   coordinadores ya trasladan parte del estado, no toda la política. Definir cierre,
   fallo y backpressure antes de introducir concurrencia adicional. Evitar una doble
   adquisición del mismo lease entre dispatcher y procesadores actuales.
3. **Continuidad e identidad (P14–P17).** Integrar el outbox de cambios y la
   reconciliación con Persistence/Maintenance; verificar fallos entre cada commit.
   Ampliar hash de archivos extensos de forma acotada y recuperable antes de etiquetar
   esa ruta como prueba criptográfica completa.
4. **Cobertura, relevancia y evidencia (P18–P22).** Completar recorridos de medios y
   visores; ejecutar evaluación reproducible con juicios humanos. Las evaluaciones
   de dimensión son una comparación, no una migración automática.
5. **Aceptación conjunta (P01–P02, P20, P24–P26).** Ejecutar contratos dirigidos y
   escenario Windows representativo sobre la misma fuente identificada. Preparar
   luego el proceso de instalación acordado con el usuario.

## Evidencia previa que se conserva

El último bloque validado antes de esta auditoría registró `15/15` casos del runner
portable, incluida compilación cruzada, con hash de código
`428da989eac573124a416add227429058d3d065d6fe11581dc80202f394c050d` y
`CORE01Accepted=false`. `CORE01_NUCLEO_COORDINADO_2026-10-23.md` identifica suites,
alcance administrado del backend y exclusiones Windows. Es evidencia histórica de
ese código; no valida automáticamente modificaciones posteriores.

Para actualizar una fila se debe registrar: requisito, archivo/punto productivo,
entrada/salida, cancelación/fallo, frontera durable, prueba y resultado, y brecha
restante. Si una prueba requiere Windows, modelo o juicios humanos y aún no se
ejecutó, el estado continúa pendiente.

## Hallazgos de revisión cruzada de este bloque

- Se detectó una carrera entre `InferenceCoordinator.Dispose` y el cierre del pump:
  liberar el CTS antes de emitir Cancel podía producir `ObjectDisposedException`.
  El código revisado incorpora una barrera `cancellationSent`. El ingreso también
  limita bytes pendientes antes de copiar un payload multimedia; contar requests
  sin contar buffers no aportaba una cota adecuada de memoria retenida.
- Se detectó cambio directo de configuración del store desde preferencias mientras
  podían continuar operaciones antiguas. `CatalogCoordinator.ConfigureAccessAsync`
  ahora retira la generación, espera el drenaje físico y aplica roots/exclusiones
  antes de permitir nuevas operaciones, incluida una edición sólo de exclusiones.
- Se detectó hashing de hasta 2 GiB con token predeterminado dentro del callback de
  checkpoint, capaz de impedir renovación y cancelación. La prueba se prepara con
  token fuera del lock y el commit recibe un objeto inmutable ligado a revisión.
- Se detectó que un timeout interno expresado como OCE podía detener la pasada
  textual como si el usuario la hubiera cancelado. El recorrido por fuente ahora
  distingue el token del usuario y conserva el tratamiento de error independiente.
- La evidencia de scan utiliza un identificador durable nuevo de ejecución, estado
  completo y ausencia de errores. El journal confirma únicamente la generación
  capturada; esto conserva eventos posteriores y permite replay tras crash entre
  ambos almacenes. Sigue siendo un protocolo de dos almacenes.

Estos puntos documentan revisión y correcciones inspeccionadas. Su aceptación
depende del informe de pruebas del bloque, y la aceptación Windows permanece abierta.


## Actualización del 24 de octubre: P06/P08/P23

El agente principal completó las conexiones que habían quedado sin implementar:
`IndexStore.Extraction.cs` abre la revisión estable y confirma por comparación de
identidad/revisión/epoch. `IndexStore.IndexAsync` usa ahora ExtractionCoordinator
→ PersistenceCoordinator para cuerpo, FTS y manifiesto. Discovery cede su permiso
antes de esperar extracción y lo recupera después; no hay admisión anidada para
la misma cuota. Se conserva el cuerpo anterior cuando una reparación no obtiene
texto. La suite Extraction incluye el recorrido real y rechazo de epoch obsoleto.

Las filas P06/P08 siguen parciales para el alcance completo: no se unificaron todos
los extractores avanzados ni los sidecars, ni el dispatcher de todos los dominios.
El registro de reanudación identifica la nueva evidencia y las pruebas Windows
pendientes. El acuerdo vigente es trabajo sin agentes adicionales.


## Actualización del 24 de octubre: recuperación P08/P09/P13

`WorkRecoveryCoordinator` y las operaciones de recuperación de `DurableWorkGraph`
se conectan ahora a la reconciliación textual y a los recibos multimedia. El texto
revisa lotes con cursor durable por perfil, incluyendo fuentes con publicación ya
confirmada para detectar materialización perdida. La inspección queda fuera de SQL;
las reparaciones mantienen claims/fences y la invalidación respeta dueños vivos.
La nueva suite `Scout.Recovery.Checks` y el registro `CORE01_RECUPERACION_2026-10-24.md`
describen los escenarios y límites. Sigue pendiente el mantenimiento universal
planificado entre todos los dominios; no se declara cerrado P09 completo.


## Avance de implementación: permisos largos y extracción durable

Por indicación vigente, la aceptación conjunta Windows se realizará después de la
implementación. No se utiliza como sustituto de los pendientes de código.

`WorkLeaseHeartbeat` renueva independientemente de los callbacks del modelo; se
conecta al procesador textual y a la extracción. Una pérdida del lease cancela la
unidad y el cierre drena el timer antes de ceder el claim. Se comprueba con reloj
controlado una operación de más de diez minutos, pérdida de propietario y cierre.

`ExtractionWorkPlan` conecta la observación del catálogo, la extracción real con
commit atómico cuerpo/FTS/manifiesto, y la confirmación de publicación en el grafo.
Recupera recibos cuando ya existe la materialización y reabre salida faltante. Se
conserva la excepción de versión del PDF digital frente a la capacidad OCR. La
selección de candidatos de catálogo sigue en su dominio; este avance no convierte
el dispatcher texto/medios en un dispatcher universal ya terminado.

Validación conjunta: /workspace/scout-domain-validation/report.json, 19 pasos,
fuentes sin cambios durante ejecución. Extraction 35, Recovery 18 y Documents 44
comprobaciones. Quedan pendientes coordinación global entre dominios, selección
global del trabajo de mantenimiento, hash durable de fuentes extensas, vida del
modelo todavía dirigida parcialmente por WPF y los restantes cierres de la matriz.


## Avance: propiedad de vida del modelo (P07/P23)

`InferenceSessionOwner` serializa creación/reemplazo/retiro, acota las solicitudes
de sesión y espera el drenaje físico. Un fallo de retiro bloquea el reemplazo de
estado desconocido. Cancelar un solicitante no cancela el retiro de otro dueño.
El cierre rechaza admisión; la política idle reside en Core y recibe un snapshot
operacional, sin controles WPF. `SemanticSearch`, `ExitScoutCore` y diagnósticos
usan este dueño. La ventana conserva preferencias, estado de presentación y
adaptadores de progreso; no se declara cerrada toda su separación arquitectónica.

Las fixtures Windows ahora instalan sesiones mediante el dueño; tras el primer
fixture, nuevas sesiones usan la fábrica de producción. Las pruebas Core cubren
cambio de configuración, cola llena, retiro lento, cancelación, cierre, fallo y
política idle. La compilación de Startup.Checks forma parte del runner. Ejecución
visual y mediciones del runtime nativo permanecen en la aceptación Windows posterior.


## Cruces de sesión, selección paginada y mantenimiento de extracción

El dueño de sesiones registra adquisiciones con reloj monotónico para impedir que
un snapshot idle antiguo retire una sesión recién solicitada. Expone retiro en
curso y clase de fallo sin almacenar mensajes privados; una construcción fallida
puede reintentarse, mientras un retiro fallido sigue bloqueando reemplazos.

El barrido selecciona pendientes por clave de ruta en páginas SQL de hasta 128,
filtra raíces dentro de SQL y conserva los límites de los lotes tempranos. Se prueba
un corpus aislado de 257 archivos, cobertura de todas las páginas y repetición sin
alterar versiones. No se interpreta esa prueba como latencia de la biblioteca real.

El supervisor despierta al próximo deadline de admisión, sin redondear cada demora
corta al intervalo de refresco. Pruebas con reloj controlado verifican plazo de
40 ms, ausencia de admisión anticipada y timer desarmado al vaciarse la cola.

WorkRecoveryCoordinator.RunFamily añade cursor durable separado por familia y
conserva el perfil real de cada binding. ExtractionRecoveryStore verifica identidad,
versión, disponibilidad y fuente antes de recuperar o reabrir trabajo. IndexAsync
lo invoca al finalizar el barrido aunque no haya parser pendiente: cubre el crash
entre cuerpo/FTS/manifiesto y el recibo del grafo. Contratos históricos no disponibles
se conservan sin convertirlos al extractor actual. Continúa pendiente el dispatcher
universal entre todos los dominios y el resto de cierres, incluida la aceptación
Windows posterior a implementación. Evidencia integrada:
/workspace/scout-integrated-maintenance-validation/report.json.


## Despacho compartido de texto, medios y extracción

CrossDomainDispatcher arbitra turnos ejecutables entre esos tres recorridos, por
archivo de grafo, con cola acotada, prioridad/aging, exclusión de fuente y equidad.
Un turno concede orden, no otra reserva: ClaimScheduled y BackendOrchestrator
siguen comprobando permisos/fences y recursos reales. Las consultas interactivas
y los metadatos del catálogo conservan sus carriles. La extracción puede solaparse
con un quantum del modelo cuando la política lo admite; dos quanta de inferencia
no se admiten juntos. Catálogo de descubrimiento y mantenimiento aún no participan
como ejecutores en esta cola: no se declara dispatcher universal terminado.

DispatchCandidates distingue elegibilidad para esperar turno de la admisión
agregada efectiva. Así una reserva viva de otro dominio no oculta al solicitante
ni le impide entrar en la cola. Texto usa NextForDispatch; Next conserva su contrato
anterior para lectores que requieren un snapshot inmediatamente admisible.

Una pausa textual cede el quantum y el lease en una frontera segura, sin inferencia
nueva, y conserva checkpoints. Los medios ceden en sus fronteras de página/pieza.
El texto y las consultas fijan la configuración de motor por operación; editar
preferencias no mezcla perfiles de los siguientes lotes. Antes de cachear nuevos
embeddings se comprueba el perfil de la sesión frente al de la pasada.

Pruebas: competencia real entre una extracción y turnos ocupados de otros dominios,
metadatos disponibles mientras esperan, cancelación sin liberar permisos ajenos,
reanudación, deadline/presupuesto uno, aging, duplicación de fuente, pausa y snapshot
de configuración. Evidencia conjunta: /workspace/scout-cross-domain-validation/report.json.
Instalación y aceptación Windows siguen pospuestas por indicación del usuario.


## Catálogo y mantenimiento en el despacho compartido

DomainWorkTurn incorpora descubrimiento de catálogo y fases de mantenimiento a
CrossDomainDispatcher. Orden precede a admisión física; ambos se liberan antes de
solicitar trabajo a otro dominio. IndexAsync rota el descubrimiento por cantidad de
entradas o tiempo entre entradas, enumera directorios de forma diferida y reconcilia
rutas ausentes en páginas/transacciones breves. Una raíz perdida durante la página
impide su confirmación. La continuación MFT cede entre raíces. El carril rápido de
metadatos y la admisión de consultas permanecen independientes del trabajo de fondo.

MaintenanceCoordinator libera captura antes de invocar scan y adquiere otro turno
para comprobación/confirmación. Su persistencia real usa snapshots de diario acotados
con indicador Truncated; la confirmación sigue usando el watermark durable y retiene
los eventos nuevos. Las APIs anteriores de snapshot completo siguen compatibles.
La equidad de fondo admite otro dominio que haya esperado cinco segundos tras una
racha, incluso si el índice manual tiene mayor prioridad. Las consultas interactivas
no pertenecen a esa cola de fondo.

Comprobaciones nuevas cubren catálogo y mantenimiento esperando la cola real,
metadatos/consulta disponibles, cancelación sin liberar turnos ajenos, outbox retenido,
composición bajo presupuesto uno, snapshots truncados, generaciones nuevas y borrado
paginado de 151 fuentes sintéticas desaparecidas conservando 106 supervivientes.
Evidencia: /workspace/scout-catalog-maintenance-validation/report.json, 20 pasos,
fuentes constantes durante ejecución. La cola de turnos es local al proceso; los
claims, cursores y confirmaciones siguen durables en sus almacenes respectivos.
No se declara terminado el PDF: faltan, entre otros, el hash recuperable extenso,
cierres restantes de separación/medios y las decisiones basadas en mediciones.
La aceptación directa Windows y la instalación siguen en etapas posteriores.


## Hash extenso reanudable y publicación recuperable

Capítulos 4 y 6, P13/P16. CheckpointSha256 conserva el SHA-256 estándar y la
serialización previa de ContentId; no introduce otro algoritmo ni migra perfiles.
ResumableFileHashStore guarda estados de bloques completos con checksum, offset,
revisión y generación. La confirmación usa CAS para impedir que dos lectores
sobrescriban un progreso más reciente. Una cancelación conserva el quantum anterior;
una revisión diferente reinicia el hash sin mezclar prefijos.

WindowsHashSource abre el objeto sin recall ni seguimiento del reparse final y
niega escritura/borrado durante el quantum. Solo reanuda cuando la identidad del
handle, ChangeTime y USN por archivo proporcionan la misma revisión. Si ese contrato
no está disponible, el resultado permanece sin verificar; Linux no lo emula.

EnsureContentAsync inicia como máximo un quantum para una fuente grande. La
continuación entra por CatalogCoordinator, su generación/cancelación y el despacho
Maintenance antes de la admisión física. La UI solo solicita un quantum desde su
timer existente; no necesita cargar el modelo. Cambiar carpetas cancela y drena el
lector anterior antes de sustituir la política. Las fuentes excluidas/inaccesibles
conservan el checkpoint y ceden la siguiente oportunidad a otra fuente.

Al completar local-user, la publicación usa la frontera CAS existente del catálogo
y un lookup completedOnly que no relee contenido ni inicia otro quantum si cambia
la revisión. El recibo durable de publicación conserva la obligación si el proceso
cae entre terminar el hash y confirmar el catálogo. Un recibo de otra revisión no
puede darla por satisfecha. El hash de prueba multimedia también continúa, pero un
hash acabado después no certifica retroactivamente salidas de una revisión previa:
la reutilización por movimiento permanece deshabilitada si falta su prueba ligada.

La suite Scout.Hash.Checks compara SHA-256 contra .NET y vectores NIST; cubre
reapertura, padding, lecturas cortas, cambio de revisión, corrupción, cancelación,
CAS competidor, acceso, rotación y crash entre hash/publicación. Dispone de contrato
nativo optativo --native-windows para identidad real, continuación, ContentId legado
y edición del mismo tamaño con mtime restaurado. Ese contrato no se ejecuta en la
nube Linux y requiere NTFS/USN disponible en la carpeta temporal de Windows.

La validación portable integrada de este bloque se registra en
/workspace/scout-resumable-hash-verified/report.json: 21/21 etapas, incluidas
44 comprobaciones de hash, 50 de catálogo y compilación cruzada de App/medios/
navegación/arranque. Fuente constante durante ejecución:
eabcd48a81fbd125a1b620551677fc465088268968635f9fa427140649009ede.
No equivale a aceptación
Windows ni a cierre total del PDF. Siguen pendientes los cierres de separación y
medios, las mediciones de calidad/dimensiones y la posterior aceptación conjunta.


## Procesamiento temporal de audio/video fuera de WPF

Capítulos 3, 4, 10 y 11; P06/P13/P21/P22/P23. MediaTimelineProcessor en Scout.Core
posee la captura de opciones, sesión ASR, lectura del checkpoint temporal, límites
de intervalo/unidades/payload, claves de caché, validación de perfil y vector,
transcripciones y publicación del intervalo. TimedMediaIndexing conecta producción:
la interfaz adapta NativeMediaReader y la sesión de inferencia, informa progreso
y solicita otra pasada cuando el resultado queda pendiente. Ya no decide SQL,
reutilización, fencing ni cobertura temporal.

El procesador se ejecuta dentro del turno Media y leases existentes; no adquiere
otro permiso de fondo. El enumerador del lector y la sesión ASR se drenan antes de
retornar o propagar un fallo. El progreso de la pasada queda acotado al menor de
MaxSeconds y 60 s y a 256 vectores de 256D; solo un payload de hasta 16 MiB se
mantiene por iteración. Los contratos válidos y claves previos se conservan. Una
configuración sin modelo ASR completo ya no anuncia un procesador ASR habilitado.

La cobertura examinada y la cobertura semántica no se confunden: el video muestreado
puede terminar su recorrido temporal conservando coverage=partial. El silencio
examinado puede confirmar un intervalo sin inventar vectores. Una duración distinta
para la misma revisión, un decoder fuera de presupuesto o una falsa cobertura
complete no avanzan el checkpoint. Un perfil/vector inválido no entra en caché.

TranscriptStore confirma cada ventana con su revisión antes de la publicación del
intervalo. Si después falla el modelo, el reintento reutiliza esa transcripción.
Un nuevo epoch reconstruye enlaces y texto de su revisión, conservando únicamente
inferencia de payload/perfil idénticos. Los checkpoints de caché, jobs, sidecar y
grafo conservan sus fronteras y recibos existentes; no se declara transacción global.

Scout.Timeline.Checks ejecuta 64 comprobaciones con adaptadores sintéticos y SQLite
real: continuación/reapertura, perfiles, cancelación, revisión/epoch, leases,
presupuestos, pausa, duración, silencio, ASR y recuperación. La prueba integrada
usa IndexStore, CatalogCoordinator, DerivedWorkSession y el despacho compartido con
un solo slot, demuestra metadatos disponibles durante inferencia y confirma recibos
del grafo después del sidecar. La validación conjunta se registra en
/workspace/scout-timeline-core-validation/report.json: 22/22 etapas aprobadas,
fuente constante e2a7a9a63af6b47672c8f3908cdaa9a64ab04bd525cc01d865cd07aad79b6b5b.
Incluye compilación cruzada de App, medios, navegación y arranque; CORE01Accepted=false.

El reader nativo, el worker y las GPU/ASR reales requieren aceptación Windows.
PDF visual/textual/OCR y la planificación de medios todavía conservan políticas
en MainWindow: este bloque no declara cerrada la separación multimedia ni el PDF.
Ranking, dimensiones y relevancia también conservan su aceptación pendiente.


## PDF semántico y OCR selectivo fuera de WPF

Capítulos 3, 4, 10 y 11; P06/P13/P21/P22/P23. PdfMediaProcessor en Scout.Core
posee los prerrequisitos de texto, orden de páginas, quantum de hasta cuatro,
selección/reutilización OCR, separación de canales, fragmentación, claves de caché,
validación de perfil/vector, fencing y publicación. PdfIndexing conecta el recorrido
real con adaptadores de render/inferencia y presentación; PdfSelectiveOcr solo
realiza el IPC validado con el worker. No hay otro turno/admisión anidado dentro del
turno Media existente.

El texto nativo permanece en pdf_text, la evidencia visual en pdf_visual y el texto
reconocido en pdf_ocr. El filtro OCR conserva offsets UTF-16, página y región, y
elimina líneas ya presentes en texto nativo. Agrupa palabras por línea para evitar
recorrer todas las evidencias repetidamente. Los resultados nuevos de OCR parcial,
no soportado o omitido no confirman la página. Los resultados históricos conservan
sus contratos/cachés: falta aceptar su cobertura real y la política de migración si
se detectan resultados incompletos previos.

Cada página se confirma de forma independiente. Cancelar en la segunda conserva
la primera; un lector vacío/fuera de secuencia o un prerrequisito que no confirma
progreso no puede cerrar cobertura ni girar indefinidamente. Un perfil/vector
incompatible o un lease perdido no publica caché nueva. OCR válido queda durable
para el reintento cuando después falla el modelo. Los IDs previos de payload e
inputs se preservan.

PublishPdfPage reemplaza enlaces derivados obsoletos cuando cambia el contrato
extractor y conserva los vectores exactos. Una variación del total con la misma
revisión/contrato se rechaza dentro de la transacción. No se conserva una mezcla
de páginas de contratos distintos bajo el nuevo checkpoint.

Scout.PdfProcessor.Checks añade 60 comprobaciones sobre SQLite real y adaptadores
sintéticos: continuación, cancelación, OCR mixto/duplicados/Unicode, regiones,
perfiles, límites, epochs, fencing, texto extenso y actualización de contratos.
Su integración usa catálogo, grafo y jobs reales bajo un slot y comprueba que la
admisión de metadatos queda disponible. La validación completa se registra en
/workspace/scout-pdf-core-validation/report.json: 23/23 etapas aprobadas,
fuente constante 6c202f77fbd97f917033e7b903cbbdcc5fabc7d2f75b02432b3be2b87eaaa05d.
Incluye compilación cruzada de App, medios, navegación y arranque; CORE01Accepted=false.

Quedan fuera de este bloque el dueño/dispatcher del batch de texto PDF, la
planificación multimedia y otros recorridos de imágenes/apps/comandos aún en WPF.
No se ejecutan render/OCR/modelo reales ni navegación visual en Linux; Windows,
recuperación conjunta, calidad/dimensiones y aceptación siguen pendientes.

## Estimación comunicada de integración previa a Windows

A petición del usuario se comunicó aproximadamente 75% como estimación de ingeniería,
no como métrica certificada ni cociente de tests. La base son los recorridos ya
conectados (coordinadores, scheduler/recuperación, identidad/hash, inferencia y medios)
y las brechas anteriores. Instalación y aceptación Windows no forman parte del
denominador de esa estimación. Las mediciones/calidad y las fronteras aún en WPF
sí siguen pendientes; ningún bloque individual ni suite aprobada acredita 100%.


## Dueño de extracción de texto PDF y continuación por alcance

Capítulos 3, 4, 10 y 11, P05/P06/P09/P10/P13/P21/P23. PdfTextCoordinator posee una
cola acotada de metadatos (16 solicitudes incluyendo la activa), un lector físico,
validación del batch, identidad/acceso antes y después de leer, prueba de fuente
fuera del commit, publicación atómica de páginas/FTS, retry y cierre con drenaje.
PdfTextProcessReader solo adapta el IPC nativo. MainWindow comunica progreso y
solicita operaciones; ya no decide cómo guardar un batch ni selecciona su documento.

La continuación de fondo entra por CatalogCoordinator y su generación de acceso.
Adquiere el turno Maintenance y admisión de extracción ANTES de encolar: no puede
ocupar la cabecera de texto PDF esperando un turno Media que ya posee otro caller.
El caller de PDF semántico usa su turno existente y nunca adquiere otro permiso.
Cambiar roots/exclusiones cancela y drena el lector anterior antes de aplicar la
política. El cierre de aplicación detiene nuevos trabajos y espera también esta
cola y los timers PDF registrados en BackendActivityScope.

El catálogo aporta candidatos por keyset (hasta 128 por página), con filtro de acceso
y un índice parcial PDF. PdfPageTextStore consulta estados solo de esos candidatos.
Un cursor persistido recorre documentos pendientes y da turno a un PDF parcial antes
de saltar a nuevas fuentes posteriores; el API histórico puede seguir prefiriendo
fuentes nuevas. Un crash conserva los checkpoints aunque el cursor ya haya avanzado;
el recorrido vuelve a ellos al completar su ciclo. Fuentes offline/excluidas no se
borran ni se abren. Se preserva la reubicación basada en pruebas existente antes de
reextraer un PDF renombrado. Esa reconciliación de moves aún requiere medir/acotar su
backlog global; no se presenta como un DAG universal ya cerrado.

La prueba nativa no se simula: las suites usan IPdfTextBatchReader sintético con
archivos/SQLite reales. Scout.PdfTextCoordinator.Checks contiene 43 comprobaciones
de FTS, reapertura, cola llena, cancelación, cierre con reader insensible al token,
revocación de scope con drenaje físico, fuente cambiada, retry sin contenido privado,
límites, cursor tras 128 documentos y ausencia de bloqueo entre fondo y caller Media.
La validación integrada se registra en
/workspace/scout-pdf-text-owner-verified/report.json: 24/24 etapas aprobadas,
fuente constante c7a75bf2f758237239f126e5803a500eacff42614150b852dac36c0d52a4744a.
Incluye compilación cruzada de App, medios, navegación y arranque; CORE01Accepted=false.

Siguen pendientes planificación multimedia/imágenes/apps/comandos y otras políticas
en WPF, DAG/recuperación conjunta restantes y calidad/dimensiones. Ejecución nativa,
NTFS/USN y aceptación visual/modelo siguen requiriendo Windows.

## Revisión preparatoria de instalación, actualización y mantenimiento

Lectura de fuentes, sin ejecutar instaladores, limpiar datos ni modificar esos
scripts. El usuario pidió continuar integración para después concretar esta etapa.
Ya existen installer/Scout.Core01.nsi, tools/Install-Core01.ps1 y
Uninstall-Core01.ps1: instalación por usuario en LocalAppData/Programs/Scout,
prerrequisito .NET Desktop Runtime 10, cierre de Scout, copia verificada por hash,
respaldo de archivos reemplazados en .rollback-core01 y manifiesto de archivos
propios para desinstalar. ScoutSettings conserva datos por defecto en LocalAppData/Scout,
y permite un perfil de datos explícito. Hay un auxiliar de backup SQLite que incluye
WAL confirmado y verifica snapshots antes del cierre residual solicitado.

No se encontró un actualizador automático completo en la aplicación. Antes de
entregarlo faltan decisiones y pruebas sobre origen/firma de paquetes, versión de
programa y esquema, staging y sustitución tras cierre, rollback consistente de
binarios/datos, retención de respaldos, archivos obsoletos identificados por manifiesto
y tratamiento explícito de configuraciones antiguas. Comprobar copias por SHA-256
no sustituye autenticar el origen de una actualización.

La futura limpieza deberá limitarse a temporales y archivos reemplazables con dueño
verificable, separados de modelos reutilizables, índices y preferencias. No se ha
borrado ninguno de estos datos ni se ha elegido aún el empaquetado final.


Comprobación preparatoria adicional: el --self-test original de Scout.Maintenance
pasó 6/6 comprobaciones administradas de respaldo (WAL confirmado, reserva de
escritores, preferencias, liberación y rechazo de SQLite inválido). Se ejecutaron
sus fuentes originales enlazadas en un proyecto temporal fuera del producto para
no requerir la copia de la DLL NTFS Windows, que esa rama no usa. Evidencia local:
/workspace/scout-maintenance-selftest.log. No se ejecutaron el probe NTFS ni el cierre
de procesos reales, no se modificó el auxiliar original y no se validó un instalador.


## Preparación y planificación multimedia en Core

Capítulos 3, 4, 6, 10 y 11, P05/P06/P10/P11/P12/P13/P17/P23.
MediaWorkPlanner ahora posee elegibilidad, ámbito documental, exclusión de vacíos,
rearme de retries históricos de dimensiones, reconciliación de recibos, preparación
del DAG y registro de rutas. NativeMediaIntegration resuelve artefactos/runtime,
construye la definición de pasada y presenta contadores; deja de enumerar el catálogo,
consultar todos los estados y decidir qué fuentes entran en el grafo.

MediaPlanDefinition captura opciones y contratos inmutables. Cada adaptador recibe
una copia; las entradas del grafo conservan los perfiles PDF/timeline previos.
IndexStore entrega metadatos por keyset de hasta 128 entradas, aplicando acceso y
ámbito antes de devolverlos. El planner cede el turno entre consultas y fuentes,
y comprueba la revisión antes y después de la reubicación. CurrentPaths consulta
solo las rutas solicitadas, sin reconstruir todos los estados del perfil. Ninguno
de estos recorridos lee cuerpos, renderiza o calcula embeddings durante planificación,
salvo la prueba explícita de contenido que pueda exigir una reubicación segura.

La nueva sobrecarga de DerivedMediaRelocation examina solo los candidatos de la
unidad, sin materializar MediaDocuments completo. La consulta conserva las barreras
globales de ambigüedad: otra ubicación disponible o historial competidor fuera de
la página también impide reutilizar. Sigue exigiendo la prueba completa de contenido;
un catálogo sintético no la sustituye. Los callers históricos conservan su API.

RegisterBatch captura y valida todas las rutas antes de habilitar alguna. Una
cancelación previa o conflicto no deja prefijos de handlers activos. El grafo puede
conservar planes preparatorios idempotentes que una siguiente pasada vuelve a
preparar. Las claves de rutas todavía se acumulan por fuente antes de la publicación
atómica: se acota la memoria de documentos/estados por página, no se promete memoria
constante del registro global del dispatcher.

Scout.MediaPlanning.Checks añade 34 comprobaciones con archivos/SQLite/grafo reales:
catálogo de 134 medios, scope, opciones copiadas, recibos tras crash de publicación,
vacíos, retries, conservación de vectores y checkpoints, rutas/cancelación, consulta
y metadatos disponibles, dueño sin preparaciones superpuestas y ambigüedad de moves.
La parte SQL de moves usa relaciones sintéticas y no acredita identidad NTFS real.
Evidencia conjunta: /workspace/scout-media-planner-validation/report.json,
25/25 etapas aprobadas, fuentes constantes 5e5bc2b50925c9dd8ef7ec57276ab5d59c2974065a8c83531e979727904e0e22.
Incluye compilación cruzada de App, medios, navegación y arranque; CORE01Accepted=false.

Quedan por trasladar el ciclo de ejecución/reintentos de imágenes y la política
restante de la pasada desde WPF, además de apps/comandos. Persisten el cierre de
DAG/recuperación global, cobertura/legados y evaluación de calidad/dimensiones.
Los otros callers históricos de reubicación también requieren su revisión de coste.
No se amplía instalación ni se implementan actualizaciones; Windows sigue pendiente.


## Ejecución de imágenes y ciclo común de unidades multimedia en Core

Capítulos 3, 4, 6, 10 y 11; P06/P08/P10/P13/P16/P21/P22/P23.
ImageMediaProcessor posee el quantum de una imagen, payload de hasta 16 MiB, clave
SHA-256/perfil previa, validación de vector 256D, caché protegida por job, cobertura,
prueba de fuente y publicación. MultimodalStore.Publish acepta opcionalmente la
prueba preparada y la confirma dentro de la misma transacción que metadatos/unidades.
La preparación del hash queda fuera del lock del checkpoint y de la transacción.
Sin prueba disponible no se inventa reutilización por movimiento. El contrato de
imagen muestreada conserva coverage=partial cuando solo se representa un frame.

MediaUnitExecutor en Core posee verificación inicial, enrutamiento Image/Pdf/Timeline,
claim del job, heartbeat independiente, DerivedWorkSession, recibos, cursor y política
de yield/retry. La ventana adapta lectores/modelo, presenta progreso y aplica los
contadores del resultado tipado. La pausa puede ceder antes de crear un job; un
caller cancelado propaga cancelación conservando avance; el límite de recursos se
propaga al supervisor; un timeout o fallo ordinario aísla el archivo y aplica retry
30 minutos. Una fuente modificada queda Changed. Un runtime que devuelve complete
sin salida materializada queda Failed, sin recibo falso de publicación.

El turno del dispatcher sigue siendo propiedad del caller. El lector/callback y los
heartbeats se drenan antes de retornar, y no se adquiere otro turno de fondo.
El heartbeat del job mantiene su vigencia durante trabajo lento y supervisa fallos
en fronteras seguras; los commits siguen comprobando fences. El heartbeat del grafo
conserva su cancelación y drenaje existentes. No se alteran perfiles, dimensiones,
payload IDs ni el modo nativo sin Python de producción.

Scout.MediaExecution.Checks añade 61 comprobaciones con SQLite/archivos/grafo reales
y adaptadores de decoder/modelo sintéticos: caché y eviction, perfiles, vectores,
lectores malformados, cobertura, cancelación, sustitución de fuente, fence, rollback,
pérdida de sidecar, rutas PDF/timeline, pausa, recursos, timeout, retry y caller que
no atiende cancelación hasta retornar físicamente. Un reloj controlado demuestra
renovación pasada la expiración inicial y drenaje de ambos timers. Scout.Proof.Checks
amplía a 15 sus comprobaciones con prueba/imagen atómicas, rollback y rechazo de epoch.
Evidencia conjunta: /workspace/scout-media-execution-validation/report.json,
26/26 etapas aprobadas, fuentes constantes 0ef94909e717c2b13e1aa05da6da21c94cb5a75dcea344c189871621d35274af.
Incluye compilación cruzada de App, medios, navegación y arranque; CORE01Accepted=false.

Persisten la política global de selección/pasadas y batch automático, apps/comandos,
recuperación/invalidez completa entre almacenes y mediciones de calidad/dimensiones.
El ciclo textual aún usa su propietario previo de heartbeat; no se declara separación
WPF total por este bloque. Los decoder/modelo/NTFS reales y aceptación visual requieren
Windows. Instalación y actualizaciones siguen pospuestas/conceptuales.

## Despertar automático, reposo semántico y espera de reintentos

Capítulos 3, 4 y 11; fases A/B. AutomaticWorkPolicy en Core posee las solicitudes
coalescidas de una pasada, exclusión de pasadas, separación Idle/Scheduled/Running/
WaitingRetry, plazo de reintento y backoff para colas que no pueden reclamar trabajo.
No mantiene modelos, leases, turnos ni tareas propias durante la espera. La app
conserva sus barreras de consulta/pausa/cambio de catálogo/perfil/cierre y usa la
política antes de arrancar planificación. Una solicitud nueva puede adelantar una
espera; las solicitudes concurrentes durante una pasada dejan una sola continuación.
Se conserva el mínimo existente de diez segundos entre inicios automáticos.

Una cola sin candidato ejecutable deja de solicitar una pasada inmediata cada diez
segundos: espera 30/60/120/240/300 segundos, con límite de cinco minutos. Los fallos
aislados de archivo y la preparación multimedia fallida programan un nuevo intento
a treinta minutos. Los almacenes siguen verificando sus plazos durables: esta política
es una alarma en memoria, no sustituye la elegibilidad ni promete conocer el plazo
mínimo exacto de todos los almacenes. El arranque sigue recuperando desde SQLite.

Las unidades parciales PDF/timeline/imagen ya no solicitan pasadas futuras por sí
solas: la pasada procesa el siguiente quantum o programa continuación al alcanzar
su límite de 16 unidades automáticas. Así, terminar dentro de la misma pasada no
deja obligatoriamente otra revisión vacía. Las fuentes aplazadas conservan señal
para volver a evaluar disponibilidad, sin confundirse con salida confirmada.

CatalogWorkChanges separa la señal de cambios del mero final de un barrido. El
caller real IndexNow no solicita inferencia por empezar o terminar una comprobación
sin cambios; sí al publicar nuevos/cambios, extracción de contenido pendiente o
cambio de cantidad que requiere reconciliar eliminaciones. La extracción puede
avanzar con Updated=0 y conserva explícitamente su señal. Los diagnósticos muestran
la hora de un reintento pendiente y el resumen distingue reposo de espera.

Scout.Scheduling.Checks añade escenarios de reloj controlado: 24 horas sin trabajo
no arrancan pasadas, bloqueo por consulta/pausa conserva la señal, solicitudes
concurrentes se agrupan, fallo espera su plazo, cambio nuevo adelanta el plazo,
backoff progresivo/acotado, stop, cambios del catálogo y recuperación con SQLite,
dispatcher y checkpoint reales. Son escenarios sintéticos, no medición del consumo
de una laptop ni ejecución de WPF. La evidencia conjunta se registra tras validar.

Límites pendientes: el bucle completo de selección y los adaptadores aún tienen
propiedad en WPF; no se declara supervisor global terminado. Permanecen las
comprobaciones periódicas del catálogo cada cinco minutos y los sondeos de fondo
PDF/hash/MFT; este bloque reduce replanificación semántica, no acredita reposo
físico de todo Scout. Quedan revisar sus costes/cadencias, recuperación/invalidez
entre almacenes, apps/comandos y calidad. Windows debe medir CPU/disco/GPU en reposo,
reactivación, consultas y suspensión. Instalación y actualizaciones sin ampliar.

Evidencia conjunta del bloque: /workspace/scout-idle-policy-validation/report.json,
26/26 etapas aprobadas; Scout.Scheduling.Checks 126 comprobaciones (28 nuevas).
Fuentes constantes durante la validación:
092469deccb601d57c417929215137eaada8454f2d198f2a2cf9f41abf9b9273.
Compilación cruzada App sin warnings/errores y proyectos multimedia/navegación/
arranque aprobados. PortableChecksPassed=true, CORE01Accepted=false.

## Depuración del mantenimiento en reposo y retención de cachés

Capítulos 3, 4, 7, 9 y 11; fases A/B. La revisión identificó tres callers que
intentaban continuar PDF/hash/MFT cada segundo, cobertura PDF agregada repetida y
la reubicación histórica global antes de cada selección de texto PDF. También
identificó un presupuesto de snapshot de 384 MiB por SemanticStore: la aplicación
podía retener otro snapshot por perfil histórico, y su barrido de inactividad solo
liberaba el principal. Es presupuesto potencial; no prueba asignación permanente.

MaintenancePollPolicy en Core admite una operación por instancia, sin tarea/timer
propios en reposo. Tras resultados sin avance espera 2/4/8/16/32/60 segundos; el
máximo es un minuto. Con avance mantiene la siguiente unidad disponible para el
tick existente. Fallos esperan treinta segundos. Cancelación del caller se propaga,
no cuenta como fallo y no libera active hasta que el callback retorna físicamente.
Wake invalida la espera; una señal recibida durante un callback antiguo no puede
ser sobrescrita por su resultado vacío. Cada dominio tiene estado independiente.
Los callers siguen dentro de BackendActivityScope y CatalogCoordinator; no se
introduce otra reserva física ni se altera su drenaje de generaciones al cierre.

Los callers reales ContentHashMaintenance, MftContinuation y PdfIndexing usan esa
política. Una solicitud semántica nueva y una configuración de carpetas aplicada
reactivan también los sondeos. El resumen PDF solo se recalcula tras un sondeo
realmente admitido, o tras extracción explícita. Los errores anteriores se conservan
cuando el tick se omite. Diagnóstico expone actividad, intentos, vacíos, fallos y
hora de próxima revisión. El timer WPF sigue despertando; se reduce el trabajo que
alcanza SQLite/coordinadores, sin declarar ausencia de todos los ticks del proceso.

PdfTextCoordinator ahora aplica reubicación con la página actual de hasta 128
candidatos, usando MediaMovesForCandidates y sus barreras de ambigüedad global y
prueba de fuente. Ya no carga todas las MediaDocuments/SemanticMoves por ese caller.
PdfTextBatchResult.MoreCandidates indica un prefijo completo de 128: el backend
conserva avance de selección y no duerme indebidamente antes de un PDF posterior.
La selección/cursor siguen durables; no se redefine idle como documento publicado.
Otros callers de reubicación histórica aún requieren revisión.

La aplicación crea su store activo con presupuesto explícito de snapshot de 64 MiB;
los perfiles históricos se abren de solo lectura con presupuesto cero, usando el
recorrido existente de SQLite en streaming. Se hace pública la combinación de
presupuesto y solo lectura del constructor, sin migrar datos ni cambiar perfiles,
dimensiones o puntuaciones. La API general mantiene su predeterminado histórico
de 384 MiB: este bloque cambia el presupuesto del recorrido real de la aplicación.
A los cinco minutos de inactividad también se liberan referencias a stores/cachés
históricos y vectores de consultas. El presupuesto del snapshot no limita la RAM
total, pesos del modelo, SQLite, heap administrado o VRAM, ni obliga al SO a reducir
inmediatamente el working set. Latencia con bibliotecas grandes queda por medir.

Limpieza comprobada: se retiran NativeMediaPass.Priority y WorkProfile y dos imports
que quedaron sin consumidores después de trasladar la ejecución a Core. No se
eliminan módulos de compatibilidad/reference ni archivos personales por inferencia.

Pruebas nuevas: Maintenance.Checks +16 escenarios de sondeo/reposo/fallo/concurrencia/
reactivación/cancelación física; PdfTextCoordinator.Checks +1 para el prefijo de 128;
Retrieval.Checks +3 equivalencias de presupuesto de escritorio y streaming histórico;
Orchestration.Checks +2 para 24 horas simuladas sin callbacks y cero reservas tras
liberación. El código del orquestador ya desarmaba su timer sin cola: se verifica,
no se presenta como una corrección nueva. Evidencia conjunta se añade al finalizar.

Persisten revisión completa del ciclo global WPF, journal/USN cada 300 ms, barrido
cada cinco minutos, resúmenes y otros costes de UI, coherencia entre almacenes y
calidad. No se acredita límite de RAM total ni consumo físico de reposo sin Windows.
La instalación no sustituye aceptación: faltan medir latencia/recursos y uso real
allí antes de declarar CORE01 terminado. Instalación/actualizador sin ampliar.

Hallazgo adicional para el siguiente bloque de ciclo de vida del grafo: cada
constructor DurableWorkGraph registra un GUID en work_owner y no hay purga de filas
sin nodos running. La frecuencia reducida de sondeo disminuye creaciones, pero no
resuelve esa acumulación de metadatos a largo plazo. Revisar registro perezoso al
claim y retirada acotada/transaccional, conservando la prueba PID+inicio y los leases
vivos de otros owners; no borrar por intuición una fila que un owner vivo necesite
para su siguiente claim. No se declara corregido por las pruebas de reposo.

Evidencia conjunta: /workspace/scout-maintenance-idle-validation/report.json,
26/26 etapas aprobadas; Maintenance.Checks 60, Orchestration.Checks 42,
PdfTextCoordinator.Checks 44 y Retrieval.Checks 62. Fuentes constantes durante
la validación: 92bbaa0d1a55c4a77b04fc94f9b59a963073d6bee6b057c4f18a4fc4be9a9e58.
App sin warnings/errores; compilaciones cruzadas multimedia/navegación/arranque
aprobadas. PortableChecksPassed=true; CORE01Accepted=false. No ejecuta Windows,
modelo GGUF/GPU ni mide RAM física del producto terminado.

## Ciclo de propietarios del grafo y recuperación de recibos de jobs

Capítulos 3, 4, 6 y 11; fases A/B. Se corrige el hallazgo de acumulación de
work_owner: abrir/observar/planificar un DurableWorkGraph ya no registra propietario.
ClaimCore, compartido por Claim/ClaimNext/ClaimScheduled, inserta PID+inicio solo
tras conseguir el nodo, dentro de la misma transacción del lease. La identidad del
proceso se obtiene perezosamente y se conserva; el GUID sigue siendo por instancia.
Complete/Yield/confirmación obsoleta retiran únicamente su owner cuando ya no hay
otro nodo running que lo referencie. Una instancia puede volver a reclamar después:
la inserción en cada claim evita perder la prueba de proceso por una purga anterior.

El constructor y los claims exitosos purgan hasta 128 registros históricos sin
nodos running. No se considera suficiente que un lease esté vencido para eliminar
su identidad: todo running conserva la fila hasta que se libera o reemplaza. El
índice work_node(owner,state) acota las comprobaciones por propietario. SQLite
serializa purga y claims; no hay intervalo entre lease confirmado y registro de
proceso. Se preservan recuperación PID+inicio, fences, checkpoints, nodos, contratos,
outbox y salidas. No se vacían índices ni originales. No se reduce el tamaño físico
del archivo SQLite con VACUUM ni se promete retirada global de historia del DAG.

SemanticJobStore.ReconcilePublished repara un job existente a partir de un predicado
que verifica revisión/acceso y salida materializada del perfil exacto. Rechaza jobs
running con lease vigente, perfiles/epochs diferentes, ausencia de salida y estados
no recuperables. No crea trabajo si falta la fila. La comprobación se repite antes y
después de modificar la cola, dentro de su transacción; pérdida de salida/cancelación
revierte job y etapas. Confirmar salida existente limpia error/retry/owner/token,
conserva checkpoint/attempts y no inventa fragmentos calculados. Sigue siendo una
reconciliación reproducible entre almacenes, no una transacción distribuida.

Conexiones reales: MediaWorkPlanner y fast path de MediaUnitExecutor reconcilian
jobs cuando el sidecar ya está vigente, además del recibo existente del grafo.
SemanticDocumentProcessor hace lo mismo en su fast path y en el barrido acotado
TextRecoveryStore; SemanticSearch le pasa el SemanticJobStore activo. Un job vivo
se conserva aunque una salida ya sea consultable. Si se pierde el sidecar, el
recorrido existente reabre materialización y conserva caché; un recibo de cola
nunca sustituye esa salida. Los cambios no crean sesiones de modelo ni turnos extra.

Pruebas añadidas: Scheduling.Checks +16 sobre apertura repetida sin propietarios,
claims fallidos, múltiples leases por owner, retirada/reuso, expiración y reemplazo,
protección de fences, limpieza histórica acotada, PID reutilizado y 16 propietarios
concurrentes. Recovery.Checks +15 sobre estados/rollback/cancelación/perfiles/epoch,
pausa, plazo de retry, token vivo/vencido, progreso no inventado y reapertura de la
base real. Documents.Checks +2 para ambos callers de texto; MediaExecution.Checks
+3 para salida publicada/job retrasado y propietario vivo; MediaPlanning.Checks +1
para recuperación durante selección sin inferencia. Total: 37 nuevas comprobaciones.
La evidencia de conjunto se registra tras finalizar la validación.

Límites: no se declara cerrada toda recuperación/invalidez entre almacenes; siguen
pendientes el título en vectores PDF al renombrar, ASR/reubicación, OCR histórico,
otros callers de reubicación global, política global aún en WPF y calidad. Los
barridos de recuperación de procesos al abrir el grafo y retención de la historia
del DAG requieren revisión adicional de coste. PID+inicio se comprueba aquí mediante
procesos/SQLite sintéticos locales; NTFS/USN, suspensión, cierres reales de la app,
latencia y consumo de memoria físico quedan para aceptación en Windows. No se
amplía instalador ni se implementa actualizador.

Evidencia conjunta: /workspace/scout-owner-recovery-validation/report.json,
26/26 etapas aprobadas. Scheduling.Checks 142, Recovery.Checks 56,
Documents.Checks 49, MediaExecution.Checks 64 y MediaPlanning.Checks 35.
Fuentes constantes durante validación:
df969b47f1df54b4cb3050adbd370a9faff215c433a96350d635b563da4ea15a.
App sin warnings/errores y compilaciones multimedia/navegación/arranque aprobadas.
PortableChecksPassed=true, CORE01Accepted=false. Sin ejecución Windows/GGUF/GPU.

## Invalidación selectiva al renombrar PDF y reubicación de transcripciones

Capítulos 4, 6, 7, 10 y 11; fases A/B. Se corrige el pendiente de título PDF:
DerivedMediaRelocation compara el título almacenado con el nuevo dentro de su
transacción de movimiento. Si cambia, retira los enlaces pdf_text/pdf_ocr y reinicia
pdf_progress.completed=0; conserva total, contrato, páginas nativas/OCR, caché de
entradas exactas y enlaces visuales. La cobertura queda partial. Una mudanza que
conserva exactamente el título mantiene la cobertura semántica. Un replay no toca
el destino existente. Cancelación/pérdida de revisión revierte movimiento e
invalidación juntos. El procesador ya usa la clave que incluye título: al continuar,
reutiliza imagen/OCR pero calcula únicamente los nuevos inputs textuales ausentes.
No se prometen cero nuevas inferencias si cambió el título.

TranscriptStore ahora guarda PreparedSourceProof y derived_revision atómicamente
con la ventana ASR/FTS. MediaTimelineProcessor prepara la prueba del sidecar antes
de procesar el quantum y la comparte con las publicaciones de transcripción y de
línea temporal, sin hash bajo la transacción. Un fallo de inferencia posterior no
pierde la prueba/transcripción ya confirmadas. Prueba ausente sigue siendo fallback:
no se certifican retrospectivamente transcripciones antiguas.

Ambos callers públicos de DerivedMediaRelocation incluyen transcripts.sqlite junto
al sidecar, la misma ubicación que usa la aplicación. La reubicación de ventanas
requiere su propia prueba de publicación + hash completo de la fuente destino y
la validación existente de identidad/revisión/no ambigüedad del catálogo. Solo
mueve la firma anterior exacta vinculada a la prueba; actualiza ruta/epoch, conserva
perfil, texto, rowid y tiempos. El FTS conserva sus rowids y devuelve metadatos del
destino mediante el filtro de elegibilidad. No fusiona con filas destino existentes.
Cada base confirma por separado: un replay puede completar la transcripción tras
una interrupción sin requerir que el sidecar siga en la ruta anterior.

Si no puede mover transcripciones y el sidecar sí demuestra el mismo contenido,
la línea temporal con ASR se rebobina a cero y queda partial, conservando vectores
nativos. El lector vuelve a comprobar ventanas, reutiliza transcripciones destino
que ya coincidan y calcula las que falten. ASR-off conserva su cobertura. Un replay
tras mover primero las transcripciones puede hacer una revisión conservadora extra,
pero no necesita retranscribir las ventanas ya vigentes. PublishTimeline reemplaza
los enlaces del intervalo examinado antes de insertar: el rebobinado no duplica
locators ni obliga a tirar la caché/raw vectors previos. No hay una transacción
única entre catálogo/PDF/sidecar/transcripciones.

Pruebas: Proof.Checks añade 23 escenarios de persistencia con puerta de prueba de
contenido sintética: rename frente a mudanza, enlaces selectivos, reconstrucción,
rollback, replay, perfiles/firma histórica, FTS temporal, conflicto de destino,
transcripción sin prueba y rebobinado ASR sin duplicados. Los tests llaman por
reflexión a las fronteras SQL privadas posteriores a la verificación: no relajan
las puertas públicas ni acreditan hashes/NTFS reales. PdfProcessor.Checks añade 4
pruebas que recorren el procesador real tras ese movimiento sintético, con caché
visual eliminada: solo entran textos con título nuevo, y no se invocan visual/OCR.
Timeline.Checks añade una comprobación de prueba ASR confirmada por el procesador
real incluso si falla la inferencia después. Nuevas comprobaciones: 28.
La evidencia conjunta se registra al finalizar la validación.

Este bloque sustituye los pendientes anteriores de título PDF y conexión de ASR
al movimiento probado para publicaciones nuevas. Siguen pendientes la aceptación
de movimientos reales en Windows, casos históricos sin prueba (revisión
conservadora), OCR legado sin cobertura explícita, coste de callers de reubicación
global, selección global aún en WPF y evaluación de calidad/recursos. No se eliminan
originales, preferencias ni índices personales y no se amplía instalación/updater.

La corrección ASR se aplica al movimiento que estos callers realizan o completan.
Una biblioteca histórica cuyo sidecar ya fue reubicado por una versión anterior y
quedó current sin sus transcripciones necesita auditoría/marca durable propia: no
se reinicia indiscriminadamente cada destino ya existente en cada pasada. Ese caso
histórico no se considera reparado automáticamente por este bloque.

Evidencia conjunta: /workspace/scout-move-invalidation-validation/report.json,
26/26 etapas aprobadas; Proof.Checks 38, PdfProcessor.Checks 64 y Timeline.Checks 65.
Fuentes constantes durante validación:
6582fe4a7815be4cc199f6794cf8c6c8643e8de34c1b658eca7649a38d2c3dde.
App sin warnings/errores; compilaciones multimedia/navegación/arranque aprobadas.
PortableChecksPassed=true, CORE01Accepted=false. Sin ejecución Windows/GGUF/GPU.

## Conservación de resultados PDF cuando el OCR es parcial

Capítulos 3, 4, 8, 10.1 y 11; fases A/B. La auditoría de equivalencia con el ZIP
identificó una restricción del nuevo procesador: rechazar OCR Partial antes de
publicar la página también bloqueaba sus canales visual/nativo y las siguientes
páginas. Se corrige esa disponibilidad sin convertir OCR incompleto en completo.

MultimodalStore incorpora pdf_ocr_pending por ruta/página, revisión/epoch, perfil,
contrato, motivo y próxima fecha de intento. PublishPdfPage confirma enlaces,
frontera de páginas examinadas y ese pendiente en una transacción bajo el fence
existente. Puede revisar una página pendiente ya examinada sin reducir la frontera
ni duplicar sus enlaces. CurrentPaths/IsCurrent excluyen documentos con OCR pendiente
vigente; Search mantiene disponibles los enlaces ya publicados y sus localizadores.
PdfState informa documentos pendientes aunque todas las páginas estén examinadas.
La marca se mueve junto al sidecar y actualiza epoch en movimiento probado; también
forma parte de la retención explícita de derivados. No se ejecuta limpieza personal.

PdfMediaProcessor continúa a las siguientes páginas después de OCR Partial,
Unsupported o Skipped. Partial conserva su texto/evidencia validada; falta de OCR
no impide publicar los canales visual y nativo. IO/timeout/no disponibilidad del
adaptador dejan un pendiente; contratos inválidos y cancelación real del caller
siguen rechazándose. Nunca se usan como OCR datos de un perfil inválido. Al terminar
la exploración se programan reintentos por página a treinta minutos, sin marcar el
job ni el grafo completos. El scheduler conserva el plazo del job, por lo que no
reabre decoder/modelo continuamente. Una vez vencido, el quantum de reparación lee
una sola página pendiente y reutiliza visual/native/text caches que sigan vigentes.
Otros pendientes mantienen su propio plazo y cobertura.

La finalización del job se confirma únicamente tras verificar la materialización
completa, sin pendientes. El commit de página y el recibo del job siguen siendo dos
fronteras recuperables, no una transacción distribuida. Cancelar después de una
página conserva su salida y su reintento durable; una revisión perdida dentro de
la publicación revierte ambos junto con los vectores.

PdfPageOcr guarda cobertura y motivo explícitos. La migración agrega columnas
nullable: un OCR histórico sin marca no se certifica retrospectivamente. Si ese
OCR entra de nuevo en procesamiento se verifica otra vez; sus palabras ya guardadas
siguen disponibles. El adaptador Windows conserva validación de nonce/protocolo/
revisión/perfil y deja al procesador clasificar Unsupported/Skipped. La UI de la
pasada indica páginas disponibles con OCR pendiente cuando terminó la exploración.
No cambian modelo, dimensión, contrato de entradas de texto ni claves de caché.

Pruebas del procesador amplían a 83 comprobaciones y sustituyen las aserciones que
exigían bloquear toda la página: publicación independiente, continuidad página 2,
búsqueda léxica/semántica parcial, deadlines, reparación de una página sin nueva
inferencia visual, reemplazo sin duplicados, OCR timeout, contratos inválidos,
cancelación/reapertura, rollback conjunto y caché histórica sin marca. Proof.Checks
amplía a 40 con movimiento del pendiente/epoch y ausencia de recibo falso en destino.
Adaptadores de lector/OCR/modelo siguen sintéticos; se conserva la barrera nativa.
La evidencia conjunta se añade al finalizar.

Límites: no se auditan automáticamente todos los OCR históricos ya marcados como
current por versiones previas; esa revisión requiere política explícita. Siguen
pendientes las mediciones de OCR/decoder/GGUF, las pantallas/latencia bajo carga y
la aceptación Windows. No se declara completa la separación WPF ni toda la
recuperación entre almacenes. Instalación y actualizaciones continúan pospuestas.

Corrección de trazabilidad de la auditoría previa: Scout.App.csproj ya excluía
Python/FP32 de su compilación predeterminada en el ZIP original. No es una retirada
introducida por estos bloques; las fuentes y opción de referencia se conservan.

Evidencia conjunta: /workspace/scout-partial-ocr-validation/report.json,
26/26 etapas aprobadas; PdfProcessor.Checks 83 y Proof.Checks 40.
Fuentes constantes durante validación:
737e838b04e30fc6ce90bb82917706d1ab648de69d6068648093178c1ecec653.
App sin warnings/errores; compilaciones multimedia/navegación/arranque aprobadas.
PortableChecksPassed=true, CORE01Accepted=false. No ejecuta aceptación Windows.

## Selección de pasadas en el núcleo

Capítulos 3, 4 y 11; fases A/B. WorkPassCoordinator posee ahora el bucle real de
selección sobre DurableWorkDispatcher: próxima fuente ejecutable, turno único de
CrossDomainDispatcher, interpretación del resultado tipado, rotación de quanta,
retiro por pasada, sustitución por un digest nuevo, continuaciones y wakeups de
retry/reposo. No duplica el presupuesto físico, el lease de etapas ni los commits
que siguen perteneciendo a SemanticDocumentProcessor y MediaUnitExecutor.

MainWindow.SemanticSearch conecta la pasada al coordinador mediante ExecuteUnit y
WorkPassHost: adapta lectura/modelos/progreso y traduce los resultados de los dos
procesadores. Ya no implementa el while de selección, ni Yield/Defer del dispatcher,
ni el conjunto de fuentes parciales, ni el límite global o su siguiente wakeup.
El texto con digest distinto devuelve Replaced; el núcleo registra la nueva fuente
y retira la anterior de esta pasada. El informe de pendientes textuales también
proviene del estado del coordinador. Los fallos esperados por archivo se traducen
a Failed; cancelación del caller y límites de recursos se propagan al supervisor.

La configuración automática conserva 16 selecciones compartidas de texto/medios y
añade una frontera de treinta segundos monotónicos. Se comprueba entre unidades,
después de esperas y antes de ejecutar; no interrumpe una publicación nativa ni
libera un turno antes del retorno físico. Una unidad lenta puede superar treinta
segundos. Es tiempo del ciclo de ejecución, no límite total de preparación/arranque.
Las replanificaciones también consumen selecciones para evitar loops por cambios
continuos de digest. La pasada manual conserva ejecución hasta drenar, con pausa y
cancelación cooperativas. Esto no reproduce literalmente el ZIP: aquel limitaba
la subpasada multimedia a ocho unidades/treinta segundos; ahora existe un límite
compartido que incluye texto. Latencia real bajo carga queda por medir en Windows.

La ventana captura alcance, modo económico/automático y copia de opciones de medios
antes de los awaits de preparación; texto y multimedia usan esa misma captura.
Cambios posteriores de preferencias aplican a la próxima pasada. Perfil/modelo
siguen fijados por SemanticEngineContext y los contratos existentes. Los presupuestos
vivos del ResourceGovernor sí pueden variar durante la pasada. No hay migración de
perfiles, dimensiones, índices ni modelos.

WorkPassHost.Wait adapta consultas/pausa/suspensión; el núcleo espera fuera del turno.
Si la elegibilidad cambia mientras esperaba en la cola entre dominios, CanExecute
hace que suelte el turno antes de volver a esperar, sin abrir un lease. Cada callback
debe drenar su trabajo físico antes de retornar. Una cancelación durante un callback
que tarda en atenderla mantiene el turno hasta su retorno. Se rechazan dos RunAsync
simultáneos sobre la misma instancia; una instancia puede reusarse tras finalizar o
cancelarse. Un dispatcher de otra base se rechaza al construir el coordinador.

Scheduling.Checks añade 21 escenarios y alcanza 163 comprobaciones: reposo vacío,
cuota y continuación/drain, límite monotónico sin corte de publicación, cola con
retry durable, archivo fallido e independiente, progreso parcial alternado con
media y flag Continuing, replanificación acotada, exclusión de pasadas, callback
lento/cancelación física, reanudación, límites inválidos y pausa recibida en cola.
La prueba de consulta usa BackendOrchestrator real entre unidades: la consulta se
admite, el fondo espera sin turno y luego continúa con reservas devueltas. Grafo,
SQLite, claims, checkpoints y turnos son reales; modelos/decoder siguen sintéticos.
La evidencia conjunta se añade al finalizar la validación.

Este bloque cierra el traslado de ese bucle de selección, no todo el supervisor:
preparación textual, resolución de artefactos, lifecycle de aplicación y adaptadores
de actividad/presentación siguen teniendo código WPF; apps/comandos también. No se
ha convertido todo catálogo/mantenimiento en handlers de este bucle; mantienen sus
coordinadores y el mismo arbitraje entre dominios. Persisten recuperación histórica,
validación de calidad y aceptación de recursos/Windows. Instalación/updater pospuestos.

Evidencia conjunta: /workspace/scout-global-pass-validation/report.json,
26/26 etapas aprobadas; Scheduling.Checks 163, con 21 comprobaciones nuevas.
Fuentes constantes durante validación:
26bcf82006b9762c5ff391981bbd81c78882cd3b562c3d25a1b5a7d7fb423148.
App sin warnings/errores; compilaciones multimedia/navegación/arranque aprobadas.
PortableChecksPassed=true, CORE01Accepted=false. Sin ejecución Windows/GGUF/GPU.

## Cierre del tramo de preparación/ejecución textual y selección del launcher fuera de WPF

Capítulos 1, 3–7, 9 y 11; fases A/B. SemanticDocumentProcessor, SemanticBatchEncoder,
SemanticBatchPipeline, SemanticJobSession y SemanticResourceSession se trasladan de
Scout.App a Scout.Core. Cambian namespace/visibilidad para el consumidor App; no se
suprimen esas funciones ni se alteran perfiles, entradas, dimensiones, identidades
persistidas o algoritmos de lote/checkpoint. Se retiran los links de fuentes App en
los proyectos de pruebas: ahora consumen la biblioteca real del núcleo. Pipeline.Checks,
que antes compilaba un archivo aislado de App, recibe ProjectReference y using Core.

TextWorkPlanner es el propietario productivo de recuperación textual, reubicación,
reconciliación, alcance/elegibilidad, preparación de jobs y publicación atómica de
rutas. IndexStore.TextPlanningPage aplica acceso y ámbito antes de exponer hasta
128 metadatos por mensaje; la preparación mantiene un cuerpo por vez y cede turnos
entre páginas. Cancelación deja planes/checkpoints recuperables sin registrar un
prefijo de handlers. Conflictos de ruta se rechazan antes de publicar el lote. Las
consultas CurrentPaths/PendingCount se filtran en SQL por las rutas de esa página,
con NOCASE para conservar la comparación previa. El registro de IDs de rutas sigue
O(n), y las rutinas históricas de reubicación/reconciliación todavía usan metadatos
globales: no se afirma memoria constante de toda la preparación.

TextUnitExecutor posee lectura de revisión, observación de cuerpo, validación del
digest, Replaced y clasificación de fallo por fuente; transmite cancelación real,
cambios de fuente y presión de recursos según su contrato. MainWindow solo adapta
inferencia/lectores, métricas y presentación del resultado tipado. IndexActivityGate
posee la espera cooperativa, prioridad de consultas/debounce/gracia de tecleo y la
clasificación exclusiva active/waiting/paused/suspended a partir de una captura.
La ventana captura eventos/controles y presenta estado; no implementa ese while.
La sesión de métricas y su drenaje de timer ahora pertenecen también a Core.

LauncherSelection posee selección/orden de favoritos y sugerencias, puntuaciones,
bonificaciones, límites de apps, disponibilidad/orden de comandos y anotación del
modo elegido. Conserva expresamente el alias pwsh, favoritos con alias exacto antes
de prefijo, límites 7/10/60 y los cinco comandos iniciales. MainWindow conserva la
creación de controles/resultados, agrupación visual, iconos, ejecución de acciones
y adaptadores de Windows. ScoutCommandState deja de duplicar la política en App.
No se convierte WPF en requisito del núcleo ni se elimina WPF como interfaz.

Scout.TextPlanning.Checks es net10.0 con solo ProjectReference a Scout.Core, sin links
App/WPF ni modelo. Sus 32 comprobaciones ejecutan catálogo/FTS propios sobre archivos
sintéticos, páginas 128+1, alcance/código/exclusiones, current/pending, planificación
sin inferencia, cancelación y replay sin rutas parciales, conflicto atómico, selección
+ TextUnitExecutor + SemanticDocumentProcessor reales, timeout, prioridad de actividad,
pausa/cancelación, selección de launcher y cierre de métricas en SQLite. Batch.Checks
se añade al runner por el traslado de encoder/pipeline. El runner pasa de 26 a 28
etapas. Se conserva la aceptación nativa excluida, no se sustituye con esta suite.

### Revisión de Windows Search / NTFS

No se encontraron consultas a Windows Search, SystemIndex, Search.CollatorDSO,
WSearch ni SearchIndexer en src/native. El recorrido App llama IndexStore.SearchNames,
SearchContent, stores PDF/transcripciones y recuperación vectorial propia de SQLite.
La prueba Core-only confirma catálogo + FTS sin un proveedor de Windows Search.
No se desactiva ningún servicio del sistema ni se instala/eleva nada en esta revisión.

El proveedor ya existente Rust usa DeviceIoControl: scout_ntfs_query (0x000900f4),
scout_ntfs_enum (0x000900b3) y scout_ntfs_read (0x000900bb). Son controles de consulta
USN, enumeración MFT y lectura del journal, con registros binarios V2 validados y
buffers/cursors acotados; formatos V3/V4 no se reinterpretan como V2. NtfsSources
prueba auxiliar autorizado y acceso directo al volumen; si no puede, continúa el
recorrido compatible. MftDiscovery y ScopedMftDiscovery alimentan descubrimiento;
NtfsChangePump convierte cambios/gaps a journal durable que consume CatalogCoordinator.

Estado exacto: MFT es hoy semilla/continuación de descubrimiento y Win32 sigue siendo
reconciliación autoritativa para rutas, ACLs, alias/hard links y ausencias. IndexStore
mantiene el barrido Win32 y la app su comprobación periódica a cinco minutos. Win32
es acceso al sistema de archivos, no el servicio Windows Search. NTFS aporta IDs,
nombres/metadatos y cambios; los cuerpos se leen mediante extractores propios.
No se afirma un catálogo exclusivamente MFT/USN ni un driver nuevo de kernel.
Pasar a menos barridos requiere demostrar cobertura/deltas/gaps/alias y permisos en
Windows, conservando el fallback solicitado por el PDF. No se elimina esa protección.

Quedan revisión de coste de reubicación/reconciliación global, recuperación histórica
(OCR sin marca y movimientos antiguos ASR), cobertura completa de casos nativos,
relevancia ES/EN y comparaciones de precisión/dimensiones, y aceptación Windows de
memoria/latencia/crash/suspensión/NTFS con WSearch desactivado. La separación ampliada
no acredita por sí sola cierre total del supervisor o candidata aceptada. Instalación
y actualizaciones siguen pospuestas. Evidencia conjunta se añade tras validar.

Evidencia conjunta final del bloque: /workspace/scout-core-ui-policy-validation/report.json,
28/28 etapas aprobadas; Core TextPlanning.Checks 32, Documents.Checks 49,
Batch.Checks 27 y Pipeline.Checks 25. Fuentes constantes durante validación:
a75f92b1199e1bb4d6b7e7445e2ab221a303e753bee0a970d4a9b5261ae11002.
App sin warnings/errores; compilaciones multimedia/navegación/arranque aprobadas.
PortableChecksPassed=true, CORE01Accepted=false. La ejecución previa con hash
115646900c7cf2a5e46bc21bb2fc76987f128a91cbaa78eac76cf5c454a60c8b no fue aceptada:
Pipeline.Checks requería actualizar su referencia al núcleo; ese fallo está corregido
y el conjunto final anterior identifica la fuente validada.

## Prioridad efectiva de mantenimiento MFT/USN (25 de octubre de 2026)

Capítulos 3–6 y 11. CatalogRefreshPolicy pertenece al alcance capturado de
CatalogCoordinator. Exige evidencia completa sin errores por raíz y observación
USN continua reciente antes de evitar el antiguo barrido periódico de cinco
minutos. Mantiene auditoría de cobertura a 24 horas, reconciliación por gaps,
políticas y namespace no verificable, fallback a cinco minutos sin capacidad
nativa y backoff de errores. Una configuración nueva no hereda confianza de una
sesión anterior. MFT conserva su descubrimiento existente; esta modificación
prioriza el mantenimiento incremental USN, no crea un catálogo exclusivo MFT.

Producción WPF consume Catalog.ApplyChangesAsync y su decisión tipada; las
notificaciones ordinarias ya no fuerzan dirty/barrido global. Metadatos se aplican
en páginas de hasta 512 rutas y se confirman únicamente generaciones exactas
verificadas. Los eventos fuera del ámbito se filtran antes del límite. Los gaps y
las generaciones nuevas sobreviven al recibo de una ruta anterior. Directorios,
movimientos/hardlinks y rutas no verificables conservan reconciliación Win32.

ChangeJournal persiste con el cursor USN la marca de escritura de datos y la
conserva al fusionar una notificación posterior de solo metadatos. Las escrituras
USN de datos y FileSystemWatcher.Changed invalidan el cuerpo y content_epoch aun
con tamaño/fecha idénticos. IndexStore mantiene la extracción pendiente en SQLite;
ContinueExtractionAsync selecciona un cuerpo por quantum mediante el coordinador
real de extracción/persistencia, sin esperar el barrido completo. La app respeta
pausa, consulta, vida útil y backoff del mantenimiento. No cambia perfiles ni
índices personales, y no introduce dependencia de Windows Search ni Python.

Scout.NativePriority.Checks conecta catálogo, journal, mantenimiento, FTS y
extracción reales con una fuente NTFS sintética y reloj controlado. Verifica 28
contratos: continuidad tras cinco minutos, fallback/staleness, gaps, baseline,
backoff, auditoría, recibos por generación, alcance paginado, extracción diferida,
escritura con metadatos idénticos y fusión sin pérdida de invalidación. La fuente
sintética no acredita los controles de volumen ni permisos reales de Windows.

Límites todavía abiertos: un gap con pérdida histórica de escrituras y fecha
restaurada requiere auditoría de contenido/identidades más amplia; un barrido de
namespace no prueba igualdad criptográfica. Los ámbitos mixtos conservan barrido
del conjunto seleccionado, no reconciliación parcial por raíz. Debe ampliarse
cobertura de alias/hardlinks, offline y reemplazos y medirse coste en reposo. El
supervisor/DAG global completo, coste de reconciliación/reubicación textual,
recuperación de derivados históricos y evaluación de relevancia/precisión siguen
abiertos además de la aceptación Windows. Estimación de ingeniería del conjunto
previo a Windows: alrededor de 80%; no es medición de requisitos aprobados ni
porcentaje de tests. Instalación/actualizaciones continúan pospuestas.

Evidencia conjunta final: /workspace/scout-native-first-validation/report.json,
29/29 etapas aprobadas, incluidas 28 comprobaciones NativePriority.Checks;
App compila con cero warnings/errores. Compilaciones de navegación, arranque y
multimedia aprobadas. SourceSha256 y EndingSourceSha256 coinciden:
3ac6862bbc3fb10ed1a9f67fa4d0e91a5d216254c3d0ec055ab076368ac6c74e.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. Sin ejecución WPF, volumen NTFS real ni GGUF/GPU.

## Coordinación global de metadatos incrementales y lectura USN

Capítulos 3–5 y 11, conectado en producción a IndexStore.UpdatePathsAsync,
UpdateVerifiedPathsAsync y las tres llamadas NtfsChangePump desde CatalogCoordinator.
La revisión encontró que UpdatePaths solo adquiría BackendWorkKind.Catalog y no
participaba del orden CrossDomainDispatcher; un evento de directorio podía caminar
recursivamente antes de decidir su recibo incremental. Se corrigen ambos recorridos.

WorkDispatchRoute.Metadata se añade con valor 5 sin renumerar rutas persistidas.
CrossDomainDispatcher serializa una unidad de metadatos con un cupo reservado,
independiente de MaxConcurrent de trabajo pesado. Conserva capacidad total de cola,
exclusividad de fuente, cancelación y admisión física existente Catalog; no añade
un lease ni afirma una reserva durable por cada notificación. Snapshot expone
MetadataActive. La reserva preserva explícitamente la capacidad anterior de publicar
nombres mientras todos los turnos de inferencia/extracción están ocupados; integrar
metadatos al orden común no puede convertir ese comportamiento en espera del modelo.
Consultas siguen por la vía reservada del supervisor, fuera de estos turnos.

UpdatePaths captura rutas y raíces antes de trabajo asíncrono y procesa hasta 128
entradas o 50 ms entre fronteras seguras, con liberación de turno/admisión/SQLite
por lote. Una operación de archivo o transacción ya iniciada no se interrumpe a
mitad; no se declara un timeout físico de 50 ms. Los recorridos explícitos de
carpetas conservan descendientes mediante un enumerador por profundidad en vez de
encolar todo un directorio antes de ceder. El conjunto visited sigue O(n), por lo
que no se afirma memoria constante del recorrido total. Cancelación dispone los
enumeradores y traduce interrupción SQLite solicitada a cancelación del caller.

UpdateVerifiedPaths no desciende directorios: conserva esos eventos/gaps para el
barrido supervisado. Captura observación anterior dentro del turno real de metadata,
sin hacer cientos de lecturas sincrónicas en WPF antes de admitir la tarea.
Invalidación de cuerpo y verificación de recibos también usan lotes de 128 bajo
el mismo orden/admisión. La confirmación por generación exacta del journal conserva
su frontera transaccional; un error/cierre tras metadatos y antes del recibo deja
replay, nunca un ack prematuro. No se retiene un turno padre al entrar a extracción.

ICatalogBackend expone DispatchGraph opcional para los adaptadores de pruebas;
StoreBackend productivo lo conecta siempre al WorkGraphPath real. PollChanges,
ApplyChanges y baseline previo a Reconcile lo transmiten a NtfsChangePump. Cada
volumen adquiere el turno Metadata y admisión Catalog antes de abrir/query/read,
y los libera entre volúmenes. Mantiene límites previos de páginas/buffers y cursor
USN confirmado con eventos. El polling sin trabajo y el backoff ocurren antes de
adquirir turno. Una fuente sin respuesta se drena físicamente: no se promete que
cancelar Task.Run pueda abortar un DeviceIoControl arbitrario.

Evidencia dirigida: Scheduling.Checks pasa de 163 a 168 y NativePriority.Checks de
28 a 36. Cubren cupo reservado con presupuesto pesado lleno/cero, exclusión de dos
metadatos, cancelación sin liberar otro propietario, espera antes de abrir volumen,
admisión nativa con background lleno, captura de entradas mutables, quietud al final,
257 descendientes entre múltiples quanta y ausencia de descubrimiento recursivo en
el recibo de un evento de carpeta. Extraction.Checks conserva sus 45 comprobaciones,
incluida publicación de nombres con todos los turnos pesados ocupados. No se rebaja
esa prueba para aceptar el nuevo scheduler.

Límites abiertos: esta ruta usa el journal/eventos y catálogo como durabilidad;
no finge nodos DAG nuevos para cada evento. Faltan revisar selección/reparación y
salud conjunta de todos los dominios, coste global de reubicación, recuperación
histórica, gaps con escrituras de metadatos restaurados y evaluación de relevancia/
precisión, además de NTFS/WPF/rendimiento real en Windows. La estimación general
permanece cercana al 80% previo a aceptación Windows, sin sumar un porcentaje por
clase o prueba añadida. Instalación y actualizador siguen fuera de este bloque.

Evidencia conjunta: /workspace/scout-metadata-global-validation/report.json,
29/29 etapas aprobadas; Scheduling.Checks 168, NativePriority.Checks 36 y
Extraction.Checks 45. App compila sin warnings/errores; compilaciones multimedia,
navegación y arranque aprobadas. Fuente constante durante toda la validación:
95a55861be209b5d54f66ecee54caccfb7776465e8d386b52c672c5d24b9e6ec.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. Sin ejecutar WPF, GGUF/GPU ni volumen NTFS real.

## Supervisión conjunta de mantenimiento, recuperación y drenaje de alcance

Capítulos 3–4 y 11. BackgroundMaintenanceSupervisor pertenece a Scout.Core y
posee admisión por política, salud actual, reintentos y drenaje de los cuatro
mantenimientos: texto PDF, descubrimiento MFT, hash y extracción incremental.
Sustituye las cuatro MaintenancePollPolicy poseídas por MainWindow y los guards
repetidos de pausa/consulta/alcance. La ventana captura un contexto tipado y adapta
las operaciones existentes del catálogo; parsing, SQL, inferencia, DAG y publicación
siguen en sus propietarios anteriores. El supervisor no crea timer, bucle periódico,
modelo ni tarea residente. Se conserva el tick externo y una operación física por
dominio, sin cola de intentos duplicados. PDF mantiene su permiso previo de avanzar
durante el barrido; hash/MFT esperan además cambios de metadatos y extracción espera
el barrido. La cobertura PDF permanece dentro de la operación supervisada para no
solapar lecturas de cobertura mientras finaliza el mantenimiento anterior.

Problema real corregido: RequestAutomaticSemantics despierta todos los mantenimientos
cuando hay avance. MaintenancePollPolicy.Wake antes borraba también los 30 segundos
de espera tras un fallo, de modo que el progreso de otra familia podía provocar
reintentos continuos. Wake ahora solo evita espera por inactividad y respeta un
retryFloor independiente. Fallos repetidos esperan 30/60/120/240/300 segundos;
un reintento explícito permite otro probe sin declarar saludable el componente.
Solo una operación exitosa, incluso idle, limpia el fallo actual. Se conservan
contadores acumulados, cancelaciones, avances, fechas de éxito/fallo, racha y clase
del fallo sin retener Exception.Message, rutas o el objeto Exception en el estado.
Un timeout interno sin cancelación del caller continúa siendo un fallo.

Snapshot tipado distingue Running, CoolingDown, WaitingRetry, RecoveryReady,
Blocked, Closing y Closed; muestra motivos de bloqueo y salud independiente. El
panel Estado de Scout consume este estado, incluye la extracción antes ausente y
permite Reintentar mantenimiento. El botón no altera perfiles, cuerpos, checkpoints,
recibos ni flags de completado: únicamente habilita otra admisión para las operaciones
reales existentes. Un fallo en extracción incremental ya no se atribuye al journal
de cambios. El despacho global muestra también su número de turnos de metadatos.

SuspendAndDrainAsync cancela la vida del alcance anterior y rechaza nuevas tareas;
Resume exige retorno físico de todas las operaciones antes de crear otro token de
alcance. ApplyCatalogPreferences lo usa antes de ConfigureAccessAsync, conservando
rollback y reanudación en finally. Esto evita contar la retirada de carpetas como
fallo del componente y mantiene su frontera de acceso. La comprobación posterior al
callback impide reportar Advanced si el callback ignoró cancelación. La excepción
tipada BackgroundMaintenanceScopeChangedException permite a WPF distinguir el aviso
retardado del alcance retirado sin depender de que catalogConfigurationChanging siga
true al ejecutar la continuación. El cierre real integra CloseAsync antes del drenaje
de actividades; un callback no cooperativo mantiene el cierre pendiente hasta volver.

Pruebas Maintenance.Checks: 84 contratos, 24 nuevos sobre el conjunto previo de 60.
Incluyen 100 avances/despertares ajenos sin adelantar el retry, independencia del
dominio sano, aumento y techo del backoff, reintento explícito sin falsa recuperación,
éxito idle con historial acumulado, foreground/pausa, PDF durante descubrimiento,
wake durante fallo activo, timeout interno, retiro/reanudación de alcance, cancelación
ignorada por callback, extracción real a FTS por el coordinador existente, 50 ticks
sin trabajo duplicado y cierre que espera al lector. El reloj y los fallos son
sintéticos; el catálogo/extractor/FTS del caso integrado son reales en Linux.

Límites: se cierra la supervisión de estas cuatro tareas de mantenimiento; no se
declara terminada la salud agregada de Search/Inference/Persistence ni toda la
planificación del PDF. La salud en memoria no reemplaza recuperación durable por
recibos de cada almacén, ni se marca un resultado aceptado para recuperarse de un
fallo. Persisten brechas de recuperación histórica/identidad ante gaps, coste de
reconciliación/reubicación, relevancia/precisión y aceptación Windows. Rango orientativo
de ingeniería previo a Windows: 80–85%; no es una matriz formal de requisitos
aceptados ni porcentaje de tests. Instalación/actualizador permanecen pospuestos.
La primera validación conjunta se interrumpió de forma deliberada para añadir la
cancelación tipada de alcance; no se usa como evidencia final de aceptación.

Evidencia conjunta final: /workspace/scout-background-supervision-final/report.json,
29/29 etapas aprobadas, Maintenance.Checks 84 (24 nuevas). App compila sin
warnings/errores; multimedia, navegación y arranque compilan. Fuente constante:
d6fc9c8893212bf449761ce24561b036251d11569ca310e8a580f0f82e59e48c.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. Sin ejecución Windows, GGUF/GPU ni aceptación visual.

## Salud compartida de búsqueda, inferencia y persistencia

Capítulos 3, 4 y 11. CoordinatorHealthSupervisor de Scout.Core registra resultados
reales y los conserva durante la sesión de la aplicación, aunque termine un
PersistenceCoordinator efímero o se retire la referencia al motor. MainWindow crea
una sola instancia y la inyecta al SearchCoordinator, IndexStore, fachada de motor,
InferenceCoordinator e InferenceSessionOwner. Cada IndexStore independiente tiene
su propio supervisor por defecto; no hay diccionario estático global por ruta ni
mezcla entre catálogos de pruebas. Se conservan constructores originales usados por
reflexión en aceptación de arranque y se añaden sobrecargas para inyección explícita.

El registro tiene nueve componentes fijos: SearchNames, SearchLexical,
SearchSemantic, InferenceProfile, InferenceText, InferenceMedia, PersistenceBody,
ModelCreation y ModelRetirement. Solo guarda enum, contadores, fechas y clase de
excepción; no retiene consultas, modelos, paths, callbacks ni objetos Exception.
No abre SQLite, carga modelo, reintenta una escritura ni crea timers/tareas. Snapshot
inmutable diferencia Unobserved, Healthy, Busy y Degraded; conserva fallos históricos
y recuperaciones aunque se limpie el fallo vigente. SupervisorHealthSnapshot combina
esta salud con la del mantenimiento ya existente. Son observaciones por componente,
no un número de operaciones físicas: una misma operación puede recorrer varias
etapas. El panel lo indica, y el supervisor de admisión sigue siendo la autoridad
sobre reservas físicas y memoria adicional.

Cada operación recibe una secuencia por componente. Una respuesta vieja no puede
limpiar un fallo de una operación iniciada después; tampoco un fallo tardío anterior
puede invalidar el éxito observado de una operación posterior. Los contadores
históricos sí registran ambos resultados. Cancelación y Defer nunca acreditan
recuperación. Resolver una observación dos veces es inocuo; abandonarla sin resultado
produce UnsettledOperation, no éxito silencioso. La salud es del servicio/componente,
no aceptación de todos los archivos pendientes: una escritura válida posterior no
confirma ni borra los jobs que fallaron sobre otra fuente.

Conexiones productivas:
- SearchCoordinator.RunSource publica resultado tras la operación real y su guard
  de revisión vigente. Nombres, léxico y semántica tienen salud independiente;
  el fallback léxico conserva resultados cuando semántica falla. Una consulta sin
  semántica no limpia su fallo pendiente. Las esperas antes de admitir una fuente
  no se presentan como parsing/inferencia activa.
- InferenceCoordinator observa Profile/Text/Media después de admisión física y
  liquida salud tras validar contrato/vectores y la frontera de cancelación/cierre,
  antes de resolver el resultado al caller. Verificar perfil no limpia un fallo
  de texto. Una respuesta con vectores inválidos sigue siendo fallo, aunque el
  transporte del runtime haya terminado sin excepción.
- PersistenceCoordinator usa store.Health y liquida tras la transacción real.
  Published acredita éxito; RevisionChanged/RetainedRepair/etc. quedan como Defer.
  El fallo SQLite sigue visible al disponer el coordinador y solo una publicación
  válida posterior limpia la degradación. No se cambia CAS, identidad, acceso,
  fencing, leases, salidas guardadas ni protocolo de confirmación.
- InferenceSessionOwner observa construcción de fachada y retirada efectiva.
  El fallo al retirar sigue visible cuando Current ya es null y se conserva la
  barrera de retirement faulted: pedir otro modelo no lo convierte en saludable.
  La creación de fachada no equivale a carga o aceptación del modelo GGUF.

Scout.Health.Checks añade 28 comprobaciones. Incluye orden concurrente de 100
operaciones, salud sin ejecutar componentes, respuestas antiguas, cancelación,
fallback léxico real del coordinador, inferencia sintética que ignora cancelación,
vectores inválidos, creación/retirada fallida y conservación de barrera. El caso
SQLite usa un trigger de aborto en el catálogo temporal: la extracción real intenta
confirmar, falla y no publica FTS; tras terminar ese propietario se invoca el CAS
real con una revisión obsoleta para probar Defer, y un propietario nuevo publica
una revisión vigente y recupera la salud. Solo ese acceso a PreparedExtraction y
CommitAsync internos usa reflexión; no se relaja ninguna protección productiva.
El runner pasa de 29 a 30 etapas. Los componentes de búsqueda/inferencia de esta
suite son sintéticos y no acreditan relevancia, GGUF/GPU ni UI Windows.

Límites: salud compartida de estos recorridos no sustituye el conjunto completo del
supervisor DAG del PDF. No se vuelve a intentar una escritura fallida por registrar
su salud y no se reinicia el worker por cancelar una consulta. Sigue pendiente la
cobertura de los demás almacenes vectoriales/media y de todos los fallos de limpieza,
recuperación histórica y ante gaps, coste de reconciliación/reubicación y evaluación
de relevancia/dimensiones/precisión, además de aceptación Windows de rendimiento,
identidad, UI y suspensión. La salud en memoria se reinicia con el proceso; la
recuperación entre procesos sigue perteneciendo a jobs, leases y recibos durables.
Estimación general previa a Windows: banda de ingeniería 80–85%, sin usar el número
de pruebas para calcularla. Instalación y actualización continúan pospuestas.

Evidencia conjunta final: /workspace/scout-coordinator-health-validation/report.json,
30/30 etapas aprobadas, Health.Checks 28. App compila con cero warnings/errores;
multimedia, navegación y arranque compilan. Fuente constante durante validación:
d9817f2c3aa4bc3fef15b9f8c6dde72e666f3c1207c710d4143b304399f6b945.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. Sin ejecución Windows, GGUF/GPU ni aceptación visual.

## Persistencia derivada supervisada y recuperación de fronteras confirmadas

Capítulos 3–6, 9–11. Se amplía la salud compartida a siete fronteras de escritura:
checkpoint textual, publicación vectorial, caché multimedia, imagen, página PDF,
intervalo temporal y transcripción. Son valores nuevos añadidos a ScoutComponent,
sin renumerar los anteriores. SemanticStore, MultimodalStore y TranscriptStore
conservan sus constructores públicos originales y añaden inyección explícita.
Las instancias productivas de SessionVectors/NativeMediaIntegration/TimedMediaIndexing
comparten coordinatorHealth de MainWindow. Leer un índice histórico o una cobertura
no limpia un fallo de publicación: solo la operación de escritura correspondiente
acredita su propio éxito. Las operaciones internas se extraen a métodos Core; el
wrapper común no hace SQL, no crea tareas ni reintenta por sí solo.

Se mantienen las transacciones/fences/firmas anteriores de publicación. Las guardas
de revisión multimedia siguen lanzando IOException, ahora mediante una subclase
interna tipada; los conflictos de checkpoint siguen siendo InvalidOperationException
mediante otra subclase. Esto permite registrar Defer en esos casos sin confundirlos
con fallo de disco. Un error SQLite o contrato inválido sí degrada el componente.
Los conflictos no limpian un fallo real anterior. SemanticSourceChangedException
conserva su contrato existente para transcripciones y también se registra como Defer.
No se clasifica cualquier IOException como fuente cambiada; un fallo real de E/S
conserva su categoría de fallo.

Cambio funcional de atomicidad: MultimodalStore.Cache antes ejecutaba inserción y
expulsión en dos autocommits. Ahora ambas usan una sola transacción: si falla la
expulsión se revierte también la nueva entrada. Se conserva el límite existente de
65536 vectores 256D (64 MiB de payload, no límite físico total de SQLite/RAM) y los
vectores publicados siguen siendo independientes de esa caché. No cambia el perfil,
modelo, dimensión, contrato de ranking ni la política de eliminación de fuentes.
La publicación y el recibo de SemanticJobStore continúan en almacenes separados;
se conserva replay/reconciliación por salidas verificadas y no se afirma una única
transacción entre bases.

Scout.Health.Checks pasa de 28 a 60 comprobaciones. Sus 32 nuevas verificaciones
inyectan fallos reales de SQLite en checkpoints, vectores, página PDF, intervalo,
imagen y ventana ASR; comprueban rollback de la revisión/FTS/unidades/frontera y
reabren instancias con el mismo supervisor para acreditar recuperación. La prueba
vectorial pasa por jobs.Checkpoint: un fallo al insertar el segundo fragmento no
borra publicación anterior ni inputs pendientes, y no confirma el job. Tras publicar
los vectores se simula la ventana de cierre anterior al recibo: un nuevo propietario,
con lease ya vencido, reconcilia la salida materializada sin reembeddings ni avance
inventado (checkpoint conservado en 0). Si solo hay vectores viejos/pending se niega
esa confirmación. Los metadatos de esa prueba son sintéticos; el camino productivo
sigue comprobando revisión/acceso vigentes en SemanticDocumentProcessor.

PDF prueba fallo después de escribir unidades pero antes de confirmar progreso,
conflicto de frontera y cambio en la guarda final: sobreviven página 1 y su frontier,
y la instancia nueva continúa página 2 sin duplicados. Imagen conserva el manifiesto
anterior cuando falla la segunda unidad de su reemplazo. ASR verifica ausencia de
huérfanos FTS y publicación simultánea de ventana/evidencia al reintentar. La prueba
de expulsión llena 65536 claves con payload de un byte mediante SQL de fixture (no
asigna 64 MiB de vectores) y aborta DELETE; la nueva entrada no queda insertada.
Al reintentar se confirma entrada+expulsión y se conserva el límite. El runner sigue
con 30 etapas: se amplía una suite existente, no se cuenta cada caso como una etapa.

Alcance restante: no se cierran aún migraciones históricas OCR/ASR sin prueba,
auditoría de contenido tras pérdida de USN, salud de cada caché auxiliar/schema/
reubicación/limpieza, coste de reconciliación global ni evaluación de relevancia,
dimensiones/precisión. Se preservan las pruebas existentes de PDF/timeline/proofs
y deben pasar en conjunto. La salud en memoria acredita capacidad del componente,
no que todos sus jobs estén terminados, ni reemplaza los recibos durables. Sin cambios
de instalación/actualización, lenguajes o dependencias. Este bloque se implementa en
C#/.NET y SQL del SQLite ya existente; Rust NTFS permanece intacto. No se incorporan
bibliotecas web por disponibilidad: no fue necesaria una dependencia para estas
fronteras. La banda de avance previo a Windows sigue siendo estimación 80–85%, no
medición de requisitos aceptados ni relación con número de tests.

Evidencia conjunta final: /workspace/scout-derived-persistence-validation/report.json,
30/30 etapas aprobadas; Health.Checks 60, con 32 verificaciones nuevas.
App compila con cero warnings/errores; multimedia, navegación y arranque compilan.
Fuente constante durante validación:
24da4a35f83a5f062d4431e8e42a009dde1ca7db8728d60b7c9a73b762023912.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. No ejecución WPF/NTFS real/GGUF/GPU ni aceptación Windows.

## Revisión progresiva de OCR y ASR históricos sin adoptar pruebas nuevas

Capítulos 3–6, 10 y 11. LegacyDerivedReview se conecta antes de aceptar IsCurrent
al preparar medios (MediaWorkPlanner) y al ejecutar una unidad (MediaUnitExecutor).
PdfMediaProcessor también revisa antes de su fast-path de documento completo y
antes del recibo final; MediaTimelineProcessor lo hace tras resolver el perfil ASR
real y antes de aceptar cobertura temporal completa. No se crea otro worker/timer,
no se cambia modelo/dimensión y no se lee el original dentro de las nuevas
transacciones. Los contratos de PDF/Whisper mantienen exactamente sus identidades.

OCR: el problema era que un PDF ya completo podía conservar pdf_page_ocr.coverage
NULL sin volver a pasar por el código que lo comprueba. La revisión selecciona hasta
128 páginas con needs_ocr, revisión/contrato vigentes y cobertura desconocida/no
terminal, solo dentro de la frontera ya examinada. Las convierte en pdf_ocr_pending
con razón legacy-ocr-coverage-unverified, sin tocar frontera, texto ni vectores.
Las siguientes inspecciones avanzan después de la mayor página pendiente y vuelven
al inicio cuando corresponde; 128 fallos anteriores no impiden descubrir página 129.
La inserción/reemplazo de un pendiente de otra revisión/perfil es transaccional; un
pendiente vigente conserva razón/plazo existentes, por lo que inspección no salta
el backoff de OCR. Guardas de fuente/epoch/cancelación preceden la confirmación.

La reparación usa el recorrido PDF existente de una página por revisión pendiente,
reutiliza visuales y vuelve a ejecutar OCR cuando su cobertura es desconocida. Solo
Complete/Empty validan ese canal; una nueva falta de capacidad mantiene pendiente y
su reintento. SaveOcr archiva la fila histórica sin cobertura antes de sustituirla,
en la misma transacción del texto/FTS. pdf_legacy_ocr_archive conserva cuerpo,
evidencias, contrato, firma y epoch. No se agrega DerivedSourceProof por inspeccionar
ni se certifica un texto antiguo calculando ahora un hash del original.

ASR: se añade validated_origin (default 0 para filas anteriores) y un archivo
transcript_legacy_archive. Las ventanas publicadas ahora quedan en 1 solo tras las
guardas de revisión y la confirmación de texto/evidencia/FTS. Contains ya no permite
saltar transcripción por una fila histórica de origen desconocido. El UPSERT solo
sustituye esas filas antiguas; primero las archiva y actualiza FTS con su trigger
UPDATE en la misma transacción. Replay sobre una ventana moderna conserva el
contenido confirmado anterior. Los resultados históricos disponibles no se borran
en bloque por añadir la columna.

Una línea temporal que aparenta estar completa y tiene ventanas históricas del
perfil ASR elegido se marca para revisión y reinicia únicamente su cursor a 0.
Se conservan todos los enlaces/vectores publicados; al reexaminar cada intervalo
solo se reemplazan sus enlaces y se reutiliza la caché/publicación raw. La columna
media_timeline.legacy_asr_review guarda 0=sin revisión iniciada, 1=en curso,
2=revisión terminada. Una instancia nueva respeta progreso en 1; llegar a duración
confirma 2 junto al checkpoint. La inspección no reinicia cada pasada. ASR-off no
solicita revisión y los cambios genuinos de revisión siguen el reset existente.

Relocalización: una prueba full-source actual no adopta filas ASR de origen
histórico. TranscriptStore.RelocateVerified solo mueve ventanas modernas y rechaza
la operación entera si la firma elegible mezcla ventanas 0 y 1. Esto evita mover una
parte y comunicar speechMoved=true para una transcripción incompleta. El recorrido
multimedia conserva entonces el fallback existente que rebobina ASR, con originales
intactos y raw reutilizable. Ventanas históricas de otros contratos/revisiones o que
no coincidan con las ventanas actuales no se borran ni se certifican: pueden seguir
exigiendo esa ruta conservadora en un movimiento posterior.

Evidencia dirigida: MediaPlanning.Checks 35→55 (20 casos), PdfProcessor.Checks 83→86
(3), Timeline.Checks 65→68 (3), Proof.Checks 40→42 (2). Verifican selección 128+1,
frontera intacta, no prueba inventada, plazos preservados, rollback al perder fuente,
epoch distinto, archivos históricos, FTS sin texto obsoleto, estabilidad del replay,
cursores que sobreviven reapertura, planificación productiva que rechaza el antiguo
recibo completo y procesadores reales que reparan OCR/ASR reutilizando visual/raw.
La prueba de movimiento impide tanto adopción de filas 0 con un hash como traslado
parcial de firmas mixtas. La primera validación general se interrumpió al identificar
este último caso; solo se utiliza el informe final posterior.

Límites: estos contratos se ejercitan con almacenes SQLite reales y lectores/OCR/
ASR/modelo sintéticos; no equivalen a identidad NTFS ni aceptación Windows. La marca
validated_origin acredita publicación bajo guardas actuales, no hash criptográfico
ni confianza retroactiva en filas anteriores. La revisión completada acredita el
recorrido del contrato ASR actual, no convierte ventanas históricas sobrantes en
nuevas; se conservan y se trata su movimiento con prudencia. Quedan auditoría de
contenido tras pérdida de USN/metadatos restaurados, coste de reconciliación global,
cobertura auxiliar de mantenimiento/persistencia, relevancia y comparación de
precisión/dimensiones, más aceptación Windows de UI/rendimiento/suspensión.
No se implementa instalación ni actualizador. La estimación previa a Windows sigue
en la banda 80–85%, sin medir progreso por el número de tests.

Evidencia conjunta final: /workspace/scout-legacy-derived-review-final/report.json,
30/30 etapas aprobadas. MediaPlanning.Checks 55, PdfProcessor.Checks 86,
Timeline.Checks 68 y Proof.Checks 42: 28 comprobaciones nuevas en conjunto.
App compila con cero warnings/errores; multimedia, navegación y arranque compilan.
Fuente constante durante toda la validación:
a51a8ebb4c2c32e653bda455ce54d80f19e9cd7be70ba50ddf53478f00b71a1c.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. Sin ejecución WPF, NTFS real, GGUF/GPU ni aceptación Windows.

## Integridad de contenido después de pérdida de continuidad USN

Capítulos 3–6 y 11. El barrido de namespace no bastaba para detectar escrituras que
conservaran tamaño/mtime tras perder eventos. Se añade una frontera de recuperación
previa al scan real de MaintenanceCoordinator, fuera del turno de captura para no
retener permisos padre al entrar a otro dominio. IndexStore.PrepareGapRecoveryAsync
usa turnos Maintenance + Discovery, metadatos en lotes de 128, escrituras acotadas y
cursor durable por raíz/identidad del journal/generación. La captura de entrada se
filtra por raíces antes del límite; el Remaining público conserva su vista global
anterior. Los fakes de IReconciliationPersistence mantienen defaults compatibles.

Cada extracción Published confirma catalog_source_revision junto al cuerpo/FTS:
path, stamp, bytes, epoch y un token del handle de origen. Producción usa el token
Windows ya existente de identidad, ChangeTime y USN; se extrae su función para
poder observar el handle retenido por extracción sin abrir otro original. La
observación durante la recuperación solo consulta metadatos, no lee/hashéa cuerpos.
No hay fallback de tamaño/fecha a una identidad fuerte. Una observación nativa
coincidente conserva cuerpo/epoch/derivados; un token distinto, ausente, no accesible
o de una publicación histórica sin observación exige reconstrucción conservadora.
La aplicación utiliza el observador Windows por defecto. IContentRevisionObserver
es una frontera explícita de inyección para pruebas, no una certificación portable.

La incertidumbre de contenido se persiste aparte del último texto diagnóstico en
change_integrity_gaps. Un gap posterior incremental-update-unverified o de namespace
no puede borrarla. Se conserva su generación y el indicador de cambio de dominio
USN (baseline/journal sustituido); se confirman solo hasta el watermark del scan.
El journal tiene identidad persistente propia, para que reconstruir changes.sqlite
con generación 1 no reutilice recibos del archivo anterior. Se migran gaps antiguos
no confirmados. ContentChangedRoots refleja también flags de escritura situados
fuera de la página visible de 512 eventos; un scan no puede reconocer ese watermark
sin advertir esas escrituras. El polling distingue gaps solo de namespace de páginas
incompletas/no resolubles; cambios ordinarios resueltos no crean auditoría de contenido.

Los paths invalidados se archivan en catalog_integrity_history por path/epoch antes
de vaciar cuerpo, marcar extracción pendiente y aumentar content_epoch. Se retiran
la cobertura de extracción y las asociaciones de prueba de contenido de esa revisión;
se conservan los datos catalog_content y todos los sidecars/perfiles/archivos. Los
vectores/PDF/transcripciones viejos quedan fuera de vigencia por epoch, sin borrarlos
ni certificar salidas nuevas con pruebas anteriores. El scan/extractor existente
materializa el contenido actual y publica otro token de observación. El trabajo de
recuperación no llama al modelo ni cambia dimensiones/modelos; la reutilización de
embeddings continúa dependiendo de inputs exactos y contratos existentes.

Cambio de journal: se rechazan marcadores antiguos aunque comparen iguales porque
el dominio de números USN pudo cambiar. Se invalidan checkpoints SHA afectados
antes del commit de epochs. ResumableFileHashStore.InvalidateRevisions conserva las
filas, reinicia offset/estado/hash y aumenta su generación, además de retirar recibo
de publicación; así un quantum SHA viejo no rellena el estado nuevo con números
nativos reciclados. Este commit previo en el almacén hash puede perder trabajo
recalculable ante un fallo posterior, pero no puede adelantar confirmación del
catálogo. VerifyContentAsync captura epoch antes de leer y lo exige al asociar una
prueba: una lectura iniciada antes de invalidar no puede publicarse sobre el epoch
nuevo. Los hashes de pruebas de medios siguen ligados a su epoch original.

Cursor y mutaciones del lote se confirman en una sola transacción del catálogo;
se revalida también su recibo tras las observaciones, antes de mutar. Cancelar tras
el lote 128 permite reabrir y continuar los dos paths restantes sin repetir bumps.
Una generación anterior no reemplaza el cursor más reciente del mismo journal.
Métricas Checked/Invalidated/Preserved/Pages se acumulan tras el commit, no durante
intentos que luego se revierten. Diagnostics consume una captura en memoria, sin
abrir SQLite en su timer, y muestra revisión/conservación/reconstrucción/lotes.
Sin raíces inciertas no se adquieren turnos ni se ejecuta la auditoría. No se crea
otro timer, tarea o barrido de contenido periódico.

Evidencia dirigida: Maintenance.Checks 84→103 (19 nuevas); Hash.Checks 44→47 (3).
Corpora/FTS/transacciones/cierre/reapertura son reales en SQLite temporal; el marcador
nativo es sintético y explícito. Prueban escritura alpha→bravo con tamaño y mtime
idénticos, conservación de fuente estable, archivo del cuerpo anterior, scan después
de invalidar y confirmación final del journal; overwrite diagnóstico de gap; replay
y generación atrasada; namespace sin auditoría; reset de dominio aun con marcador
igual; reset de SHA; identidad nueva de journal con generación reciclada; contenido
fuera de la página 512; rollback real por trigger SQLite y métricas sin falso progreso;
reapertura 128+2. Hash.Checks bloquea un SHA tras leer, invalida el dominio, luego
libera el quantum viejo ANTES de calcular el nuevo: el writer antiguo queda
superseded y no rellena el checkpoint reiniciado. El digest nuevo queda reutilizable.
La primera validación general se interrumpió para cerrar la prueba de rollback y
la publicación de métricas; solo se acredita la ejecución final.

Límites/implicaciones: una fuente sin señal nativa fiable o sin baseline histórico
puede requerir reconstrucción una vez por nueva incertidumbre, aunque no cambiara;
es el coste conservador de no fingir continuidad. Fuera de Windows no se valida la
obtención real de USN/ChangeTime ni permisos del volumen. Durante fallos de almacén
el journal sigue pendiente y la coherencia de resultados es eventual; no se declara
una fotografía atómica de toda la biblioteca. La recuperación entre raíces/stores
mantiene commits separados y replay. Siguen pendientes métricas de coste/rendimiento,
reconciliación/reubicación global, contratos auxiliares de salud/limpieza, relevancia
y precisión/dimensiones, y aceptación Windows. Instalación y actualizador siguen
pospuestos. Estimación de ingeniería previa a Windows: alrededor de 85%, no medición
formal ni porcentaje derivado de pruebas.

Evidencia conjunta: /workspace/scout-gap-integrity-final/report.json,
30/30 etapas aprobadas. Maintenance.Checks 103 y Hash.Checks 47: 22 comprobaciones
nuevas. App compila con cero warnings/errores; multimedia/navegación/arranque compilan.
Fuente constante durante la validación conjunta:
fecca895ac7fd9a06bddc8a803e33e0ea44de7700ea81646f1231a3c32773a92.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. No ejecución WPF/NTFS real/GGUF/GPU.

Después del conjunto se ajustaron solo dos textos de Diagnostics.cs para indicar
que Invalidated/Pages son de la última revisión, no un contador vivo de tareas
pendientes tras acabar el scan. App recompilada sin warnings/errores; no se
repiten suites funcionales por ese cambio de copia. Fuente final con ese texto:
b1a68acadc3852dc07b5f4746d40b016bb17f7231a54e74ac4e7b357a793b9d5.
Los 30 resultados anteriores corresponden al hash precedente; la lógica del núcleo
y las pruebas no cambian después de ese conjunto.

## Coste de reconciliación y reubicación textuales: páginas y deltas verificables

Capítulos 3–7 y 11. TextWorkPlanner deja de llamar a RelocateExactMoves con diccionario
global de Documents y a Reconcile(CatalogDocuments()) con snapshot completo. Ahora
usa RelocateExactMovesAsync y ReconcileAsync con el grafo compartido: páginas de
metadatos <=128, turnos de dominio y admisión Discovery que se liberan entre páginas.
La API síncrona de reubicación se conserva como adaptador paginado sin una segunda
admisión física: clientes antiguos pueden usarla dentro de su permiso existente sin
un deadlock por cupo único. Reconcile(IEnumerable) también se conserva para
compatibilidad; el recorrido productivo del planner usa la nueva API.

Reubicación: SQL selecciona solo ubicaciones nativas missing que tienen salidas o
inputs pendientes del perfil, con antijoins globales para alternativas hard-link y
historias competidoras que también contienen derivados de ese perfil. Es importante
no contar historias vacías: hacerlo bloquearía el segundo renombre de un archivo
cuyos vectores ya se trasladaron una vez. Las ambigüedades relevantes fuera de la
página sí impiden el traslado. Solo se consultan los metadatos de esos destinos;
TryRelocate/TryRelocatePending mantienen comparación de cuerpos/fragmentos exactos,
vector válido/dimensión/perfil, input_title original y guardas físicas antes y después.
Los cuerpos siguen leyéndose de uno en uno, nunca todos por paginar candidatos.

Reconciliación: SQLite filtra primero documentos realmente ausentes y firmas
pendientes obsoletas, antes de transferirlos a C#. En pendientes se agrupa por
path/signature antes del predicado C#, con orden de la PK y cursor compuesto; así no
se evalúa una firma una vez por vector ni se ordena todo el sufijo en cada página.
Los metadatos se consultan sin ACL/alcance de UI: un índice excluido/offline aún
presente en el catálogo conserva sus derivados. Las eliminaciones usan firma/perfil
exactos y snapshot corto del catálogo adjunto; solo escribe el sidecar. Las bases
se adjuntan/desadjuntan explícitamente para no dejar alias ni locks en conexiones
del pool. No se afirma atomicidad de escrituras entre bases: el catálogo es de lectura.

Se corrige además una pérdida potencial del camino anterior: si un origen missing
puede corresponder a un destino todavía sin extracción, se conserva su material
para reutilizarlo después. Un delta en el destino se expande a sus alias missing;
si el destino desaparece, esos orígenes no quedan como huérfanos permanentes. Reemplazo
de File ID, borrado de relaciones y cambios de proveedor exigen revisión completa
conservadora cuando no es posible inferir todos los afectados desde una ruta.

Deltas: dos journals circulares de 8192 eventos registran cambios de metadatos/
relaciones del catálogo y documentos/checkpoints del sidecar. Identidad + revisión
cambian también con SQL directo, no solo con el coordinador de UI. Se verifica el
intervalo entero antes de aceptar cambios y se limita la unión a 512 rutas, repartidas
en páginas de 128; huecos, overflow, identidades nuevas o eventos no localizables
vuelven a la selección completa SQL. Cachear una pasada sin cambios evita volver a
enumerar. La caché solo recuerda watermarks realmente observados; cambios posteriores
y los propios deletes quedan visibles en el siguiente delta. Los journals son
acotados en disco y no son otro índice vectorial ni otro timer.

Una página captura además la revisión de mantenimiento del sidecar dentro de su
transacción de lectura. Antes de borrar se ancla el snapshot del sidecar y se
compara esa revisión; una publicación nueva, aun con la misma firma/perfil, aplaza
la página. SQLITE_BUSY_SNAPSHOT también aplaza el lote sin reportar deletes
revertidos. Nunca se cachea una pasada con páginas aplazadas. El resultado tipado
llega a TextWorkPlanner y WPF pide otra pasada automática si corresponde. El observer
opcional de página se invoca fuera de transacciones y permite diagnosticar la
frontera. Diagnostics muestra métricas históricas en memoria (tiempos/lotes/caché/
delta/aplazamientos) sin consultar SQLite en su timer.

Pruebas TextPlanning.Checks: 32→51 (19 nuevas). Incluyen 260 publicaciones y 260
revisiones pending huérfanas; conservación de checkpoints excluidos; caché sin
colecciones; deltas de una ruta/epoch; overflow 8200; identidad nueva; cancelación
esperando turno sin mutar página; limpieza retomada y pool cambiado de catálogo;
publicación nueva con misma firma; 132 movimientos de relaciones sintéticas,
130 reutilizaciones en páginas 128+2 con dos checkpoints; ambigüedades fuera de la
página; origen guardado hasta extracción; borrado del destino con expansión de alias;
y segundo renombre con historia vacía. Las relaciones sintéticas prueban SQL/inputs,
no acreditan File ID real ni sustituyen aceptación Windows.

Benchmark reproducible (no forma parte de la aceptación ni se ejecuta por defecto):
  dotnet run --project tests/Scout.TextPlanning.Checks -c Release -p:ScoutNativeEnabled=false -- --benchmark
  dotnet run --project tests/Scout.TextPlanning.Checks -c Release -p:ScoutNativeEnabled=false -- --benchmark-legacy
Control y nuevo camino usan el mismo binario, metadatos SQLite sintéticos, 10000/50000
registros y ningún modelo/inferencia. Cada proceso recrea su fixture. Las tres
pasadas son inicial, repetida sin cambios y borrado de una fuente. ManagedBytes son
asignaciones acumuladas, NO working set, memoria retenida, GPU ni un límite de RAM.
Las mediciones incluyen admisión conservadora de la nube (aprox. 40 ms por turno);
no constituyen p95/SLO ni predicción de la laptop. Una única ejecución por estrategia,
con calentamiento por el caso de 10000, permite comparación orientativa, no estadística.

Evidencia: /workspace/scout-text-benchmark-legacy-control.log y
/workspace/scout-text-benchmark-final.log. Para 50000 registros, control→nuevo:
- Inicial: 206,45→105,03 ms; 33994752→47344 bytes administrados asignados.
- Sin cambios: 199,58→0,144 ms; 33970128→9264 bytes; sin enumeración nueva.
- Una fuente borrada: 115,19→45,05 ms; 33970664→75160 bytes; una candidata examinada.
Para 10000: inicial 45,26→63,32 ms, sin cambios 24,00→0,206 ms y borrado
24,38→54,31 ms. Esas dos operaciones pequeñas tardan más al entrar a admisión;
se conserva esa protección de consulta/recursos, no se disfraza trabajo de fondo
como Query para obtener mejor número. La caída de asignaciones y la cooperación
son reales en este corpus, pero no prueban menor RAM total ni latencia Windows.
El primer prototipo de paginación en C# era mucho más lento en frío; fue sustituido
por filtrado SQL antes de adoptar el resultado final, no se acepta ese prototipo.

Límites pendientes: todavía hay una llamada global de DerivedMediaRelocation desde
FindNativeMedia en la ruta interactiva. Este bloque NO la elimina: moverla exige
conservar resultados multimedia inmediatamente tras renombre, incluso sin generar
embeddings nuevos. Es el siguiente cuello de botella a resolver. SQL de una revisión
completa puede inspeccionar muchos registros aunque solo transfiera <=128 candidatos;
no se promete tiempo O(1) en frío. Routes del planner aún conserva IDs de fuentes O(n).
Faltan mediciones representativas Windows, revisión auxiliar del supervisor, relevancia
ES/EN y comparación de precisión/dimensiones. Instalación/actualizador continúan
pospuestos; no se cambia scope, modelos, perfil ni datos personales. Estimación de
integración previa a Windows sigue alrededor de 85%, sin convertir benchmarks/tests
en porcentaje formal del PDF.

Evidencia conjunta final: /workspace/scout-text-maintenance-validation/report.json,
30/30 etapas aprobadas; TextPlanning.Checks 51, con 19 comprobaciones nuevas.
App compila sin warnings/errores; navegación, multimedia y arranque compilan.
Build adicional de tests/Scout.Relocation.Checks aprobado: compatibilidad de la API
síncrona conservada, sin ejecutar sus casos nativos Windows. Fuente constante:
14a42b707c9b3de4a39240840dd9b74d1b17d799f6bcb98a7cf595ae2d0db245.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. Misma fuente en los benchmarks reproducibles; sin ejecución
WPF, NTFS/USN nativo, GGUF/GPU ni aceptación Windows.

### Reubicación multimedia fuera de la consulta interactiva (2026-10-24, Cancún)

Requisitos: capítulos 3–4 (supervisión, admisión, alcance y drenaje), 5–6
(identidad y revisión), 9–10 (evidencia multimedia tras movimientos), 11–13
(conexión WPF y aceptación). La ruta FindNativeMedia deja de invocar la API global
DerivedMediaRelocation.Relocate: ya no construye el diccionario MediaDocuments ni
calcula pruebas completas como efecto lateral de esa búsqueda. La sobrecarga global
continúa por compatibilidad; ninguna ruta productiva la llama. Los planificadores
PDF/multimedia conservan sus llamadas acotadas y sus pruebas originales.

Producción: nuevo MediaRelocationMaintenance, propiedad del núcleo, invocado por el
tick existente de WPF como quinto dominio BackgroundMaintenanceSupervisor. No se
crea un timer adicional ni se exige modelo, inferencia, herramientas multimedia o
indexación semántica automática. Comparte actividad de cierre y token de acceso;
SuspendAndDrainAsync lo cancela/drena antes de cambiar catálogo/raíces. Se bloquea
ante consulta activa, pausa, escaneo, publicación de cambios o cierre. Los errores
SQLite se supervisan con el backoff común; no se transforman en éxito silencioso.

MediaRelocationPage pagina metadatos, máximo 128; mantenimiento pide uno por turno
Maintenance/Discovery. La selección SQL verifica globalmente ausencia de alternativas
vivas y de historiales competidores, origen win32_file_id y acceso. No se rebajan
las barreras existentes de copia independiente, contenido, revisión o ambigüedad.
Solo se prepara SHA cuando existe prueba derivada histórica de esa revisión de
stamp/bytes. Se permite un quantum físico SHA de hasta 16 MiB por llamada, incluso
con sidecars en directorios distintos. La publicación posterior usa completedOnly:
consume únicamente SHA completo que todavía concuerda con la revisión nativa; no
inicia otro quantum al publicar. Se conservan las transacciones/revalidaciones por
almacén, invalidación del texto PDF dependiente del título, revisión ASR heredada,
perfiles, vectores y originales. Un archivo sin prueba no recibe procedencia nueva.

El cursor es consultivo y acotado; tras reinicio se repite sin perder los checkpoints
SHA durables ni los movimientos ya confirmados. Un cambio de alcance reinicia; las
escrituras ordinarias del catálogo no reinician cada quantum y no pueden dejar las
rutas posteriores sin turno. Los cambios observados durante un recorrido provocan
otra pasada al terminar. Sin cambios, se mantiene una espera de 60 segundos antes
de revisar de nuevo; eso también permite descubrir nueva evidencia en los sidecars
sin exigir una modificación del catálogo. No hay trabajo/permiso/modelo retenido
entre llamadas. Diagnóstico muestra ubicaciones revisadas, almacenes reubicados,
MiB SHA y continuaciones; son acumulados de sesión, no pendientes ni working set.

Comportamiento y límite explícito respecto del bloque anterior: la intención de
conservar respuesta multimedia inmediata tras renombre no se acredita con una
identidad débil ni copiando resultados sin verificar. La búsqueda termina sin
esperar reparación global; mientras SHA nuevo siga pendiente, la ruta vieja se
filtra por elegibilidad y los archivos siguen localizables por nombre. Tras reparar,
las consultas posteriores recuperan las unidades conservadas sin volver a generar
sus embeddings. Se solicita la actualización habitual de resultados locales/FTS al
confirmar un movimiento. Una vista semántica ya abierta no se vuelve a inferir ni
se rellena automáticamente en este bloque: el usuario puede repetir la consulta.
Por tanto, no se declara equivalencia de disponibilidad instantánea ni aceptación
de esa experiencia. Esa continuación visual sin nueva inferencia queda pendiente.

Pruebas nuevas portables: 15 casos en Scout.Maintenance.Checks/MediaRelocationChecks,
con catálogo SQLite real, 132 fuentes sintéticas y relaciones de identidad explícitas:
páginas 128+4, alternativas fuera de página, historias competidoras, exclusiones,
quantum de una fuente sin hashing cuando no hay prueba, escritura concurrente de
metadatos sin reiniciar el cursor, cancelación, pasada adicional por generación,
espera en reposo, despertar por nueva generación/alcance y admisión/salud comunes.
No simulan aceptación nativa. Se agregaron casos Windows a Scout.Relocation.Checks
para una fuente de 33 MiB, máximo 16 MiB por llamada, recuperación de resultados
tras movimiento y rechazo de reescritura con tamaño/fecha conservados. Se compilan
en nube; necesitan ejecutarse con DLL nativa Windows, no se cuentan como aprobados.

Evidencia preliminar: /workspace/scout-media-focused-final.log, 15/15;
/workspace/scout-media-app-build.log, WPF sin warnings/errores;
/workspace/scout-media-native-compat-build.log, suite nativa compila, no ejecutada.
Validación conjunta de la fuente final: /workspace/scout-media-maintenance-validation,
resultado registrado a continuación al finalizar. Continúan pendientes aceptación
Windows/USN real, actualización visual semántica tras reparación, supervisión auxiliar,
relevancia ES/EN y pruebas representativas de memoria/latencia. No se implementan
instalador/actualizador ni se declara integración al 100%. Estimación previa a Windows
permanece alrededor de 85%; los tests no son una medida porcentual del PDF.

La primera pasada conjunta conservó fuente constante y aprobó 29/30 etapas. El
único fallo fue la expectativa histórica de cuatro dominios en Health.Checks;
se actualizó a cinco y se exige explícitamente MediaRelocation en la instantánea.
No se cambia comportamiento de salud para satisfacer la prueba. La pasada final
se registra en /workspace/scout-media-maintenance-final-validation/report.json.

Resultado final: 30/30 etapas aprobadas, Maintenance.Checks 118 (+15), Health.Checks
60; App sin warnings/errores, compilación multimedia/navegación/arranque aprobada.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true, fuente actual
coincidente a236defc8f6bdb1bd76f1a029e107f24ace0f3ca41f290a295e5197301dfd644.
CORE01Accepted=false: los escenarios nativos nuevos solo se compilaron; no hubo
Windows/WPF ejecutado, USN real, inferencia GGUF ni GPU. La aceptación no se deduce
de los tests portables ni de la compilación cruzada.

### Continuación de la vista semántica tras reparar rutas

Capítulos 3–4 y 9–13: se conecta la continuación de resultados al propietario de
búsqueda existente, manteniendo alcance, mezcla, admisión y fronteras de publicación.
SavedSemanticQuery conserva una sola representación nativa 256D por vista: copia
los dos vectores y los filtros, perfiles verificados y raíz. No contiene modelos,
workers, pruebas de procedencia, cuerpos, listas completas del catálogo ni cachés
de elegibilidad. Otras dimensiones del producto no cambian: esta representación
multimedia rechaza dimensiones incompatibles, sin convertir perfiles heredados.

SearchCoordinator.RefreshDocumentsAsync admite la actualización de una sesión que
ya terminó correctamente, con una sola actualización por sesión y las mismas colas
SearchNames/SearchLexical/SearchSemantic. La sesión original conserva la autoridad
TryPublish(Complete); empezar otra consulta, navegar o cerrar la invalida y cancela.
Se exige retorno físico de las fuentes, incluso si ignoran cancelación, antes de
liberar cada cola. El token adicional de alcance cancela la lectura sin falsificar
la terminación ni cancelar por su cuenta la propiedad de la consulta original.
Una actualización no vuelve a incrementar Completed ni inicia otra sesión de modelo.

SavedSemanticQuery relee la elegibilidad, coincidencia textual publicada, perfiles
heredados compatibles, unidades multimedia y revisiones actuales. Usa las funciones
de ranking/intercalado existentes. La vista mixta relee también nombres/FTS y rehace
RRF; la vista semántica explícita conserva su orden semántico. No llama a ReadyWorker,
Info, Embed, relocalización, extracción ni hashing. La lectura usa admisión Query y
las cachés textuales existentes; abrir sidecars para esta continuación se hace fuera
del dispatcher WPF. El constructor del sidecar conserva sus migraciones habituales:
no se afirma que la apertura sea SQL estrictamente read-only, ni se modifican
originales o embeddings para refrescar la vista.

Conexión real: WindowSearchSources distingue la representación guardada de la ruta
inicial que sí puede requerir inferencia. Al completar la primera consulta se
registra su callback de presentación, su sesión, entrada, raíz, modo y configuración.
SemanticViewRefresh valida esos datos y el contrato multimedia antes de leer y antes
de publicar. La continuación vive dentro del dominio MediaRelocation del supervisor:
se cancela y drena antes de ConfigureAccess/cierre. No conserva un permiso entre
llamadas. Un fallo mantiene la vista previa y la salud de Search muestra la causa;
MaintenancePollPolicy aplica el suelo de reintento, que los avisos nuevos no eliminan.
El botón existente de reintento cubre también esta lectura. Diagnóstico muestra sus
publicaciones y fallos, sin guardar contenido de las consultas en la salud.

Avisos: MediaRelocationVersion de IndexStore es un contador en memoria, actualizado
solo después de cada commit de reubicación PDF, ASR o multimedia. Se conecta también
a las llamadas acotadas de los planificadores; un commit previo a un fallo posterior
sigue notificándose. No es una prueba de identidad ni una transacción entre tiendas.
No requiere persistirse: las consultas de una ventana tampoco sobreviven al proceso.
El tick existente despierta ese dominio solo ante una versión nueva, respetando el
backoff de fallos. La vista recuerda la versión anterior a su lectura inicial; un
commit concurrente o durante otro refresco queda pendiente para una nueva lectura.
Las revisiones ya publicadas no producen sondeos/reconsultas de modelo por sí solas.

Los probes Windows no visuales mantienen la entrada FindSemanticHits de tres
argumentos usada por su reflexión, sin tomar propiedad de la vista ni registrar
continuación; la ruta productiva de la vista tiene nombre distinto para evitar
ambigüedad de reflexión. Esto corrige la discrepancia previa entre los probes de
tres argumentos y la función que ya requería el plan como cuarto argumento. Compilar
esos probes no acredita haberlos ejecutado en Windows.

Evidencia específica: SearchCoordinator.Checks pasa de 38 a 57 (+19). Fixtures de
sesiones/fuentes controladas verifican finalización inicial, RRF, semántica explícita,
una lectura simultánea, reemplazo de consulta, cancelación/drenaje físico de alcance,
salud y recuperación. Fixture SQLite real y fuentes temporales verifica copias
inmutables, unidades recién publicadas sin API de encoder, alcance/exclusiones
actualizados, rechazo de epoch viejo, separación de perfiles, vectores inválidos,
dimensiones incompatibles y cancelación. Publicar ese medio sintético representa
una publicación confirmada, no prueba un renombre NTFS real. El escenario Windows
de reparación de 33 MiB exige también que el contador avance al confirmar el medio;
solo se compila en nube.

El límite de la sección anterior sobre repetir manualmente una consulta queda
resuelto en la ruta productiva para la vista vigente y elegible: se actualiza sin
otra inferencia cuando la reparación confirma las nuevas rutas. Sigue existiendo
la espera legítima de comprobación del archivo. Una vista oculta, en navegación,
con otra consulta activa o con configuración distinta difiere la actualización;
no se promete latencia inmediata ni un plazo fijo. Siguen pendientes comprobación
visual WPF (foco/selección/desplazamiento), renombres/USN reales, suspensión/energía,
memoria/latencia representativas Windows, supervisión auxiliar y relevancia ES/EN.
No se declara CORE01 completo ni se implementa instalación/actualizador.

Evidencia: /workspace/scout-semantic-refresh-tests.log (57/57);
/workspace/scout-semantic-refresh-build.log (WPF sin warnings/errores);
/workspace/scout-semantic-refresh-native-compat.log (suite nativa compila, no ejecutada).
Validación conjunta final: /workspace/scout-semantic-refresh-validation/report.json,
resultado registrado a continuación al completar la pasada de fuente constante.

Resultado conjunto final: 30/30 etapas aprobadas; SearchCoordinator.Checks 57 (+19),
Maintenance.Checks 118, Health.Checks 60. App sin warnings/errores y builds de
multimedia/navegación/arranque aprobados. Fuente constante y actual coincidente:
4887f104a128422209894a1983f1ccb550b1797ab0452e57e7de6694aa7311aa.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. Sin ejecución WPF, pruebas USN nativas reales, GGUF/GPU ni
aceptación de la laptop. La estimación general previa a Windows continúa alrededor
de 85%, no un porcentaje obtenido de los tests ni aceptación total del PDF.

### Componente NTFS como parte del funcionamiento general (2026-10-25, Cancún)

El usuario solicitó que MFT/USN deje de presentarse como auxiliar opcional. Requisitos
3–6, 11–13: propiedad de preparación/conexión, salud y recuperación del proveedor
nativo; disponibilidad/identidad por raíz y separación de privilegios de WPF. La
preparación del componente existente está autorizada por esta petición; no se crea
ni publica el instalador general ni un mecanismo de actualización de releases.

NtfsRuntimeCoordinator posee estados tipados y una operación física por vez:
NotChecked, Checking, NoRoots, Compatible, AuthorizationRequired, Preparing,
ComponentMissing, Ready, Degraded y Faulted. INtfsRuntimeHost es la frontera real con
Windows. Las carpetas se capturan antes de esperar; los cambios de alcance esperan
el drenaje y reinician la etiqueta de disponibilidad. Ready requiere que todas las
raíces NTFS previstas hayan pasado una conexión autenticada y consulta del journal;
un PID SCM en ejecución o exit code cero del preparador no certifican ese acceso.
Una raíz inaccesible mantiene estado degradado; unidades no NTFS/remotas mantienen
su proveedor compatible sin instalar componentes inútiles. La verificación no crea
journals ni implica que la cobertura inicial del catálogo ya esté completa.

Producción: InitializeAfterFirstFrame prepara/verifica el componente antes de iniciar
la primera reconciliación. Si requiere autorización y nunca se intentó la preparación
integrada, Scout invoca el preparador UAC existente. Antes de invocarlo guarda
NtfsRuntimeAuthorizationAttempted; ese dato solo evita repetir UAC en cada arranque,
no activa/desactiva el núcleo. El legado NtfsSetupExplained se conserva y ya no
controla la preparación. Rechazar UAC deja preparación pendiente explícita, conservando
búsqueda en el índice guardado y recuperación compatible, sin afirmar equivalencia
con NTFS plenamente operativo. Es posible completar/reparar desde la página del
núcleo. No se fuerza un bucle de autorización ni se eleva la interfaz o cada búsqueda.

WindowsNtfsRuntimeHost inspecciona capacidades fuera del dispatcher, intenta arrancar
un componente instalado/detenido sin nueva elevación y verifica raíces mediante el
broker autenticado. Agrupa por volumen y scopes de hasta 32 carpetas por conexión;
no enumera la MFT para comprobar salud. El sexto dominio NtfsRuntime del supervisor
usa el tick existente, reglas de pausa/foreground/alcance/cierre y espera progresiva
en reposo; las comprobaciones periódicas nunca invocan UAC. Si vuelve a estar listo,
restablece la admisión del transporte nativo del catálogo. El pump USN conserva sus
propias observaciones de continuidad, gaps, watermark y política de reconciliación:
el nuevo estado del componente no reemplaza esas pruebas ni elimina Win32 necesario.

El servicio sigue siendo parte de Scout con privilegios separados. Su preparación
existente configura inicio automático y recuperación SCM a 60/120/300 segundos.
La ACL del servicio permite al SID propietario consultar estado y arrancar, sin
conceder parada, reconfiguración, escritura de binarios o control de la DACL. SYSTEM
y administradores conservan control total. La carga sigue en el directorio protegido
existente, no en una ruta reconfigurable por el cliente. Se conserva autenticación
SID/SCM/PID del pipe y comprobación de acceso de las carpetas bajo impersonación.
La parada/cancelación solicitada se trata como salida normal para no activar
recuperación por un cierre voluntario. Estas ACL/acciones SCM requieren prueba real
Windows: aquí se compilan, no se presentan como verificadas por fixtures portables.

NtfsSetup inicia el proceso elevado fuera del dispatcher y espera su terminación
física incluso si se cancela el solicitante; no mata un preparador mientras copia
su carga o configura SCM. El diálogo UAC sigue dependiendo de la respuesta del
usuario; no se promete cierre instantáneo mientras esté pendiente. Aplicar nuevas
raíces se bloquea durante preparación/autorización y drena el mantenimiento antes
de reemplazar acceso. Los procesos/índices/modelos existentes no se borran.

Presentación: se sustituye la página de «activar indexación rápida» por preparación,
estado y reparación del núcleo. Preferencias no ofrecen interruptor opcional. El
estado principal muestra «NTFS pendiente» si falta autorización/componente o existe
fallo; tooltip y diagnóstico muestran el estado y las raíces verificadas. Un error
no queda oculto bajo un texto que declare la preparación completa. La interfaz
mantiene permisos normales; no se cambia el modelo, dimensión, perfil o índice.

Pruebas: NativePriority.Checks pasa de 36 a 58 (+22), con backend del sistema operativo
controlado: capacidades, legado/serialización del intento, falta de componente,
rechazo UAC sin repetición en comprobaciones de fondo, arranque normal, servicio vivo
sin journal utilizable, éxito aparente sin proveedor, acceso parcial, fallos/recuperación,
cancelación que debe drenar y cambio de alcance que no hereda Ready. Se comprueba
admisión del nuevo dominio en el supervisor. Las pruebas no ejecutan UAC, SCM ni
MFT/USN real. Health.Checks exige seis dominios e incluye NtfsRuntime explícitamente.
La validación portable añade ntfs-component-build, elevando sus etapas de 30 a 31;
es compilación cruzada del servicio, no aceptación del servicio en ejecución.

Evidencia específica: /workspace/scout-ntfs-runtime-tests.log (58 contratos),
/workspace/scout-ntfs-component-build.log (servicio sin warnings/errores),
/workspace/scout-ntfs-runtime-build.log (compilación inicial WPF). Resultado conjunto
final: /workspace/scout-integrated-ntfs-validation/report.json, registrado abajo al
finalizar. Siguen pendientes prueba Windows de UAC aceptado/rechazado, ACL efectivas,
SCM/reinicio/recuperación/parada, carga protegida, journal y cobertura por volumen,
UI/consumo real y empaquetado general. No se afirma integración/aceptación al 100%.

Resultado conjunto final: 31/31 etapas aprobadas; NativePriority.Checks 58 (+22),
Health.Checks 60, SearchCoordinator.Checks 57 y Maintenance.Checks 118. Builds de
WPF y componente NTFS sin warnings/errores; multimedia/navegación/arranque compilan.
Fuente constante y actual coincidente:
fc2987dbb67d2029ac7d34db4a289899727154cc8a84ca786d62a184ea74e8c8.
PortableChecksPassed=true, SourceUnchangedDuringValidation=true,
CORE01Accepted=false. UAC/SCM/ACL, reinicio real, MFT/USN y ejecución WPF quedan para
aceptación Windows; no se deducen de la compilación o de los backends controlados.

## Integración de uso diario y panel nativo autorizada posteriormente

La petición posterior autoriza multiagentes y el panel del ZIP v3.5. No cambia
la condición de aceptación Windows ni autoriza un actualizador automático.

- Calculadora: parser matemático acotado en Scout.Core, resultado en el recorrido
  normal de WPF y Enter para copiar; sin evaluar código ni registrar historial.
  Calculator.Checks: 67 comprobaciones.
- Herramientas Windows: nueve destinos explícitos, incluidos Device Manager,
  discos, servicios, eventos y Terminal; alias español/inglés y rutas controladas.
  Actions.Checks: 66 comprobaciones; apertura efectiva pendiente de Windows.
- Recuperación: filtros de fecha/tamaño aplicados antes de limitar candidatos en
  SQL y antes de ranking semántico/documentos/multimedia; Filters.Checks: 37.
- Preferencias de búsqueda: opt-in, almacenamiento local acotado a 90 días,
  promoción limitada y validación de identidad/revisión; olvidar consulta o todo.
  QueryAffinity.Checks: 30. Ningún resultado fuera del conjunto elegible se añade.
- Inspección de archivo: metadatos y evidencia de extracción vigente sin leer
  cuerpos ni activar modelos. Restricciones y estados desconocidos explícitos;
  DocumentInspection.Checks: 25. No se afirma extracción multimodal completa.
- Panel: Scout.Setup WPF conserva el diseño/Inter del ZIP y sustituye el sandbox
  por Scout.Setup.Core. Progreso real, cancelación drenada, manifiesto SHA-256,
  staging/commit/rollback/recuperación y propiedad explícita del destino. Setup.Checks:
  85 comprobaciones, incluidos procesos interrumpidos en seis fronteras.
- Integración de host: preferencias existentes preservadas, accesos directos sin
  reemplazar enlaces ajenos y preparación NTFS posterior al commit. El recibo de
  intento evita repetir autorización; no acredita permisos ni journal operativo.
  NativePriority.Checks añade 14 contratos y pasa de 58 a 72.
- Empaquetado: Build-ScoutNativeSetup.ps1 publica aplicación, servicio y panel
  Windows x64 self-contained, con DLL nativa y manifiesto verificado mediante
  Scout.Package. No descarga modelos ni incluye el actualizador de demostración.

Estos cambios se conectan a MainWindow, preferencias, consultas de IndexStore,
SemanticSearch, SavedSemanticQuery, NativeMediaIntegration y App.xaml.cs; no son
sólo APIs o pantallas aisladas. El manifiesto aporta integridad, no autenticidad
del editor. Firma, WPF real, UAC/SCM/COM/Registro, arranque, consumo y aceptación del
PDF completo siguen requiriendo evidencia específica en Windows.

Resultado final de este bloque: 39/39 etapas del runner aprobadas, fuente constante
8ce6e436cc7a7ea7bf4a85f48426cfd4230d86b27024814879c231604910d305.
Informe: /workspace/scout-product-validation/report.json. Las siete compilaciones
de ese recorrido no emiten advertencias ni errores. PortableChecksPassed=true;
CORE01Accepted=false. El texto histórico del runner sobre instalación fuera de
etapa se refiere a la aceptación de instalación real Windows, no a ausencia del
nuevo motor/panel de esta integración.

Candidata: /workspace/scout-product-candidate-20261027, versión
0.12.0-integration-20261027. Publicación self-contained win-x64 de app, servicio y
panel; scout_identity.dll recompilada desde la fuente Rust actual. Scout.Package
verificó 709 archivos del payload (311196639 bytes); SHA-256 del manifiesto
B5BEC8CA2783C97A7E31159FA92527CF8BAC82112654160B3FA22A8917A05D90.
El motor instaló ese payload real en una carpeta temporal nueva, lo reparó como
instalación administrada y verificó nuevamente los 709 archivos tras recuperación,
sin cleanup pendiente. No ejecutó los binarios Windows ni modificó el equipo del
usuario. Evidencia: /workspace/scout-product-install-smoke.log y
/workspace/scout-product-package-verification.log. BUILD_INFO.json y SHA256SUMS.txt
acompañan la candidata; ninguna firma o aceptación Windows se presupone.
