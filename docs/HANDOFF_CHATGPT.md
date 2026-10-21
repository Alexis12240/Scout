# Scout: paquete de código para continuar la revisión en ChatGPT

Este ZIP es una instantánea del proyecto fuente de Scout, preparada el 19 de octubre de 2026. Empieza por este archivo, `docs/VALIDACION_IMAGENES_Y_REPARACION.md`, `docs/VALIDACION_BUSQUEDA_REAL_Y_PREVIA.md` y `docs/VALIDACION_SECCION_1_LOCAL_18.md`.

## Objetivo y estado

El usuario quiere cumplir la arquitectura por secciones, trabajar sin agentes y mantener una sola instalación. La sección 1 está **reabierta**: no presentar la muestra aislada de ocho archivos como aceptación de la búsqueda real. Permanecen pendientes la relevancia multimedia de la biblioteca personal, identificación fiable de idioma y latencia con modelo/caché descargados. Apagado/standby y resistencia formal prolongada quedaron reservados por acuerdo; no reabrirlos como bloqueadores inventados. Rust es un requisito explícito.

El motor en uso es EmbeddingGemma 2 Q8 con llama.cpp. No sustituirlo silenciosamente por la ruta Python. El adaptador Python de referencia se incluye porque forma parte del proyecto. Texto, OCR, imágenes, audio y frames tienen contratos y progreso propios. La identidad física y los checkpoints no deben destruirse al cambiar rutas.

La última corrección evita ampliar imágenes estrechas, muestra transparencia y conserva reparaciones sin texto sin reintento perpetuo. Las pruebas nuevas están en `tests/Scout.Startup.Checks/PreviewImageChecks.cs` y `tests/Scout.Index.Checks/RepairAttemptChecks.cs`. Los demás informes pueden contener evidencia histórica: comprobar fecha y dictamen actual.

## Contenido y exclusiones

Incluye C#/WPF, Core, Rust, scripts, pruebas, recursos gráficos/fuentes, documentación y el PDF/TeX maestro de arquitectura. `MANIFEST_SHA256.json` enumera y verifica el contenido. No incluye `.git`, `app`, `candidates`, `.evaluation`, carpetas bin/obj/target, índices SQLite, preferencias del usuario, corpus personal, copias históricas del ejecutable, paquetes de NuGet, runtimes, modelos ni proyectores GGUF.

Las rutas locales que aparecen en código o documentación son contexto técnico, no recursos presentes en el ZIP. Este paquete sirve para analizar y editar el proyecto; no es el instalador ni una distribución ejecutable con el modelo incorporado. No se ha enviado automáticamente a ninguna cuenta ni conversación del navegador.

## Entorno y compilación

Aplicación Windows: .NET SDK 10, WPF/Windows Desktop y dependencias NuGet declaradas en los csproj. Para Rust, toolchain x64 MSVC con Cargo/rustc y rust-lld. Las rutas C:/Work de scripts son preferencias del entorno original, no rutas universales.

Desde la carpeta del proyecto en Windows:

```powershell
dotnet restore src/Scout.App -r win-x64
dotnet publish src/Scout.App -c Release -r win-x64 --self-contained false -o app
./tools/Build-ScoutNative.ps1
Copy-Item native/scout_identity/target/release/scout_identity.dll app/scout_identity.dll
```

El ZIP no contiene caches de restore: NuGet necesita estar disponible para una primera compilación. En un entorno Linux de ChatGPT se puede inspeccionar el proyecto y ejecutar las partes portables compatibles; no afirmar que se validó la interfaz Windows allí. `COMPILAR.ps1` y los csproj describen las baterías adicionales.

Para la prueba de imágenes, una vez compilado Scout.Startup.Checks:

```powershell
dotnet run --project tests/Scout.Index.Checks -c Release -- --repair-empty
tests/Scout.Startup.Checks/bin/Release/net10.0-windows10.0.19041.0/Scout.Startup.Checks.exe --image-preview <carpeta-de-prueba>
```

Las pruebas que requieren modelos o fixtures bajo `.evaluation` no son autónomas en este ZIP: faltan deliberadamente esos artefactos. Revisar sus entradas antes de ejecutarlas. No dar por aprobadas pruebas que no se hayan corrido.

## Criterios de continuidad

Conservar índices y originales. Reproducir los fallos con consultas y archivos representativos del usuario. Separar evidencia de código, pruebas aisladas y verificación de la instalación personal. No declarar cerrada la sección 1 mientras esos pendientes sigan abiertos. El PDF maestro permanece como referencia histórica; no fue reescrito para aparentar cumplimiento.
