# Reglas de continuidad y trabajo para agentes — Scout

Antes de modificar código o responder sobre el estado del proyecto, lee [README.md](README.md) y [docs/ESTADO_ACTUAL.md](docs/ESTADO_ACTUAL.md).

## 1. Fuentes de verdad

- **Especificación y trazabilidad:** [docs/especificacion/Scout_plan.pdf](docs/especificacion/Scout_plan.pdf) y [docs/CORE01_MATRIZ_PDF.md](docs/CORE01_MATRIZ_PDF.md). El capítulo 2 del PDF es un snapshot histórico: contrástalo siempre con el código real antes de asumir que falta una capacidad.
- **Código vs. documentos fechados:** si un documento entra en conflicto con el código verificado en ramas activas, manda el código y debe actualizarse la documentación.
- **Archivo histórico (no fuente de verdad):** no reutilizar ni rehacer trabajo desde `historico/` ni tomar `docs/bitacora/` como estado vigente.

## 2. Restricciones de producto e invariantes

1. **Sin elevación obligatoria:** ni el instalador, ni la reparación, ni el arranque deben solicitar UAC automáticamente. La UI WPF corre siempre sin elevar; `Scout.Ntfs.Service` es opt-in y se mantiene el fallback Win32.
2. **Sin actualizaciones silenciosas:** **prohibido** implementar un actualizador automático en segundo plano que descargue o instale versiones sin confirmación explícita del usuario.
3. **Preservación de datos del usuario:**
   - Conservar índices, modelos, dimensiones (`256D` por defecto), `settings.json`, checkpoints, perfiles y originales; no cambiar modelo ni dimensiones para disfrazar fallos de coordinación, UI o ranking.
   - **No** borrar índices antiguos (`B1`–`B5` en [INVENTARIO_RESTOS_2026-11-22.md](docs/INVENTARIO_RESTOS_2026-11-22.md)) ni ejecutar backfills/migraciones de vectores sin autorización explícita.
   - **No** tocar `%LOCALAPPDATA%\Scout` ni cerrar/reemplazar la instalación viva salvo petición expresa: usar `--data-directory <ruta-temporal>` para pruebas y `Scout.exe --exit` para cierres ordenados (no matar el proceso abruptamente).
4. **Fronteras y trabajo multiagente:** respetar la separación de `Scout.Core` (sin acoplar lógica de negocio a controles WPF), conectar cada cambio a un recorrido productivo real y coordinar archivos compartidos calientes (`MainWindow`, `App.xaml`, `UiStrings.cs`, `Shared/`, `Scout.slnx`).
5. **Privacidad y rigor en pruebas:**
   - **No** debilitar `ContentAccessPolicy` ni barreras de identidad o permisos para hacer pasar pruebas portables.
   - Distinguir siempre entre comprobaciones portables, compilación cruzada, pruebas de escritorio (`-IncludeDesktop`) y aceptación física en Windows real; no presentar una compilación ni una suite aislada como `CORE01` terminado.

## 3. Documentación

- **No crear archivos `.md` dispersos por sesión o fix** en la raíz ni en `docs/`; actualizar el documento canónico según [README.md](README.md#dónde-debe-documentarse-cada-cambio).
- Al documentar un cambio, indicar: **qué archivo/componente cambió**, **cómo se conecta en producción**, **cómo se verificó (y con qué alcance)** y **qué brecha queda abierta** si aplica.
