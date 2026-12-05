# Datos, Identidad, NTFS y Mantenimiento de Almacenamiento

Este documento detalla cómo Scout almacena sus índices en `%LOCALAPPDATA%\Scout`, cómo descubre cambios mediante NTFS (MFT/USN) y Win32, cómo garantiza identidad e invalidación mínima, y cómo compacta y retiene sus bases SQLite.

---

## 1. Inventario de almacenes consolidados por dominio en `%LOCALAPPDATA%\Scout`

Todas las bases nuevas nacen con `PRAGMA journal_mode=WAL;` y `auto_vacuum=INCREMENTAL` (`7644234`, verificando `PRAGMA journal_mode;` antes de mutar). Las bases heredadas (`~11` archivos `.sqlite` previos a la consolidación) se migran de forma automática, atómica e idempotente mediante `StorageDomainMigration.MigrateDirectory` (`catalog.sqlite`, `media.sqlite`, `preferences.sqlite`, manteniendo intactos en solo lectura los almacenes `semantic-native-*.sqlite` y `semantic.sqlite`), comprobando espacio en disco, WAL no bloqueante en arranque (`InitializeIndexCore` solo lectura sobre `index.sqlite` hasta completar migración), `PRAGMA integrity_check`, `foreign_key_check`, conteo exacto de filas y archivando legados verificados como `.bak`.

| Archivo / Dominio | Dueño principal | Tablas clave y función |
|---|---|---|
| `catalog.sqlite` (`ScoutStoragePaths.Catalog`) | `IndexStore` / `DurableWorkGraph` / `ChangeJournal` / `ResumableFileHashStore` / `ScopedMftDiscovery` | Catálogo `files` + `search` (FTS5 `unicode61 remove_diacritics 2`), identidad fuerte (`catalog_*`), diario USN/eventos (`change_*`), hashes reanudables (`file_hash_*`), semillas MFT (`discovery_*`), planificación textual (`text_planning_state`, `text_planning_known` solo `Unavailable`) y estado operativo único (`work_source` con `content_version`, `characters`, `input_plan_json`, `work_node`, `work_edge`, `work_outbox`, `work_schedule`, `work_dispatch_order`, `work_profile_cursor`, `work_session`, `work_scheduler_meta`). |
| `media.sqlite` (`ScoutStoragePaths.Media`) | `PdfPageTextStore` / `TranscriptStore` / `MultimodalStore` | Texto y OCR por página (`pdf_sources`, `pdf_pages`, `pdf_fts`, `pdf_page_ocr`, `pdf_legacy_ocr_archive`), ventanas de voz (`transcript_window`, `transcript_fts`, `transcript_legacy_archive`), publicación multimedia (`media_documents`, `media_units` `256D`, `media_cache`, `pdf_progress`, `media_timeline`, `pdf_ocr_pending`, `derived_revision`, `derived_source_proof`). |
| `semantic-native-<sha256>.sqlite` (+ `.sq8.cache`) | `SemanticStore` | Vectores `256D` del perfil nativo activo, documentos, pendientes, `SemanticEmbeddingCache` (límite lógico 64 MiB, LRU por `rowid`) y snapshot/caché SQ8 mmap. Los índices anteriores se conservan intactos en solo lectura. |
| `semantic.sqlite` (legado) | `SemanticStore` (solo lectura) | Índice FP32 PyTorch heredado; se conserva bit a bit sin modificar. |
| `preferences.sqlite` (`ScoutStoragePaths.Preferences`) | `QueryAffinityStore` | Historial opt-in acotado a 90 días para reordenación de cabecera por afinidad de consulta (con remapeo automático de `scope` `index.sqlite → catalog.sqlite` al migrar). |
| Archivos legados compatibilidad / tests aislados | `SemanticJobStore` / `IndexStore` | `SemanticJobStore` (`semantic-jobs.sqlite`) permanece solo para compatibilidad con fixtures aislados y migración; en producción (`Scout.App`, `jobs: null`), toda la cola, progreso por fragmentos, reintentos, pausas y salud operativa viven en `DurableWorkGraph` dentro de `catalog.sqlite`. |
| Archivos JSON / JSONL | `ScoutSettings` / recibos | `settings.json`, `ntfs-preparation.json`, `shortcut-health-v1.json`, `shortcut-last-tap.json`, `storage-snapshot-v1.json`, `search-metrics-v1.json`, `last-search-error.json`, `app-failures-v1.jsonl`. |

---

## 2. Descubrimiento NTFS (MFT + USN) y fallback Win32

```mermaid
flowchart LR
    SVC["Scout.Ntfs.Service + scout_identity.dll\n(FSCTL_ENUM_USN_DATA / READ_USN_JOURNAL V2)"]
    PUMP["NtfsChangePump + NtfsRecordScope\n(Lectura continua con registro retenido + backoff)"]
    WIN32["Enumeracion Win32 + FileSystemWatcher\n(Reconciliacion autoritativa + fallback)"]
    JRN["ChangeJournal (changes.sqlite)\nWatermark durable + change_integrity_gaps"]
    CAT["CatalogCoordinator -> IndexStore\n(Lotes 512 rutas, ConfirmedMissing por ancestro)"]

    SVC --> PUMP --> JRN
    WIN32 --> JRN
    JRN --> CAT
```

### Reglas y garantías vigentes
- **Diario USN sin elevación por defecto (`UnprivilegedNtfsJournal` + `NtfsRuntimeCoordinator`):** al iniciar o instalar ya **no solicita UAC** para NTFS (`4e0ca90`, `ba100c0`). `UnprivilegedNtfsJournal` abre un handle de carpeta sin privilegios y lee `FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` + `OpenFileById`, reconstruyendo nombres desde `INtfsCatalogNames` (ruta actual si existe, ruta catalogada por NTFS ID si fue borrado/renombrado, o subárbol si desapareció una carpeta). `NtfsSources` intenta primero el broker elevado si ya está instalado, luego handle de volumen, y si no `UnprivilegedNtfsJournal`. El servicio elevado (`Scout.Ntfs.Service`, para enumeración directa MFT) sigue disponible como **opt-in** desde Preferencias → NTFS.
- **MFT/USN + Win32:** cuando el servicio opt-in está activo, `ScopedMftDiscovery` acelera el descubrimiento inicial cediendo entre raíces; en el barrido Win32 (`IndexStore.DirectoryEntries`), `EnumerateCatalogEntriesBatch` usa `FindFirstFileExW` (`FindExInfoBasic` + `FIND_FIRST_EX_LARGE_FETCH`, con fallback POSIX) para obtener atributos, fecha UTC y tamaño en una sola llamada de sistema por directorio manteniendo la reconciliación autoritativa para rutas completas, ACLs, hard links y ausencias.
- **USN por alcance y continuidad tras suspensión:** `NtfsRecordScope` evita que cambios fuera de las raíces generen brechas innecesarias; un borrado en una carpeta sin acceso del usuario no queda retenido (`d2eaf27`). Cuando un registro queda retenido en un backlog profundo (p. ej. al reanudar tras suspensión), `NtfsChangePump` mantiene la sesión abierta hasta ubicarlo en lugar de declarar `usn-unresolved` prematuramente (`c2201fe`).
- **Confirmación segura de eliminaciones (`245ae7b`):** al desaparecer un árbol completo de carpetas, `ConfirmedMissing` sube hasta el ancestro existente más cercano dentro de la raíz para confirmar el borrado sin lanzar `DirectoryNotFoundException` por cada archivo hijo; si falta la raíz completa (unidad desconectada), nunca purga.
- **Prioridad de mantenimiento (`CatalogRefreshPolicy`):** si todas las raíces tienen evidencia USN continua sin errores recientes, se evita el barrido completo cada 5 minutos y se conserva una auditoría de cobertura cada 24 h.

---

## 3. Identidad fuerte, hashes reanudables e invalidación mínima

1. **Separación de capas:**
   - **Volumen e instancia:** `volume_instance_id` + `file_instance_id` (File ID nativo + creación/serial) + `location_id` (ruta/hard link).
   - **Revisión y época:** `(stamp, bytes, content_epoch)` + token nativo de handle (`WindowsHashSource`: identidad + `ChangeTime` + `USN` sin hidratar placeholders en la nube).
   - **Prueba de contenido (`ResumableFileHashStore`):** calcula SHA-256 en quanta de **16 MiB** (`CheckpointSha256`) fuera de locks de persistencia. Si el archivo cambia de revisión en medio de un hash largo, reinicia sin mezclar prefijos; al terminar confirma con `PreparedSourceProof` vía CAS.
2. **Permisos y recuperación de integridad:**
   - `ContentAccessPolicy` verifica lectura desde el descriptor de seguridad sin abrir el contenido del archivo (`f2c5c0f`).
   - Ante una brecha real de integridad (`change_integrity_gaps`), `IndexStore.IntegrityRecovery` observa los tokens de revisión nativos sin leer cuerpos (`3f18ef7`): solo los archivos con token distinto o ausente archivan su versión previa en `catalog_integrity_history`, incrementan `content_epoch` y se marcan para reextracción.
3. **Invalidación selectiva en movimientos y renombres:**
   - `MediaRelocationMaintenance` (dominio del supervisor de fondo) y `TextWorkPlanner` verifican identidad + prueba SHA-256 completa + ausencia de ambigüedad global (hard links o historias competidoras).
   - **PDF al renombrar:** si el nombre/título cambia, se retiran solo `pdf_text` y `pdf_ocr` (cuyo input incluye el título), conservando `pdf_visual`, páginas nativas y caché exacta de vectores que coincidan. Si solo cambia la carpeta con el mismo título, conserva toda la cobertura.
   - **Transcripciones ASR al mover:** `TranscriptStore.RelocateVerified` solo traslada ventanas modernas (`validated_origin=1`) ligadas a prueba SHA-256 completa; si faltan pruebas o hay mezcla histórica (`validated_origin=0`), rebobina el cursor ASR a 0 de forma segura sin perder vectores previos reutilizables.

---

## 4. Retención de planes y compactación en reposo

- **Retiro en el grafo (`A1` / `A1b`):** al planificar documentos vigentes, `DurableWorkGraph.RetireSupersededRevisions` retira automáticamente planes de revisiones superadas de la misma ruta/perfil y un barrido con cursor (`work_retirement_cursor`) retira planes de rutas que ya salieron del catálogo, respetando nodos `running` y recibos sin confirmar.
- **Compactación incremental (`A5` / `A5b`):** `StorageCompactionPolicy` corre cuando la ventana está oculta, sin uso reciente ni consultas activas (sin bloquearse si la semántica está ocupada). Recupera hasta 64 MB por base en pasos de 2 MB (`incremental_vacuum`); mientras quede backlog ≥ 16 MB libres o ceda por `SQLITE_BUSY`, reprograma en **2 minutos** (y 6 horas cuando está limpia).
- **Fuente única de verdad (#5):** el pipeline textual usa DAG de 2 etapas (`embedding` → `publish`) en `DurableWorkGraph` (`catalog.sqlite`), con columnas en línea en `work_source` (`content_version`, `characters`, `input_plan_json`) y `text_planning_known` limitado a filas `Unavailable` (reutilizando pendientes y cursors desde `DurableWorkGraph`). En producción `Scout.App` (`jobs: null`), `StatusHealth`, `Diagnostics`, `SemanticSearch`, `TextWorkPlanner` y `MediaWorkPlanner`/`MediaUnitExecutor` leen pausa, sesiones, cursores, errores pendientes y progreso exclusivamente de `DurableWorkGraph`.
- **Lecturas sin contención (`7f82240`, `104fc1e`, `6c08083`):** las búsquedas de filas caducadas o huérfanas en `DurableWorkGraph`, `IndexStore`, así como `ChangeJournal.SnapshotAsync` y `ReconciliationEvidenceAsync`, se ejecutan en lecturas WAL diferidas sin `writer lock` y solo toman transacciones cortas para borrar por lotes verificados (`DerivedRetention.PruneWorkAndJobTables` separada de la compactación de 30 días de `catalog_revision`).
- **Retención de instalaciones (`A3` / `A4`):** `ServicePayload.PruneSuperseded` y `Installer.PruneBackups` conservan únicamente la versión activa y una copia inmediatamente anterior (para rollback) en `Program Files\Scout NTFS` y `Program Files\Scout Keyboard`.
