# Retomar Scout — estado vigente

Corte: 16 de noviembre de 2026, versión **0.13.12-alpha.20261116**.
Este documento describe solo el estado actual. La bitácora anterior (0.12.x a
0.13.11) está en `historico/raiz/RETOMAR_EN_CODEX_hasta_0.13.12.md`.

## Estado

- Instalada y publicada 0.13.12 en el canal Preview. Detalle, evidencia y límites:
  [INTEGRACION_PUBLICA_0.13.12](docs/INTEGRACION_PUBLICA_0.13.12_2026-11-16.md).
- Fuentes en repositorio privado; instalador y feed firmado (RSA-PSS) públicos en
  `Scout-releases`. Actualizaciones en modo Avisar/Manual: no hay actualizador
  automático ni ejecución silenciosa.
- `Scout.exe --exit` solicita el cierre normal y drenado al propietario del perfil.
  Para actualizar, usar esa salida: no matar el proceso ni tocar datos.
- Aceptado por el usuario: primera pulsación de Windows sin tocar bandeja y Win+E.

- Instalada en local (sin publicar) 0.13.14-alpha.20261117 desde la rama
  `claude/scout-ui-on-fable`: integración de Fable/Opus/Antigravity más USN por
  alcance, extracción prioritaria y reposo/UI. Metas acordadas para las siguientes
  versiones: [METAS_PROXIMAS_VERSIONES](docs/METAS_PROXIMAS_VERSIONES_2026-11-17.md).

## Pendiente de aceptación (no darlo por resuelto)

- Reinicio completo de Windows: medir primer acceso y el destello de Inicio reportado.
- Estabilidad prolongada y consumo en reposo (CPU/RAM) con el perfil habitual.
- MFT/USN operativo de extremo a extremo y aceptación completa del PDF (CORE01).
- Aceptación de recuperación semántica textual con el índice personal.

## Reglas que siguen vigentes

- Conservar índices, modelos, dimensiones, preferencias, checkpoints y originales.
- No instalar ni repetir runners de reparación sin petición expresa.
- Distinguir comprobación portable, compilación y aceptación física en Windows.
- Evidencia local con datos personales queda fuera de Git (`.evaluation`, `docs/qa-*`).

## Mapa del árbol

- `src/Scout.Core`: catálogo, coordinación, almacenes SQLite, búsqueda, contratos.
- `src/Scout.App`: interfaz WPF y conexión de producción.
- `src/Scout.Ntfs.Service`, `native/scout_identity`: servicio e identidad NTFS.
- `src/Scout.KeyBridge`, `src/Shared`: auxiliar protegido del atajo y protocolo.
- `src/Scout.Setup.Core`, `src/Scout.Setup`: motor transaccional y panel de instalación.
- `tools/Build-ScoutNativeSetup.ps1`, `tools/Scout.Package`, `tools/Scout.ReleaseChannel`:
  distribución. `COMPILAR_INSTALADOR.ps1` delega en ese flujo.
- `tests/`: suites de consola por dominio. `tools/Validate-Core01Portable.py` ejecuta
  el conjunto portable.
- `docs/`: especificación (`especificacion/Scout_plan.pdf`), matriz y plan CORE01,
  y los informes de la línea 0.13.
- `historico/`: material anterior a 0.13 separado del flujo actual. Nada del
  producto lo referencia; puede archivarse o eliminarse.

## Compilar y probar en local

Requiere .NET SDK 10; Rust x64 MSVC solo para reconstruir la DLL nativa.

```powershell
dotnet build src/Scout.App/Scout.App.csproj -c Release -p:ScoutNativeEnabled=false
dotnet run --project tests/Scout.Checks -c Release -p:ScoutNativeEnabled=false
.\tools\Build-ScoutNativeSetup.ps1 -OutputDirectory C:\ScoutBuilds\candidata-local-01
```

No publicar encima de la instalación en uso.
