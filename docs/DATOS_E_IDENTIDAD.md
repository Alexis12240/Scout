# Datos, Identidad, NTFS y Mantenimiento de Almacenamiento

Este documento detalla cómo Scout almacena sus índices en `%LOCALAPPDATA%\Scout`, cómo descubre cambios mediante NTFS (MFT/USN) y Win32, cómo garantiza identidad e invalidación mínima, y cómo compacta y retiene sus bases SQLite.

---

## 1. Inventario completo de almacenes en `%LOCALAPPDATA%\Scout`

Todas las bases nuevas nacen con `PRAGMA journal_mode=WAL;` y `auto_vacuum=INCREMENTAL` (`7644234`), y las bases heredadas se convierten una sola vez al arrancar (`SqliteStorageConversion`, `dc9bc65`) tras verificar espacio en disco (`2 × datos vivos + 256 MB`). Las estadísticas del planificador SQLite se refrescan periódicamente (`SqlitePlannerStatistics`).

| Archivo | Dueño principal | Tablas clave y función |
|---|---|---|
| `index.sqlite` | `IndexStore` / `FileCatalog` | `files` + `search` (FTS5 `unicode61 remove_diacritics 2`), `catalog_volume`, `catalog_instance`, `catalog_location`, `catalog_revision`, `catalog_content`, `catalog_revision_content` (con índice por `content_id`), `catalog_source_revision`, `catalog_integrity_history`, `catalog_body_history`, `catalog_folders`, `catalog_extraction`. |
| `changes.sqlite` | `ChangeJournal` | `change_clock`, `change_events`, `change_content_events`, `change_gaps`, `change_integrity_gaps`, `change_cursor`, `change_identity`, `ntfs_cursor`, `change_dispatch_cursor`. |
| `index.sqlite.work-graph.sqlite` | `DurableWorkGraph` | `work_node`, `work_edge`, `work_outbox`, `work_owner`, `work_source`, `work_retirement_cursor`. |
| `index.sqlite.work-graph.sqlite.mft.sqlite` | `ScopedMftDiscovery` | Semillas MFT por `(root, file)` y estado de continuación entre raíces. |
| `content-hashes.sqlite` | `ResumableFileHashStore` | `file_hash_checkpoint` (SHA-256 reanudable por quanta de 16 MiB) y `file_hash_publication` (recibo CAS). |
| `index.sqlite.pdf-pages.sqlite` | `PdfPageTextStore` | `pdf_sources`, `pdf_text_continuation`, `pdf_pages` + `pdf_fts` (FTS5 por página), `pdf_page_ocr`, `pdf_legacy_ocr_archive`. |
| `semantic-multimodal.sqlite` | `MultimodalStore` | `media_documents`, `media_units` (vectores `256D`), `media_cache`, `pdf_progress`, `media_timeline`, `pdf_ocr_pending`, `derived_revision`, `derived_source_proof`. |
| `transcripts.sqlite` | `TranscriptStore` | `transcript_window` + `transcript_fts` (FTS5), `validated_origin`, `transcript_legacy_archive`, `derived_source_proof`. |
| `semantic-native-<sha256>.sqlite` | `SemanticStore` | Vectores `256D` del perfil nativo activo, documentos, pendientes, `SemanticEmbeddingCache` (límite lógico 64 MiB, LRU por `rowid`) y snapshot en memoria. |
| `semantic.sqlite` | `SemanticStore` (legado) | Índice FP32 PyTorch heredado; se conserva intacto en solo lectura si el usuario lo tuvo. |
| `semantic-jobs.sqlite` | `SemanticJobStore` | `semantic_job`, `semantic_scheduler`, `semantic_cursor`, `semantic_session`, `semantic_work_contract`, `semantic_work_stage`, `semantic_input_plan`. |
| `query-preferences.sqlite` | `QueryAffinityStore` | Historial opt-in acotado a 90 días para reordenación de cabecera por afinidad de consulta. |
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
- **Lecturas sin contención (`7f82240`, `104fc1e`, `6c08083`):** las búsquedas de filas caducadas o huérfanas en `DurableWorkGraph`, `IndexStore` y `SemanticJobStore`, así como `ChangeJournal.SnapshotAsync` y `ReconciliationEvidenceAsync`, se ejecutan en lecturas WAL diferidas sin `writer lock` y solo toman transacciones cortas para borrar por lotes verificados.
- **Retención de instalaciones (`A3` / `A4`):** `ServicePayload.PruneSuperseded` y `Installer.PruneBackups` conservan únicamente la versión activa y una copia inmediatamente anterior (para rollback) en `Program Files\Scout NTFS` y `Program Files\Scout Keyboard`.
