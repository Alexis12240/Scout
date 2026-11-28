# Reglas de continuidad y trabajo para agentes — Scout

Este documento define las reglas obligatorias para cualquier agente que trabaje en este repositorio. Antes de modificar código o responder sobre el estado del proyecto, leer [README.md](README.md) y [docs/ESTADO_ACTUAL.md](docs/ESTADO_ACTUAL.md).

---

## 1. Dónde está la verdad del proyecto

1. **Especificación arquitectónica principal:** [docs/especificacion/Scout_plan.pdf](docs/especificacion/Scout_plan.pdf). Los informes de avance describen evidencia y pendientes; no sustituyen los requisitos del PDF.
2. **Estado vigente y ramas:** [docs/ESTADO_ACTUAL.md](docs/ESTADO_ACTUAL.md) y el código real en las ramas activas. Si un documento fechado entra en conflicto con el código actual, manda el código verificado y debe actualizarse la documentación.
3. **Documentación viva del sistema:** los documentos temáticos en `docs/` listados en [README.md](README.md) (`ARQUITECTURA.md`, `DATOS_E_IDENTIDAD.md`, `EXTRACCION_E_INFERENCIA.md`, `ACTIVACION_Y_BUSQUEDA.md`, `HOJA_DE_RUTA_Y_PROBLEMAS.md`, `DESARROLLO_LOCAL.md`, `DEPENDENCIAS.md`, `CORE01_MATRIZ_PDF.md`).
4. **Archivo histórico (no fuente de verdad):**
   - `historico/`: material anterior a la línea `0.13`. No usar ni rehacer el proyecto desde ahí.
   - `docs/bitacora/`: reportes históricos fechados (`0.13.1`–`0.13.12` y cortes de octubre). Se conservan como evidencia de su momento, no como descripción del estado actual.

---

## 2. Acuerdos de producto y restricciones vigentes

1. **Núcleo NTFS sin elevación obligatoria (actualización 28-nov-2026):** `UnprivilegedNtfsJournal` lee el diario USN como usuario estándar (`FSCTL_READ_UNPRIVILEGED_USN_JOURNAL` + `OpenFileById`), de modo que ni el instalador, ni la reparación, ni el arranque solicitan UAC automáticamente. Se conserva `Scout.Ntfs.Service` (elevado, opt-in desde Preferencias/NTFS) para enumeración directa de MFT, manteniendo la UI WPF siempre sin elevar y el fallback Win32 cuando el journal no sea accesible.
2. **Instalador, panel y actualizaciones (acuerdo 28-oct-2026 y evolución `0.13.x`):**
   - `Scout.Setup` integra el diseño v3.5, el motor transaccional `Scout.Setup.Core` y el flujo de descarga firmada + «Reiniciar y actualizar» (`UpdaterWindow` + `--update`) bajo acción explícita del usuario.
   - **Prohibido implementar un actualizador automático silencioso** que descargue o instale versiones en segundo plano sin confirmación del usuario.
3. **Preservación de datos del usuario:**
   - Conservar siempre índices, modelos, dimensiones (`256D` por defecto), preferencias (`settings.json`), checkpoints, perfiles y originales.
   - **No** cambiar modelo ni dimensiones para disfrazar fallos de coordinación, UI o ranking.
   - **No** borrar índices antiguos (`B1`–`B5` en [INVENTARIO_RESTOS_2026-11-22.md](docs/INVENTARIO_RESTOS_2026-11-22.md)) ni ejecutar backfills/migraciones de vectores entre versiones sin autorización explícita del usuario.
   - **No** tocar `%LOCALAPPDATA%\Scout` ni cerrar/reemplazar la instalación viva salvo petición expresa (para pruebas aisladas usar `--data-directory <ruta-temporal>`).
   - Para cerrar una instancia propia por línea de comandos, usar `Scout.exe --exit` (cierre normal y drenado); no matar el proceso abruptamente.
4. **Trabajo multiagente y ramas:**
   - Está autorizado trabajar con múltiples agentes y worktrees siempre que se coordine la propiedad de archivos y se verifique la integración del conjunto (especialmente `MainWindow`, `App.xaml`, `UiStrings.cs`, `Shared/`, `Scout.slnx`).
   - Cada cambio debe conectarse a un recorrido productivo real y respetar las fronteras de `Scout.Core` (sin acoplar lógica de negocio a controles WPF).
5. **Privacidad y pruebas:**
   - **No** debilitar barreras de identidad, acceso (`ContentAccessPolicy`) o permisos para hacer pasar pruebas en entornos portables.
   - Distinguir siempre entre: comprobaciones portables, compilación cruzada, pruebas de escritorio (`-IncludeDesktop`) y aceptación física en Windows real. No presentar una compilación ni una suite aislada como `CORE01` terminado.
   - Evitar que evidencias o logs con datos personales (`.evaluation/`, `docs/qa-*`) entren en Git.

---

## 3. Arquitectura objetivo (`Scout_plan.pdf`) — recordatorio de trazabilidad

Cada bloque estructural debe mantener trazabilidad contra [docs/CORE01_MATRIZ_PDF.md](docs/CORE01_MATRIZ_PDF.md):
- **Capítulo 3:** supervisor responsable de planificación, políticas, recursos y salud; 6 coordinadores (`Search`, `Catalog`, `Extraction`, `Inference`, `Persistence`, `Maintenance`) con propiedad explícita del estado, mensajes tipados, canales acotados y fallos supervisados.
- **Capítulo 4:** scheduler DAG durable con dependencias, costes, prioridades, equidad, presupuestos, leases, checkpoints y fronteras de confirmación por almacén.
- **Capítulos 5–10:** catálogo NTFS/MFT/USN + fallback Win32, identidad fuerte e invalidación mínima, recuperación híbrida/ranking calibrado, perfiles versionados y worker nativo, multimedia con evidencia navegable.
- **Capítulos 11–13:** separación efectiva de WPF, contratos mantenibles, integración coherente y aceptación funcional real en Windows.

> Nota: El capítulo 2 del PDF contiene un snapshot histórico; contrastarlo siempre con el código real antes de asumir que una capacidad falta.

---

## 4. Cómo documentar al trabajar en Scout

- **No crear nuevos archivos `.md` dispersos por cada fix o sesión** en la raíz ni en `docs/`.
- **Actualizar el documento canónico correspondiente** según la guía de [README.md](README.md#dónde-debe-documentarse-cada-cambio):
  - Estado de versión / ramas / integración → [docs/ESTADO_ACTUAL.md](docs/ESTADO_ACTUAL.md).
  - Cambios técnicos de módulo → `ARQUITECTURA.md`, `DATOS_E_IDENTIDAD.md`, `EXTRACCION_E_INFERENCIA.md` o `ACTIVACION_Y_BUSQUEDA.md`.
  - Fallos reportados, mediciones pendientes o ideas futuras → [docs/HOJA_DE_RUTA_Y_PROBLEMAS.md](docs/HOJA_DE_RUTA_Y_PROBLEMAS.md).
  - Suites, build o textos UI → [docs/DESARROLLO_LOCAL.md](docs/DESARROLLO_LOCAL.md).
  - Dependencias o `runtime-lock.json` → [docs/DEPENDENCIAS.md](docs/DEPENDENCIAS.md).
- Al documentar cualquier avance o corrección, indicar explícitamente: **qué archivo/componente cambió**, **cómo se conecta en producción**, **cómo se verificó (y con qué alcance)** y **qué brecha queda abierta** si aplica.
