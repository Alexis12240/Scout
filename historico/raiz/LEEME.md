# Scout CORE01 · Windows x64

El desarrollo vigente está en este árbol. Lee [Estado actual y pendientes](docs/ESTADO_ACTUAL.md) para continuar: centraliza la operación, el cierre de CORE01 y la clasificación de los documentos históricos.

CORE01 sigue abierto. El último balance estimó un 60% de entrega funcional; es una estimación de ingeniería, no una tasa de búsquedas correctas. Transparencia, ranking, aceptación multimedia, continuidad y distribución conservan pendientes.

## Ejecutar y compilar

- Candidata cotidiana actual: `candidates/core01/Scout.exe`, con datos en `%LOCALAPPDATA%\Scout`.
- Prueba aislada: `powershell -NoProfile -File tools/Start-Core01.ps1`. Usa `.evaluation/core01-data`; sus preferencias e índices son distintos.
- Publicar candidata: `powershell -NoProfile -File tools/Build-Core01.ps1`.
- Generar instalador: `powershell -NoProfile -File tools/Build-Core01Installer.ps1`.

Antes de publicar, salir desde la bandeja y esperar el cierre de los workers. Respaldar las bases cerradas antes de probar migraciones con datos habituales. No borrar índices, modelos ni checkpoints para cambios de documentación, interfaz o ranking.

## Documentos de referencia

- [Estado vigente y lista de cierre](docs/ESTADO_ACTUAL.md).
- [Balance del alcance](docs/CORE01_BALANCE_2026-10-21.md).
- [Evidencia inicial de implementación](docs/CORE01_IMPLEMENTACION_2026-10-20.md), con secciones históricas señaladas desde Estado actual.
- [LEEME original 0.11.1](docs/historico/LEEME_0_11_1.md), conservado como historial. Sus enlaces relativos corresponden a su ubicación original.

La ejecución actual utiliza worker nativo; las instrucciones históricas de Python/PyTorch no describen el camino principal de CORE01. Las herramientas de evaluación y algunos runtimes de `.evaluation` siguen activos: no tratar toda esa carpeta como basura temporal. La distribución autosuficiente continúa abierta.
