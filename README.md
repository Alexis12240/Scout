# Scout

Buscador y lanzador local para Windows x64: interfaz WPF, catálogo propio sobre NTFS (con fallback Win32), extracción multimodal, búsqueda híbrida léxica/semántica local y navegación a evidencias en documentos, audio y video.

> **Estado vigente (corte 12 de diciembre de 2026):**
> - **Línea principal (`main`):** `0.13.54-alpha.20261212` (repositorio abierto bajo licencia Apache 2.0: consolidación SQLite por dominio, núcleo NTFS/USN sin elevación por defecto, motor nativo `llama.cpp` + Whisper Vulkan + PDFium CPU-first, canal público multicanal estable/beta/alfa y resoluciones de las issues `#14–#28`).
> - **Canal público (`Alexis12240/Scout-releases`):** metadatos firmados RSA-PSS (`channels/preview.json` y `channels/stable.json`).
> - `CORE01Accepted=false` — la aceptación completa a largo plazo en Windows real frente a `Scout_plan.pdf` sigue en progreso.

---

## Mapa del repositorio

- `src/Scout.Core/`: núcleo de dominio sin dependencias WPF (coordinadores, supervisores, scheduler DAG, almacenes SQLite, ranking/búsqueda híbrida, extractores, políticas).
- `src/Scout.App/`: interfaz WPF (`MainWindow`, vistas, visores de evidencia, mascota, preferencias, adaptadores de producción).
- `src/Scout.Ntfs.Service/` y `native/scout_identity/`: servicio Windows privilegiado (SYSTEM) y librería Rust (`scout_identity.dll`) para enumeración MFT, diario USN e identidad física V2.
- `src/Scout.KeyBridge/` y `src/Shared/`: auxiliar protegido (`RID 12288`) para captura de tecla Windows y concesión de foco (`RegisterHotKey` F13–F24 / `WM_HOTKEY`), más contratos compartidos.
- `src/Scout.Setup.Core/` y `src/Scout.Setup/`: motor transaccional por manifiesto SHA-256, panel de instalación, `--update` y desinstalador.
- `semantic/`: contratos de modelo (`model-lock.json`) y runtime nativo fijado (`runtime-lock.json`), más el script de referencia Python (`embedding_worker.py`, excluido de la edición normal).
- `tools/`: herramientas C# ejecutables (`Scout.Build`, `Scout.ChecksRunner`, `Scout.Package`, `Scout.ReleaseChannel`, `Scout.Maintenance`), validación portable (`Validate-Core01Portable.py`), preparación de runtime (`Prepare-Core01Runtime.py`), empaquetado (`Prepare-ScoutPublicArchive.py`) y evaluador (`evaluation/benchmark.py`).
- `tests/`: 81 suites/proyectos por dominio.
- `docs/`: documentación viva del sistema, especificación (`especificacion/Scout_plan.pdf`), matriz CORE01, licencias (`licenses/`) y bitácora de entregas (`bitacora/`).
- `historico/`: archivo previo a la línea `0.13` separado del flujo actual (ver [historico/LEEME.md](historico/LEEME.md)).

---

## Índice de documentación

| Documento | Qué cubre | Cuándo leerlo o actualizarlo |
|---|---|---|
| [AGENTS.md](AGENTS.md) | Reglas operativas, acuerdos vigentes y protocolo para agentes | Al iniciar cualquier sesión o cambiar reglas de trabajo |
| [docs/ESTADO_ACTUAL.md](docs/ESTADO_ACTUAL.md) | Foto actual: versión instalada, ramas, último integrado y pendientes | Al iniciar/cerrar un bloque, release o integración de rama |
| [docs/ARQUITECTURA.md](docs/ARQUITECTURA.md) | Procesos, privilegios, supervisores, 6 coordinadores y scheduler DAG | Al mover responsabilidades, coordinadores, colas o fronteras WPF/Core |
| [docs/DATOS_E_IDENTIDAD.md](docs/DATOS_E_IDENTIDAD.md) | Bases SQLite, NTFS/MFT/USN, hashes reanudables, retención y compactación | Al modificar esquemas, cursores, locks, identidad o mantenimiento de disco |
| [docs/EXTRACCION_E_INFERENCIA.md](docs/EXTRACCION_E_INFERENCIA.md) | Extractores (texto/PDF/imagen/OCR/ASR), worker nativo `llama.cpp`, caché y GPU | Al tocar lectores, `llama.cpp`, `whisper.cpp`, OCR, perfiles o políticas GPU |
| [docs/ACTIVACION_Y_BUSQUEDA.md](docs/ACTIVACION_Y_BUSQUEDA.md) | Arranque, `Scout.KeyBridge`, pipeline de búsqueda, RRF, comandos y visores | Al cambiar atajos/foco, ranking, filtros, comandos diarios o visores |
| [docs/cristal/](docs/cristal/README.md) | Guías del rediseño visual (cristal, tintes, movimiento, menús, instalador): meta, medidas y fórmulas propuestas | Al cambiar la apariencia, los efectos o las animaciones de la interfaz |
| [docs/HOJA_DE_RUTA_Y_PROBLEMAS.md](docs/HOJA_DE_RUTA_Y_PROBLEMAS.md) | Pendientes a futuro, diseños propuestos y problemas reportados/abiertos | Al abrir/cerrar un bug reportado, investigación o meta de producto |
| [docs/DESARROLLO_LOCAL.md](docs/DESARROLLO_LOCAL.md) | Compilación (`Scout.slnx`), herramientas `Scout.Build` / `Scout.ChecksRunner` y pruebas | Al añadir proyectos, suites o cambiar reglas de compilación |
| [docs/TRADUCCIONES.md](docs/TRADUCCIONES.md) | Base única de traducciones ES/EN (`translations.json`), flujo e inventario completo | Al añadir o ajustar textos de UI, instalador, errores o identificadores |
| [docs/DEPENDENCIAS.md](docs/DEPENDENCIAS.md) | Paquetes NuGet, runtime nativo fijado (`runtime-lock.json`) y licencias | Al actualizar paquetes, versiones de `llama.cpp`/Poppler/FFmpeg/Whisper/VAD |
| [docs/CORE01_MATRIZ_PDF.md](docs/CORE01_MATRIZ_PDF.md) | Trazabilidad formal P01–P26 contra [Scout_plan.pdf](docs/especificacion/Scout_plan.pdf) | Al cerrar o avanzar requisitos estructurales del plan maestro |
| [docs/DISENO_SCOUT.md](docs/DISENO_SCOUT.md) | Identidad visual, paletas, tipografía e invariantes de controles WPF | Al crear o ajustar páginas, controles o animaciones de UI |
| [docs/POLITICA_DISPOSITIVO_SEMANTICO.md](docs/POLITICA_DISPOSITIVO_SEMANTICO.md) | Selección determinista CPU / NVIDIA / iGPU Vulkan y transiciones | Al cambiar reglas de dispositivo o energía del motor semántico |
| [docs/SCOUT_ACTUALIZACIONES.md](docs/SCOUT_ACTUALIZACIONES.md) | Canal firmado, descarga verificada (`UpdaterWindow`) e integración `--update` | Al tocar `PublicUpdateChannel`, `Updates.*`, `UpdaterWindow` o `Scout.Setup` |
| [docs/CANAL_PUBLICO_2026-11-13.md](docs/CANAL_PUBLICO_2026-11-13.md) | Custodia de clave RSA-PSS y publicación en `Scout-releases` | Al publicar o firmar una release en GitHub |
| [docs/CORE01_RUNTIME_PORTABLE.md](docs/CORE01_RUNTIME_PORTABLE.md) | Contrato de `runtime/` trasladable y `Prepare-Core01Runtime.py` | Al modificar manifiestos o empaquetado del runtime externo |
| [docs/EVALUADOR_REPRODUCIBLE.md](docs/EVALUADOR_REPRODUCIBLE.md) | Contrato de evaluación offline (`tools/evaluation/benchmark.py`) | Al ejecutar mediciones de calidad (`qrels`, Recall@k, nDCG@k, MRR) |
| [docs/bitacora/LEEME.md](docs/bitacora/LEEME.md) | Archivo histórico de informes por versión (`0.13.1`–`0.13.12`) y cortes previos | Solo consulta histórica (no editar retroactivamente) |

---

## Dónde debe documentarse cada cambio

Todo cambio de código, arquitectura o validación debe dejar actualizada su documentación correspondiente en el mismo bloque de trabajo:

1. **¿Cambiaste el estado de ramas, instalaste una candidata nueva o cerraste/abriste un pendiente de Windows?**
   Actualiza [docs/ESTADO_ACTUAL.md](docs/ESTADO_ACTUAL.md) (y [docs/CORE01_MATRIZ_PDF.md](docs/CORE01_MATRIZ_PDF.md) si avanza un requisito P01–P26).
2. **¿Tocaste coordinadores, supervisores, el DAG, SQLite, extracción, inferencia, búsqueda o `KeyBridge`?**
   Actualiza el documento temático correspondiente (`ARQUITECTURA.md`, `DATOS_E_IDENTIDAD.md`, `EXTRACCION_E_INFERENCIA.md` o `ACTIVACION_Y_BUSQUEDA.md`). No crees un `.md` suelto por cada parche pequeño.
3. **¿Investigaste un problema nuevo, detectaste un cuello de botella o propusiste una mejora futura sin implementar?**
   Regístralo en [docs/HOJA_DE_RUTA_Y_PROBLEMAS.md](docs/HOJA_DE_RUTA_Y_PROBLEMAS.md) (y solo crea un documento de diseño separado si el diseño es extenso, enlazándolo desde allí).
4. **¿Agregaste proyectos, suites de pruebas o dependencias/artefactos nativos?**
   Actualiza [docs/DESARROLLO_LOCAL.md](docs/DESARROLLO_LOCAL.md) o [docs/DEPENDENCIAS.md](docs/DEPENDENCIAS.md).

---

## Compilar y probar en local

Requiere Windows 10/11 x64, .NET SDK 10 (`global.json`), PowerShell 7 (`pwsh`) y Rust x64 MSVC (solo si se recompila `scout_identity.dll`; sin Cargo, usa `-p:ScoutNativeEnabled=false`).

```powershell
# Compilar solución completa (92 proyectos)
dotnet build Scout.slnx -c Release

# Ejecutar suites por defecto (sin ventanas ni datos personales)
dotnet run --project tools/Scout.ChecksRunner -c Release

# Generar paquete instalable ejecutable directo (sin .ps1 ni INSTALAR.cmd)
dotnet run --project tools/Scout.Build -c Release -- setup --out C:\ScoutBuilds\candidata-local
```

> **Regla de datos y Git:** No subir modelos, índices, bases de datos, preferencias, credenciales, binarios compilados ni evidencias con rutas o datos personales (`.evaluation/`, `docs/qa-*`, `bin/`, `obj/` están excluidos en `.gitignore`).
