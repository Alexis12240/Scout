# Material histórico de Scout

Separado el 16 de noviembre de 2026, con Scout en 0.13.12. Todo lo que hay aquí
es anterior a la línea 0.13 o pertenece a flujos retirados. El producto, sus
pruebas y sus herramientas vigentes no referencian nada de esta carpeta: puede
archivarse en otra rama o repositorio, o eliminarse, sin afectar la compilación.

Los archivos se movieron con `git mv`, así que conservan su historial.
La estructura refleja la ubicación original.

| Carpeta | Contenido | Ubicación original |
| --- | --- | --- |
| `raiz/` | Scripts del instalador antiguo (PowerShell/VBS, semántica con Python), `COMPILAR.ps1`, `COMPILAR_INSTALADOR.ps1`, `LEEME.md` de CORE01, `design-qa.md` y la bitácora `RETOMAR_EN_CODEX` hasta 0.13.12 | raíz del repositorio |
| `installer/` | Guiones NSIS `Scout.nsi` y `Scout.Core01.nsi` | `installer/` |
| `semantic/` | Verificación e instalación del runtime Python/PyTorch | `semantic/` |
| `tests/` | `Installer.Checks.ps1` y `Prerequisites.Checks.ps1`, que prueban los scripts anteriores | `tests/` |
| `tools/` | Herramientas heredadas de candidatas CORE01, sección 1, empaquetado para ChatGPT, comparativas de motores y scripts `.ps1`/`.py` reemplazados por `Scout.Build` y `Scout.ChecksRunner` | `tools/` y `tests/` |
| `docs/` | Informes, validaciones, objetivos y cambios de 0.2 a 0.12, evidencia de la continuidad de nube, capturas de feedback y propuestas de identidad | `docs/` |

Los scripts de `raiz/` se llaman entre sí con rutas relativas a la raíz original;
para ejecutarlos habría que restaurar esa disposición.

## Lo que no se movió aunque es antiguo

- `semantic/embedding_worker.py`: lo siguen referenciando `Scout.App.csproj`
  (opción `ScoutIncludePythonReference`) y dos proyectos de prueba.
- `docs/CORE01_*` conservados: `AGENTS.md` los cita como contexto de estado.
