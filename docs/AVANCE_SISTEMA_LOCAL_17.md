# Scout local 17: integración del sistema

Nota posterior: la [validación de la sección 1 en local-18](VALIDACION_SECCION_1_LOCAL_18.md) registra pruebas nuevas, integración de Rust y un incidente de aislamiento del evaluador. Las afirmaciones de preservación de originales de este informe corresponden a la integración local-17; no describen toda la sesión de validación posterior.

18 de octubre de 2026, America/Cancun. Coordinación: agente principal `/root`.

La solicitud de abordar la guía se ejecutó en frentes con agentes especializados,
integrando código y comprobando los cruces entre módulos. La [matriz completa](MATRIZ_GUIA_LOCAL_17.md)
recorre los 52 encabezados y las 919 líneas del documento recibido, con responsables,
estado y límites. Un punto registrado como parcial o pendiente no se considera terminado.

## Comportamiento integrado

| Problema | Cambio conectado a producción | Evidencia específica |
|---|---|---|
| Identidad y rutas | Catálogo aditivo de volumen, instancia, ubicación y revisión; identidad ordinaria por handle, fallback conservador, reemplazos y estado offline | [Identidad](VALIDACION_IDENTIDAD_LOCAL_17.md), 29 comprobaciones |
| HTML y cobertura | Texto pasivo sin scripts/estilos, reparación selectiva, perfil/cobertura, offsets UTF-16 y páginas | [Extracción](VALIDACION_EXTRACCION_LOCAL_17.md), 27 comprobaciones |
| Relevancia | Frase completa verificada antes de coincidencias amplias, sin ocultar código ni penalización arbitraria por carpeta; extracto según evidencia | [Relevancia](VALIDACION_RELEVANCIA_LOCAL_17.md), [caso real previo](VALIDACION_CALIDAD_LOCAL_17.md) |
| Espera de texto | Frases exactas se pueden publicar antes de completar la recuperación amplia; cancelación y revisión impiden publicar una fase vieja | Hybrid 32 comprobaciones, incluyendo entrega progresiva |
| Acceso | Raíces, exclusiones, reparse/cloud y permisos actuales; admisión antes del top-k y revalidación al abrir/mostrar | [Seguridad](VALIDACION_SEGURIDAD_LOCAL_17.md), 25 comprobaciones |
| Metadatos de consulta | Longitud/estado textual persistidos e índice cubriente; snapshot de elegibilidad sin conexión SQLite por candidato | [Recuperación](VALIDACION_RECUPERACION_LOCAL_17.md), 19 comprobaciones y medición en copia real |
| Inferencias duplicadas | Single-flight por input exacto/perfil/dimensión/biblioteca; cancelación por consumidor, orden y lotes conservados | [Contratos](VALIDACION_CONTRATOS_LOCAL_17.md), Batch 27 comprobaciones |
| Interrupciones | Cola SQLite por documento, coordinador exclusivo, leases/tokens, checkpoint, retry y revisión vigente | [Trabajos](VALIDACION_TRABAJOS_LOCAL_17.md), Jobs 27 comprobaciones |
| Pausas y recursos | Relojes persistidos de activo/pausa/sueño/espera/calendario/desconocido; límites de payload por cuerpo/lote y un escritor | [Recursos](VALIDACION_RECURSOS_LOCAL_17.md), Scheduling 26 comprobaciones |
| Cambios de archivos | Journal durable con generaciones, cola acotada, gaps y confirmación tras barrido completo; offline nunca confirma una purga | [Eventos](VALIDACION_EVENTOS_LOCAL_17.md), 19 comprobaciones |
| Imágenes y PDF escaneado | OCR opcional de Windows en hijos supervisados, página/bbox y cobertura; idiomas instalados, sin descargar modelos | [Multimedia](VALIDACION_MULTIMODAL_LOCAL_17.md), [aislamiento](VALIDACION_AISLAMIENTO_LOCAL_17.md) |
| Audio y video | Adaptador local FFmpeg/whisper.cpp, hashes y artefactos explícitos, ventanas acotadas, tiempos, cuotas y timeout; requiere configuración y validación | [Multimedia](VALIDACION_MULTIMODAL_LOCAL_17.md); inferencia ASR real pendiente |
| Exclusiones y retención | Cambios explícitos retiran vínculos por documento en todos los perfiles conocidos y jobs; conserva caché compartida y unidades offline | Retention: invariantes de idempotencia, otras ubicaciones/caché, metadatos/evidencia |
| Diagnóstico | p50/p95 por vía, canceladas/fallidas separadas, agregado local sin consultas/rutas/extractos; identidad SHA del binario y vigencia semántica separada de cantidad almacenada | Observability y compilación de preferencias; [manifiesto de publicación](../candidates/local-17/build-manifest.json) |

El orquestador integró los hooks de inicio, watchers, consultas, preferencias,
vista previa, reproducción temporal, limpieza explícita y cierre. Las rutas de
aplicaciones, favoritos, comandos y navegación existentes se conservan.

```mermaid
flowchart LR
  F[Archivos y cambios] --> J[Journal de metadatos]
  J --> C[Catálogo e identidad]
  C --> E[Extracción versionada]
  E --> T[Texto y FTS]
  E --> Q[Cola semántica durable]
  Q --> B[Caché exacta y single-flight]
  B --> V[Vectores del perfil vigente]
  T --> R[Frase y fusión RRF]
  V --> R
  R --> A[Acceso actual y evidencia]
  A --> U[Resultados y vista previa]
  E --> W[OCR en hijo supervisado]
  W --> E
```

## Verificación sobre copias y datos personales

Respaldo con hashes: `C:\Work\active\Scout\backups\2026-10-18_113536`.
La herramienta de respaldo comprueba cierre y mantiene los archivos contra
escritura durante la copia. La restauración independiente abrió copias de las
tres bases y verificó `integrity_check` y `foreign_key_check`.
[Informe de restauración](qa-local-17/backup-restore.json).

La primera migración real en copia conservó **39.653 filas y 760.973.152 caracteres**,
integridad, claves foráneas, alcance del trigger FTS y reapertura idempotente.
[Informe](qa-local-17/migration-copy.json). La optimización posterior de metadatos
se verificó aparte con fixtures y otra copia del mismo corpus; el backfill inicial
de metadatos tomó unos 12,2 segundos en esa copia. No es una reconstrucción FTS
ni generación de vectores, y el tiempo puede variar en el equipo en uso.

La comparación de las tres bases y ambos archivos de preferencias originales
contra el respaldo resultó idéntica por SHA-256 durante esta integración.
[Comprobación](qa-local-17/original-data-unchanged.json). Los experimentos y
migraciones ejecutados aquí utilizaron copias; no se sustituyeron bases personales.

Los cambios previos de `Scout-dev` se conservaron. Hay un snapshot de fuentes
tomado durante el desarrollo en `backups/2026-10-18_113109_local17_sources`;
no se presenta como snapshot anterior a todas las ediciones. La candidata 16 y
la instalación cotidiana permanecen como referencias anteriores.

## Resultado medido y fallos encontrados

La evaluación inicial real de dos consultas detectó un problema que las suites
sintéticas no demostraban: «un error» tardó 111,48 segundos en su primera pasada
y 10,92 segundos en caliente, sin recuperar Mamdani en cien candidatos.
Se conservó ese resultado y se corrigieron causas verificadas; no se reclasificó
como prueba de calidad aprobada.

Después de corregir la recuperación léxica, los dos PDF conocidos se recuperaron
por frase: Mamdani posición 34, PDS posición 36. La repetición textual fue 1,394 s
frente a 2,573 s del registro anterior. La comparación no controla todas las cachés
y no acredita una mejora global. «Contraseña de ignis» sigue sin documento esperado
etiquetado; no se registró ni divulgó el valor de ninguna credencial.

La enumeración de documentos en otra copia pasó de mediana **1751 a 47 ms**,
y el snapshot completo de elegibilidad tomó 60–95 ms. Son etapas específicas,
no velocidad total ni una promesa de p95. La UI también publica primero las frases
verificadas, sin esperar a completar la recuperación amplia.

OCR repetido provocó una access violation nativa al cerrar el proceso de prueba.
Se conservó la reproducción explícita y se cambió el recorrido productivo a un
hijo por extracción. **13 comprobaciones terminaron con código 0**, incluyendo
tres OCR consecutivos y un PDF mediante el `Scout.exe` WPF real. Salida correcta
con hijo que termina en error, nonce alterado, fuente cambiada, timeout y cancelación
no publican texto. El defecto del motor no se considera corregido internamente;
en PDF multipágina el hijo puede fallar y el padre lo informa sin caer.

El diagnóstico de los PDF conocidos encontró texto léxico reparado en versión 1
y vectores bajo la firma anterior sin `:extract:1`. Tener miles de documentos
almacenados no significaba que esos vectores fueran vigentes. La reparación
selectiva de ambos en copia tiene su [informe independiente](VALIDACION_PDF_SELECTIVA_LOCAL_17.md):
se generaron **46 inputs documentales** nuevos (16 Mamdani, 30 PDS), sin reutilizables
exactos entre esos inputs, y dos embeddings de consulta. Ambos documentos quedaron
vigentes bajo el mismo perfil. Para «un error», **Mamdani quedó primero en la fusión**
(34 léxico, 45 semántico); PDS quedó 36 en fusión y fuera de los primeros cien
semánticos. No se fuerza a los dos PDF a ocupar posiciones predeterminadas.

Las dos consultas finales tomaron 20,875 y 5,496 segundos, respectivamente;
son consultas distintas, sin latencia UI ni un estudio de percentiles. El resultado
demuestra un avance del caso conocido, junto con latencia todavía por mejorar.
Se conservaron por SHA lógico las filas ajenas a esos PDF: 39.651 archivos,
19.092 documentos semánticos y 295.737 fragmentos, y los archivos fuente originales
conservaron sus hashes. El proceso de modelo propio terminó. Esto **no implica copiar
la base de prueba sobre la personal** ni haber actualizado ya sus vectores.

## Uso y alcance de la candidata

Salida: `C:\Work\active\Scout\Scout-dev\candidates\local-17\Scout.exe`.
La publicación depende del .NET Desktop Runtime 10 instalado en el equipo;
no incorpora otro motor ni pesos nuevos. El manifiesto identifica fuentes y DLL.

La candidata normal usa las mismas bases personales que las anteriores:
una carpeta de ejecutables distinta no aísla los datos. Su primer arranque aplica
migraciones aditivas y completa metadatos; las reparaciones de extracción son
selectivas. **Actualizar archivos** y **Indexar por significado** son trabajos
distintos: el segundo reutiliza documentos vigentes y procesa inputs pendientes.
No se activa un perfil de embeddings nuevo ni una reconstrucción global.

En Preferencias → Semántica, OCR permanece opcional. Usa idiomas instalados y
límites de tamaño/páginas/píxeles. Audio exige motores y modelo locales elegidos,
con SHA-256/licencia/build configurados; activar el interruptor no instala esos
artefactos ni acredita una transcripción. Video tiene el canal de audio cuando
ASR está disponible; aún no comprende escenas visuales.

## Pendientes que impiden declarar toda la arquitectura terminada

- Calidad humana representativa y objetivos de latencia global: dos consultas no
  sustituyen cien qrels, evaluación reservada o aceptación del usuario.
- F2/F3: inscripción robusta ante clones/reutilización de IDs, auditoría automática
  fuerte con presupuesto, grafo completo de referencias y claims durables por input.
- F4: scheduler multimodal general, outbox ACID común y política automática entre
  sesiones; QA de hibernación física. La cola actual es textual y reanudable.
- F5: USN/MFT opcional; se entrega proveedor base durable, sin elevación de la UI.
- F6: contrato sin título solo experimental e inactivo; chunker estructural/CDC
  no activos. Renombrar en el contrato legacy puede exigir inferencia legítima.
- F7: ASR real con artefactos seleccionados, OCR en PDF mixto, encoder visual/acústico,
  escenas de video, VAD/diarización y validación de idiomas/precisión. CAD/BIM sigue
  siendo una extensión futura, sin inferir mediciones desde embeddings.
- F8: ANN, nuevo autotuning, energía y Rust adicional quedan condicionados a
  necesidad medida; no se introducen por el nombre de la tecnología.
- Seguridad/retención: no hay cifrado de aplicación ni sandbox de kernel/red.
  Caché exacta compartida, historial y respaldos tienen retención; excluir no
  promete borrado físico en SSD/WAL/backups. Temporales tras un crash necesitan TTL.

No hubo publicación remota, instalación sobre la cotidiana, cambio de modelo,
subida del corpus ni eliminación de originales. La activación y aceptación de
interacción real se distinguen de compilar y de ejecutar comprobaciones aisladas.
