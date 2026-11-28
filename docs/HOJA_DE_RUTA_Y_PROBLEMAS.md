# Hoja de ruta, pendientes y problemas abiertos

Este documento centraliza qué falta para cerrar la especificación `CORE01` ([Scout_plan.pdf](especificacion/Scout_plan.pdf)), qué diseños futuros existen y qué incidencias o mediciones siguen abiertas.

---

## 1. Brechas de aceptación en Windows real (`CORE01Accepted = false`)

Aunque la batería portable y compilaciones pasan en aislamiento, **ninguna suite sintética sustituye la verificación física en Windows**. Permanecen pendientes:

1. **Reinicio completo y arranque `--background`:** confirmar tras reinicio real del equipo el primer acceso con tecla Windows y verificar que desaparezca el breve destello de Inicio reportado en arranques previos (`0.13.11`).
2. **Línea base de rendimiento y estabilidad en reposo (2–3 h):**
   - Ejecutar el protocolo de medición (documentado en `docs/MEDICION_LINEA_BASE_2026-11-27.md` en el árbol principal) para medir `Names`, `LexicalFirst`, `Lexical`, `Launcher` y `FirstMs` en escenarios S1–S4, así como CPU/RAM/VRAM en reposo tras 10 min oculto (objetivo de experiencia: primera etapa `p95 < 100 ms`).
   - Confirmar en Diagnóstico el comportamiento en uso real de la compactación cada 2 min (`A5b`), la lectura USN continua tras suspensión (`c2201fe`) y el ritmo real de lotes GPU (`a6fbabe`).
3. **MFT/USN de extremo a extremo:** probar en volumen NTFS real con UAC aceptado y rechazado, ACLs reales, servicio tras reinicio, pérdida de diario/gaps reales, archivos con hard links, reemplazo atómico y renombre de árboles.
4. **Evaluación de relevancia y dimensiones (`tools/evaluation/benchmark.py`):** construir corpus humano anotado (`qrels` ES/EN, nombres/código/visual/consultas reservadas) y ejecutar comparación controlada `256D` vs `512D/768D` (y FP32 vs Q8_0) antes de plantear cualquier cambio de dimensiones.
5. **Despliegue y verificación en máquina real tras el corte 28-nov:** probar sobre la instalación real `UnprivilegedNtfsJournal` sin UAC, Whisper Vulkan + Silero VAD + descarga en sitio de modelos (`ModelCatalog` / `ModelsSettings` / `StatusHealth`), `HeifImage` FFmpeg, freeze log (`UiResponsiveness`), los ajustes de diseño único de ventana/botones/mascota en `Scout.Setup`, las tarjetas mini estilo DigUp (`Enter` multi-formato, píldoras, resaltado en código y saltos de audio/video, caché LRU PDF + `SharedWebEnvironment`) y la limpieza `RetireSupersededPending`/`ActivitySummary` en `semantic-jobs.sqlite` (la instalada en captura previa era `0.13.35`).
6. **Validación visual en inglés (`en-US`) en la instalación real:** tras consolidar la arquitectura única (`translations.json` → `UiStrings` + [TRADUCCIONES.md](TRADUCCIONES.md)) y migrar las cadenas mezcladas de `Scout.App`, `Scout.Core`, `Scout.Setup` y `Scout.KeyBridge`, confirmar visualmente en la app instalada todos los recorridos interactivos y errores de runtime.

---

## 2. Diseños propuestos e investigaciones (sin implementar)

| Tema | Documento de referencia | Qué falta / Condición previa |
|---|---|---|
| **Lotes GPU entre documentos (`EmbeddingCoalescer`)** | [DISENO_LOTES_GPU_ENTRE_DOCUMENTOS_2026-11-22.md](DISENO_LOTES_GPU_ENTRE_DOCUMENTOS_2026-11-22.md) | **Implementado y verificado en suites portables** (`K = 4..8`, `12.60 >= 12` entradas/lote). Pendiente medir `docs/min` y equivalencia final `1e-6` sobre el índice `v2` real en Windows RTX 3060. |
| **Rediseño visual paso a paso (chips, `Esc`/`Ctrl+K`, mascota, dictado)** | — | Planificado para *side chat*: simplificar chips de atajo (`Ctrl K`, `Esc`), indicador de progreso en barra compacta (tras limpiar punto `ActivityHalo`) e integrar botón de dictado por voz en el slot liberado. |
| **Compactación segura de `semantic-native-*`** | [INVENTARIO_RESTOS_2026-11-22.md](INVENTARIO_RESTOS_2026-11-22.md) | Verificar que recortar el registro de mantenimiento / activar `auto_vacuum=INCREMENTAL` en los índices vectoriales es seguro antes de incorporarlos al pase automático. |
| **Reutilización de vectores entre versiones de runtime (`v2`)** | — | Evaluar vectores de referencia para reutilizar índices previos compatibles cuando cambie la versión de `llama.cpp`. **Requiere autorización explícita del usuario** (por regla de `AGENTS.md`). |
| **Dictado por voz y panel de procesos** | [INVESTIGACION_VOZ_PROCESOS_2026-11-15.md](INVESTIGACION_VOZ_PROCESOS_2026-11-15.md) | Comparar `whisper.cpp` stream (`tiny`/`base`/`small`) con captura acotada fuera de WPF y diseñar vista virtualizada de procesos de solo lectura antes de implementar. |
| **Aplicaciones y experiencia Raycast/Spotlight adicional** | [bitacora/METAS_PROXIMAS_VERSIONES_2026-11-17.md](bitacora/METAS_PROXIMAS_VERSIONES_2026-11-17.md) | Investigar caso concreto de rutas/accesos de programas huérfanos o apps de Microsoft Store sin `.lnk`; evaluar historial de portapapeles, fragmentos de texto y scripts/extensiones. |
| **Limpieza de datos históricos (`B1`–`B5` y `C1`)** | [INVENTARIO_RESTOS_2026-11-22.md](INVENTARIO_RESTOS_2026-11-22.md) | Decidir elemento por elemento qué datos antiguos conservar o retirar (`semantic-native-8bf3ee…`, `semantic.sqlite` + `semantic-runtime` Python 3.45 GB, caché WebView2, builds en `C:\ScoutBuilds`). Nunca borrar sin confirmación. |

---

## 3. Problemas conocidos e instrumentación pendiente

- **Huecos de instrumentación en `SearchTelemetry`:** `search-metrics-v1.json` guarda una ventana en memoria de 128 muestras que se reinicia en cada arranque, no persiste la etapa `Launcher` (apps/comandos) ni `FirstMs`, y `Interactive` mezcla el debounce de tecleo con trabajo real.
- **Suites condicionadas al entorno Windows:** `Scout.DocumentInspection.Checks` y `Scout.NativePriority.Checks` requieren privilegio de creación de enlaces simbólicos (Modo de desarrollador o elevación) para ejecutar sus casos completos.
- **Limpieza diferida al desinstalar:** el desinstalador (`Scout.Setup --uninstall --detached`) conserva una copia temporal en `%TEMP%\Scout-Uninstall-<id>` con `CleanupDeferred=true` para recuperación.
- **Cierre completo de arquitectura (`Scout_plan.pdf`):** falta unificar la representación en `DurableWorkGraph` para todas las tareas restantes de catálogo/mantenimiento, cerrar los casos históricos sin prueba previa de OCR/ASR y completar el adaptador firmado Authenticode si se distribuye fuera de canal preliminar.

---

## 4. Cómo registrar un problema o propuesta nueva

Cuando aparezca un fallo en uso real o se investigue una optimización:
1. Reproducirlo con evidencia objetiva (commit/versión instalada, trazo, log o `app-failures-v1.jsonl` **sin incluir consultas ni rutas personales**).
2. Añadirlo a la sección correspondiente de este archivo indicando **síntoma observado**, **causa raíz (confirmada o hipótesis)** y **criterio de verificación**.
3. Si requiere un diseño detallado previo a codificar, crear un único archivo `docs/DISENO_<TEMA>_YYYY-MM-DD.md` y enlazarlo desde la tabla de la sección 2.
