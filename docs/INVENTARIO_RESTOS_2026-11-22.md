# Inventario de restos y acumulación (22-nov-2026, 0.13.27 instalada)

Solo lectura: bases abiertas con `mode=ro`, carpetas listadas sin modificar nada. Requisito
del PDF afectado: capítulo 4 (grafo durable: retención de nodos y fuentes), capítulo 5
(catálogo e identidad) y capítulo 12 (instalación mantenible).

## A. Defectos de diseño que producen acumulación (corregir en el producto)

| # | Qué | Evidencia | Causa raíz | Propuesta |
|---|---|---|---|---|
| A1 | El grafo guarda una fuente por cada época de revisión y nunca retira las superadas | 474.042 nodos `ready`; **384.636 (81 %) pertenecen a revisiones superadas o a archivos que ya no existen**. 143.299 fuentes: 47.063 vigentes, 79.861 superadas, 16.375 sin archivo. `funciones_toolbox.pdf`, sin cambios, tiene 41 fuentes (épocas 17→76). | `DerivedWorkSession.Prepare` crea una fuente nueva por `(ruta, sello, bytes, época)`; nadie retira la anterior. Solo existe retirada por perfil (`99224fb`), no por revisión. | Retirada por revisión dentro del grafo: al preparar la fuente vigente de una ruta, las fuentes anteriores de esa ruta (no `running`, sin outbox sin confirmar) pasan a obsoletas y sus nodos se borran. Barrido acotado para el atraso existente. Prueba: dos épocas de la misma ruta dejan una sola fuente lista. |
| A2 | Cada recuperación de integridad sube la época de todos los archivos con cuerpo, aunque no hayan cambiado | Época 76 en un PDF de 2025 sin modificar; `catalog_integrity_history` 66.011 filas | Diseño conservador de `IndexStore.IntegrityRecovery` (una brecha puede ocultar una escritura con el mismo sello). Es una barrera de integridad: **no se debilita**. El daño venía de la frecuencia de brechas (corregida en `909f37d`) y de A1, que convierte cada recuperación en ~19.000 fuentes nuevas. | Mantener la barrera. Medir con la 0.13.27 si quedan recuperaciones; si las hay, estudiar comprobación por hash de contenido (ya existe `content-hashes.sqlite`) antes de invalidar, como cambio propio con su diseño. |
| A3 | Versiones antiguas del servicio NTFS nunca se borran | `C:\Program Files\Scout NTFS\…\payload-*`: 15 carpetas × 87 MB = 1,38 GB; el servicio usa solo `payload-578dff…` | La preparación del servicio crea una carpeta por payload y no limpia | Retención en la preparación (que ya corre elevada por UAC): conservar la actual y la anterior. |
| A4 | Copias `.previous-*` del auxiliar de teclado | `C:\Program Files\Scout Keyboard`: 19 carpetas × 140 MB = 2,66 GB | Mismo patrón en la instalación del auxiliar | Igual que A3: conservar la actual y una anterior. |
| A5 | Bases SQLite sin recuperar páginas libres | `index.sqlite` 3.027 MB con **1.954 MB libres**; `changes.sqlite` 136 MB con 136 MB libres; `pdf-pages` 65 MB libres; `semantic-native-026000…` 337 MB libres; grafo 120 MB libres. Todas con `auto_vacuum=0`. | Ninguna base se compacta; `auto_vacuum` no se puede activar sin `VACUUM` completo | Compactación gestionada por Scout (ya existe la operación `ContinueStorageCompaction` en `CatalogCoordinator`: revisar por qué no actúa) en reposo y por base; después `auto_vacuum=INCREMENTAL` para las bases que se vacían a menudo (`changes.sqlite`, grafo). |

## B. Datos antiguos que conviene decidir uno por uno (no borrar sin tu decisión)

| # | Qué | Tamaño | Uso actual | Propuesta |
|---|---|---|---|---|
| B1 | `semantic-native-026000…` (perfil semántico anterior, 24.239 docs) | 1,86 GB | **Se usa**: responde las búsquedas por significado mientras `v2` (995 docs) se completa | Conservar hasta que `v2` cubra el catálogo; luego decidir. |
| B2 | `semantic-native-8bf3ee…` (`ipc-b11671-v1`, 572 docs) | 41 MB | No se usa | Candidato a retirar (decisión tuya; regla vigente: no borrar índices antiguos). |
| B3 | `semantic-native-53385b…` | vacío | No se usa | Candidato a retirar. |
| B4 | `semantic.sqlite` (perfil PyTorch FP32, 16.967 docs, 36.630 pendientes) + `semantic-runtime` (entorno Python) | 0,52 GB + 3,45 GB | Solo si eliges el motor PyTorch; el motor activo es LlamaCpp | Candidato a retirar si no vas a volver a PyTorch. |
| B5 | `WebProfile` / `HtmlPreviewProfile` (caché WebView2) | 480 MB / 20 MB | Vista previa web | Vaciar caché, no el perfil. |

## C. Fuera de Scout (entorno de desarrollo)

| # | Qué | Tamaño | Propuesta |
|---|---|---|---|
| C1 | `C:\ScoutBuilds`: 16 candidatas 0.13.13–0.13.27 | 44,6 GB | Conservar la instalada (0.13.27) y la anterior (0.13.26, fuente del runtime); el resto se puede borrar. |
| C2 | `%TEMP%\scout-*`: 294 carpetas de pruebas | 1,08 GB | Borrar; y que `Run-ScoutChecks.ps1` limpie sus temporales. |
| C3 | Worktrees `.claude/worktrees` (9) | — | Revisar ramas sin fusionar antes de retirar; las de Antigravity no se tocan. |

## A1: causa raíz confirmada y estado

- **Recorrido completo.** `MediaWorkPlanner.PrepareAsync` registra en el despachador solo la revisión vigente (`RegisterBatch(planned)`). `DurableWorkDispatcher` solo selecciona fuentes registradas. Por tanto, el plan de una revisión anterior nunca se vuelve a seleccionar: ni llega a la comprobación `IsMediaCurrent → Changed` ni pasa a un estado terminal, y la compactación (`completed/obsolete/dead_letter`) no lo toca.
- **Medición en el perfil real (solo lectura).** Afecta solo a la multimedia: hay 96.184 nodos `media` pendientes y ninguno es de la revisión vigente. El texto no acumula (1 superado por etapa).
- **Arreglo.** Al planificar una página de documentos verificados como vigentes, el planificador retira los planes de otras revisiones de la misma ruta y perfil (`DurableWorkGraph.RetireSupersededRevisions`). Usa el mismo borrado que la retirada por perfil (`SourceRetirement`) y respeta etapas en curso y recibos sin confirmar. Hay un índice nuevo `work_source(path, profile)`.
- **Coste medido sobre una copia del grafo real.** Retirar una fuente cuesta unos 1 ms (escrituras dispersas en los índices). El atraso actual son 79.811 fuentes: 80–170 s en total.
  - Transacciones de 64 fuentes, peor caso 0,7 s.
  - Máximo de 256 retiradas por página.
  - Las pasadas siguientes vacían el resto.
  - Resultado esperado: de 474.122 a 154.900 nodos pendientes y de 143.299 a 63.499 fuentes.
- **A1b: planes de rutas que ya no están en el catálogo.** Un archivo sale del catálogo por cinco caminos distintos (`DELETE FROM files` en `IndexStore` y la pérdida de carpetas). En vez de engancharse a cada uno, la planificación multimedia concilia «rutas planificadas ⊆ catálogo» como ya hacía la recuperación del grafo:
  - pasa por un turno de mantenimiento;
  - lleva un cursor durable `work_retirement_cursor`;
  - revisa 8 páginas de 256 rutas por pasada y retira como máximo 256 planes por página;
  - el cursor queda en la última ruta retirada por completo.
- **A1b sobre la copia real (tras A1).** Retira 16.374 fuentes en 42 s en total. Sin el límite por página, una carpeta borrada producía una página de 8,4 s.
- **Resultado conjunto A1 + A1b.** Nodos pendientes de 474.122 a 89.484 (el trabajo de texto vigente) y fuentes de 143.299 a 47.165.

## A5: causa raíz y medición (pendiente de decisión)

**Recorrido.** `MainWindow.RunStorageCompactionMaintenance` → `CatalogCoordinator.ContinueStorageCompactionAsync` → `IndexStore.CompactCatalogAsync` y `DerivedRetention.CompactDatabases` → `CompactWalAndPages`.

**Causas.**
1. `CompactWalAndPages` solo recupera páginas con `incremental_vacuum`, que exige `auto_vacuum=INCREMENTAL`. Las pasadas en segundo plano usan `allowFullVacuum:false`. Todas las bases del perfil tienen `auto_vacuum=0`: `EnableIncrementalAutoVacuumOnFreshDatabase` solo actúa en bases nuevas, y solo en el grafo, la caché de embeddings y los trabajos semánticos. El espacio libre no se recupera nunca.
2. `CanRunStorageCompaction` exige `!semanticBusy`. Mientras `v2` vectoriza, la semántica está ocupada casi siempre, así que la pasada apenas corre. Está deducido del código; no hay diagnóstico que lo muestre.
3. `changes.sqlite` y los índices `semantic-native-*` no están en la lista de bases a compactar.

**Coste de la conversión única** (`PRAGMA auto_vacuum=INCREMENTAL; VACUUM`), medido sobre copias:

| Base | Antes | Después | `VACUUM` |
|---|---|---|---|
| `index.sqlite` | 3.027 MB | 1.046 MB | 32,6 s |
| Grafo | 1.083 MB | 815 MB (menos aún tras A1/A1b) | 11,2 s |
| `semantic-native-026000…` | 1.862 MB | 1.514 MB | 19,0 s |
| `pdf-pages` | 256 MB | 190 MB | 2,3 s |
| `changes.sqlite` | 136 MB | 0 MB | 0 s |

En total son unos 65 s una sola vez para recuperar ~2,8 GB. Durante el `VACUUM` de cada base, sus escritores quedan bloqueados; los lectores en WAL siguen funcionando.

**Comprobación de seguridad del `VACUUM`** (copia de `index.sqlite`, 33,6 s):
- 68 búsquedas correctas durante la conversión, la más lenta de 12 ms.
- Un escritor falla con «database is locked» a los 5,5 s.
- Identificadores, rutas y resultados de texto completo idénticos; la comprobación de integridad del índice de texto pasa.
- Las tablas de las que dependen los índices de texto (`files`, `catalog_folders`, `pdf_pages`, `pdf_page_ocr`, `transcript_window`) tienen clave entera, así que conservan sus identificadores.

**Hecho (cuatro commits):**
1. `dc9bc65`: conversión única al arrancar (`SqliteStorageConversion`). Va después de abrir el índice (la búsqueda ya funciona) y antes del diario de cambios, los temporizadores y la semántica. Antes comprueba el disco (2 × datos vivos + 256 MB); si la base está ocupada o falta espacio, lo reintenta en el siguiente arranque. El resultado queda en el informe de arranque.
2. `7644234`: toda base que Scout crea nace con `auto_vacuum=INCREMENTAL`.
3. `e7af065`: la pasada de fondo recupera hasta 64 MB por base en pasos de 2 MB (~0,1 s cada uno; con 8 MB llegaban a 1,3 s). Ya no espera a la semántica; sigue cediendo ante el usuario (`StorageCompactionPolicy`). Sobre una copia, el grafo convertido y con A1 aplicado bajaría de 905 a 372 MB.
4. `6cf2321`: entran en la pasada `changes.sqlite`, `content-hashes.sqlite`, `query-preferences.sqlite` y la caché MFT.

**Pendiente.** Los `semantic-native-*` quedan fuera de la conversión y de la pasada: antes hay que verificar que recortar su registro de cambios de mantenimiento es seguro para el índice semántico. El anterior (1,86 GB, 337 MB libres) solo se lee, así que no crece.

## A3 y A4: retención de versiones instaladas

Ninguna regla decidía cuándo dejaban de hacer falta las versiones anteriores. Las dos instalaciones las conservan a propósito («never delete a previous folder») para poder volver atrás, pero ese mismo motivo solo justifica guardar una.

- **A3, `054a46a`.** Cuando `ServiceRegistration.Commit` ha cambiado el servicio a la carpeta nueva y la ha visto arrancar, `ServicePayload.PruneSuperseded` conserva la carpeta en ejecución y el destino de una vuelta atrás. Ese destino es la carpeta del `ImagePath` anterior o, si no la hay, la más reciente. Retira las demás `payload-<16 hex>` cuyo `owner.sid` es el del usuario. No toca `.invalid-*`, carpetas de otros usuarios ni nada más. Si el cambio de versión falla, no se retira nada.
- **A4, `54e0271`.** Al terminar una instalación correcta del auxiliar, `Installer.PruneBackups` conserva la copia `.previous-*` recién creada (o la más reciente). Retira las demás `.previous-*` y `.failed-*` de ese ámbito con `owner.json` del usuario. Un error de la retirada nunca activa la vuelta atrás de la instalación.
- **Efecto esperado al instalar la 0.13.28.** Recupera unos 1,2 GB del servicio y unos 2,4 GB del auxiliar. Al no haber borrado elevado fuera de la instalación, se hace con el mismo UAC de siempre.

## A5b: el grafo no devolvía su espacio libre (0.13.29, 23-nov)

- Medido: tras retirar planes viejos, el grafo tenía 533 MB libres dentro de 905 MB y siguió igual de 01:50 a 09:14.
- Causa raíz (cadencia): cada pasada de fondo devuelve como mucho 64 MB por base y la siguiente se fijaba siempre a +6 h. 533 MB son unas nueve pasadas: ~50 h con la ventana oculta y sin uso.
- Causa raíz (visibilidad): una pasada que no corrió, que cedió a otro escritor (SQLITE_BUSY aborta el resto del vacuum de esa base) o que terminó no dejaban rastro; no se podía distinguir cuál ocurrió.
- `d61d70f`: cada base informa de lo devuelto, lo que sigue libre y si cedió; Diagnóstico muestra contadores, próxima pasada y el detalle por base. Prueba: Retention.Checks (cesión con 1 MB libre) y Catalog.Checks (resultado por base).
- `ad4b1a9`: `StorageCompactionPolicy.NextDelay`: 2 min mientras una base devolvió páginas y conserva ≥16 MB libres, o cedió; si no, 6 h. Las condiciones de admisión (ventana oculta, sin uso reciente, sin pausa ni consultas) no cambian. Para 533 MB: ~18 min de reposo en lugar de ~50 h.
- Pendiente: confirmarlo en la instalación real con la línea «Compactación de almacenamiento» de Diagnóstico.

## USN: brechas tras suspender el equipo (0.13.29, 23-nov)

- Medido: suspensión 07:48 → reanudación 09:08; a las 09:14, 4 brechas `usn-unresolved`, una por raíz (generaciones consecutivas: un único registro retenido).
- Causa raíz: el cursor durable se queda en el registro retenido (correcto ante reinicios), pero cada sondeo reabría la sesión del servicio y releía desde él con una ventana fija (64 páginas / 2 s). Si el registro que lo ubica queda más lejos, ningún sondeo lo alcanza; al tercero se registraba la brecha en todas las raíces. La prueba «deep backlog» afirmaba esa brecha.
- `c2201fe`: mientras hay un registro retenido, la sesión sigue abierta y la lectura continúa donde se quedó (posición, registros que se arrastran y retenido del servicio). Sin retención la sesión se cierra como antes (no ocupa la segunda plaza del servicio).
- Brecha solo con evidencia: dos sondeos llegan al final del diario sin ubicarlo. Límites: 3 reaperturas desde el retenido o más de 65.536 retenidos. Una sesión que ya no responde se reabre sin registrar `usn-volume-unavailable` ni `usn-read-gap`.
- Pruebas (fallaban antes: 4 sesiones y brecha): retenido a 200 páginas se ubica con 1 sesión; huérfano real → brecha tras dos lecturas hasta el final; sesión perdida → reapertura sin brecha.
- Pendiente: confirmarlo en la instalación real tras una suspensión.

## Búsqueda por significado casi parada (0.13.29, 23-nov)

- Medido: 1.421/15.918 documentos; ~1 documento/min (3,9 fragmentos/s); diagnóstico «Presión de CPU/memoria/GPU observada · lotes <= 1»; sesión de 3.348 s con 520 s activos; embeddings 219 s frente a SQLite 352 s (5.615 guardados de un fragmento).
- Causa raíz 1 (calibración): presupuesto GPU fijo de 1.536 MB y presión al 80 %. El motor nativo (ctx 4096, ubatch 4096, 16 secuencias) reserva 1.511 MB al crear el contexto → presión permanente (lote 1 + 150 ms por lote) y parada ante cualquier pico. `a6fbabe`: el límite sigue la huella del propio motor al cargar (+512 MB o 25 %, nunca por debajo del configurado; `SCOUT_GPU_BYTES` explícito no se eleva); la presión empieza a mitad del margen. Prueba: `Scout.Llama.Checks --budget`.
- Causa raíz 2 (parada definitiva): `SemanticResourceBudgetException` se trataba como error de la pasada → indexación automática desactivada hasta «Indexar / reanudar». `5637a9e`: se reanuda sola a los 5 min (`AutomaticWorkPolicy.ResourceStopped`). Prueba: Scheduling.Checks.
- Causa raíz 3 (esperas): brechas USN recurrentes (10/h sin suspensión) → reconciliación casi continua. Un archivo borrado en una carpeta que el usuario no puede abrir no se podía ubicar nunca. `d2eaf27` (servicio NTFS): «acceso denegado» como el usuario ≠ «ya no existe»; esa carpeta no puede estar en el catálogo → no se retiene. La comprobación sigue impersonando al usuario. Requiere actualizar el servicio (UAC). Prueba: Ntfs.Service.Checks. Hipótesis inferida del código y del patrón; confirmar en Diagnóstico tras instalar.
- Pendiente de medir tras instalar: lotes, ritmo, coste SQLite por lote y consultas del grafo (media 496 ms, máx 25 s). Consulta semántica de 16 s (snapshot_read 14 s) queda aparte.
- Borrado con aprobación: índice del perfil `|v2` anterior (`semantic-native-026000bb…`, 1,95 GB) enviado a la papelera.

## Orden propuesto (cada punto: causa raíz, prueba que falla antes, commit propio)

1. A1 retirada por revisión en el grafo (lo que más trabajo inútil y espacio genera).
2. A5 compactación en reposo (recupera ~2,5 GB sin tocar datos).
3. A3 + A4 retención de versiones en servicio y auxiliar.
4. C2 limpieza de temporales de las pruebas.
5. B y C1: lo decides tú; los borrados de datos los hago solo con tu confirmación por elemento.
