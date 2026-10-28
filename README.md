# Scout

## Continuidad actual — 28 de octubre de 2026

La consolidación local prepara Scout 0.12.0 con dependencias completas y nombre
unificado. Leer [instalación limpia y límites](docs/INSTALACION_LIMPIA_SCOUT.md).
La desinstalación y sustitución de la aplicación actual siguen pendientes.

Para retomar desarrollo y aceptación en Windows, leer primero
[RETOMAR_EN_CODEX.md](RETOMAR_EN_CODEX.md) y [AGENTS.md](AGENTS.md).
La candidata con panel nativo y mejoras de búsqueda ya se entregó; las 39 etapas
de nube pasaron y la aceptación Windows continúa. La documentación siguiente
incluye instrucciones históricas: el flujo actual del panel es
`tools/Build-ScoutNativeSetup.ps1`.

Buscador local para Windows con interfaz WPF, catálogo propio, búsqueda léxica y semántica y navegación a evidencias en documentos y medios.

**Estado: CORE01 en desarrollo y aceptación pendiente.** Este repositorio conserva fuentes e historial; no representa una release terminada ni incluye los índices personales, pesos o runtimes descargados.

Repositorio de control de versiones: [Alexis12240/Scout](https://github.com/Alexis12240/Scout), privado. El historial anterior se conserva; la línea base CORE01 incorpora el trabajo local acumulado hasta el 21 de octubre de 2026. Compilación de app y servicio NTFS comprobada en Windows con cero errores y advertencias en esa fecha; no acredita aceptación funcional completa.

## Continuar el proyecto

- [Operación y compilación](LEEME.md).
- [Estado actual](docs/ESTADO_ACTUAL.md).
- [Contraste con el plan y criterios de cierre](docs/CORE01_PLAN_CIERRE.md).

El árbol contiene la app, el núcleo, el servicio NTFS, el módulo Rust, las herramientas y las comprobaciones técnicas. Requiere Windows y .NET SDK 10 para compilar los proyectos .NET; el componente Rust y el instalador tienen sus herramientas de preparación propias.

Compilación de fuentes de la app:

```powershell
dotnet build src/Scout.App/Scout.App.csproj -c Release
```

La inferencia y ciertos visores requieren artefactos externos fijados y configuración local. Sus versiones, hashes y herramientas de preparación se conservan en fuentes; la preparación autosuficiente de una máquina nueva sigue pendiente. No se deben copiar preferencias con rutas privadas para simular una instalación reproducible.

## Datos y control de versiones

No añadir modelos, índices, bases de datos, preferencias, credenciales, binarios compilados ni registros de corpus personal. `.evaluation`, `candidates`, `app`, `bin`, `obj` y descargas nativas quedan fuera del versionado. Las evidencias locales excluidas se conservan en el equipo.

Los informes históricos describen la compilación y el momento que documentan. Las capturas de feedback ya presentes en el historial se conservan como documentación técnica; este repositorio se publica inicialmente como privado.

Antes de cambiar persistencia o sustituir una candidata: cerrar Scout desde la bandeja, esperar los workers y respaldar los datos. No reindexar para cambios de interfaz, documentación o ranking. Versionar cambios por problema y registrar la validación realmente realizada.
