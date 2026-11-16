# Scout

Buscador y lanzador local para Windows x64: interfaz WPF, catálogo propio sobre
NTFS, búsqueda léxica y semántica, y navegación a evidencias en documentos y medios.

**Versión vigente: 0.13.12-alpha (canal Preview).** CORE01 sigue en desarrollo y
con aceptación pendiente; este repositorio no representa una release terminada.

## Por dónde empezar

- [RETOMAR_EN_CODEX.md](RETOMAR_EN_CODEX.md): estado actual, pendientes y mapa del árbol.
- [AGENTS.md](AGENTS.md): acuerdos de trabajo y arquitectura objetivo.
- [docs/especificacion/Scout_plan.pdf](docs/especificacion/Scout_plan.pdf): especificación.
- [docs/CORE01_MATRIZ_PDF.md](docs/CORE01_MATRIZ_PDF.md): trazabilidad contra el plan.

## Compilar

Requiere Windows y .NET SDK 10. El componente Rust necesita la toolchain x64 MSVC.

```powershell
dotnet build src/Scout.App/Scout.App.csproj -c Release
.\COMPILAR_INSTALADOR.ps1 -OutputDirectory C:\ScoutBuilds\candidata-local-01
```

## Datos y control de versiones

No añadir modelos, índices, bases de datos, preferencias, credenciales, binarios
compilados ni registros de corpus personal. `.evaluation`, `bin`, `obj` y las
descargas nativas quedan fuera del versionado.

`historico/` contiene el material anterior a la línea 0.13, separado del flujo
actual; ver [historico/LEEME.md](historico/LEEME.md).
