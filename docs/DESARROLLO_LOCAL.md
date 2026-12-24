# Desarrollo local de Scout

Cómo compilar, probar y mantener el repositorio en una máquina Windows sin CI.
Nada de lo descrito aquí instala Scout, toca `%LOCALAPPDATA%\Scout`, servicios
ni procesos de Scout en ejecución.

## Requisitos

- Windows 10/11 x64.
- .NET SDK 10.0.402 o posterior dentro de 10.x (`global.json`, `rollForward: latestMinor`).
- Rust/Cargo con el toolchain `x86_64-pc-windows-msvc` y `rust-lld`: `Scout.Core`
  compila `native/scout_identity` en Windows (`Scout.Build native` o el gancho MSBuild
  interno `tools/Build-ScoutNative.ps1`, `--offline --locked`). Sin Cargo, use
  `-p:ScoutNativeEnabled=false` (ver abajo).
- Opcional: Python 3 en `PATH` para `Scout.Worker.Checks` y para `--include-python`.

## Compilar

```powershell
dotnet build Scout.slnx -c Release
```

`Scout.slnx` contiene los 100 proyectos en carpetas `src` (6), `tests` (89, incluyendo `Scout.Dictation.Checks`, `Scout.Intents.Checks`, `Scout.LauncherQol.Checks`, `Scout.ReleaseNotes.Checks`, `Scout.SpeechEnhancer.Checks`, `Scout.WakeWord.Checks`, `Scout.Widgets.Checks` y `Scout.WindowsSearch.Checks`) y `tools` (5) y se
abre en Visual Studio 2022 17.13+ o Rider. Compila todos.

`Scout.Native.Checks` copia `native/scout_identity/target/release/scout_identity.dll`
sin referenciar `Scout.Core`; la solución declara una `BuildDependency` para que
la DLL exista antes. Con `-p:ScoutNativeEnabled=false` esa DLL debe existir de
una compilación anterior o `Scout.Native.Checks` (y `tools/Scout.Maintenance`)
fallan al copiarla.

Resultado de referencia (compilación completa actual `Scout.slnx -c Release` en `0.14.0`):
`0 Warning(s), 0 Error(s)` sobre los `100` proyectos (`Directory.Build.props` centraliza `ScoutProductVersion=0.14.0` y desactiva `NuGetAudit` en compilación local cuando `ContinuousIntegrationBuild != 'true'`, manteniendo auditoría activa en CI).

### Ajustes comunes

- `Directory.Build.props` solo fija `Deterministic=true`, que ya era el valor
  efectivo. Versiones, nombres de ensamblado, salidas y publicación siguen en cada
  `.csproj`; los binarios de producto salen idénticos byte a byte.
- Modo estricto, desactivado por defecto:

  ```powershell
  dotnet build Scout.slnx -c Release -p:ScoutStrict=true
  ```

  Activa `AnalysisMode=Recommended`, `EnforceCodeStyleInBuild` y
  `TreatWarningsAsErrors`. Hoy `Scout.Core` da ~150 errores con él (sobre todo
  CA1305, CA1068, CA1310, CA1512, CA1822): sirve para medir y limpiar código nuevo,
  no como requisito.
- `.editorconfig` describe el estilo del código nuevo (Allman, una sentencia por
  línea, espacios, `charset=utf-8`, LF como en la mayoría del repositorio). Todas
  sus reglas son `suggestion`/`silent`: no generan avisos sobre el código denso
  existente. No hay `.gitattributes` para no renormalizar los archivos que hoy
  están en CRLF.

## Vistas previas compiladas en la nube

`.github/workflows/preview.yml` compila `Scout.App` en GitHub Actions con cada push a
`feature/**` (o a mano desde la pestaña Actions), comprueba que arranca y cierra con un
perfil aislado y guarda el resultado 7 días como artefacto. No incluye `runtime/`.

```powershell
.\tools\Get-ScoutPreview.ps1
```

Descarga la última con `gh` a `C:\ScoutBuilds\nube\<versión>` y enlaza (hard links) la copia
única del runtime (`-Runtime`, por defecto `C:\ScoutBuilds\runtime-0.13.36`), de modo que los
modelos no se duplican. Conserva las 2 últimas (`-Keep`) y solo borra carpetas creadas por él.

No cubre: GPU, fluidez, voz, instalador ni firma. El canal se firma en el equipo local
porque la clave privada no es exportable; ver [CANAL_PUBLICO_2026-11-13.md](CANAL_PUBLICO_2026-11-13.md).

## Textos de la interfaz

Un solo mecanismo, basado en una única base de datos de traducción:

- Fuente única canónica: [`src/Scout.Core/Localization/translations.json`](../src/Scout.Core/Localization/translations.json) contiene todas las claves (`es-MX` y `en-US` lado a lado) compartidas por `Scout.Core`, `Scout.App`, `Scout.Setup` y `Scout.KeyBridge`. Su guía e inventario completo viven en [TRADUCCIONES.md](TRADUCCIONES.md).
- `dotnet run --project tools/Scout.Build -c Release -- sync-translations` valida duplicados y marcadores y genera `src/Scout.Core/UiStrings.cs` (`S("Clave","es-MX","en-US")`) además de sincronizar [TRADUCCIONES.md](TRADUCCIONES.md).
- C#: `UiText.Get(UiStrings.X)` o `UiText.Get(UiStrings.X,args)` (formato compuesto con la cultura del idioma). Para que un control siga el cambio de idioma en vivo: `UiText.Bind(control,propiedad,UiStrings.X)`. XAML: `{DynamicResource Ui.<clave>}`. En `Scout.Core`, `Scout.Setup` y `Scout.KeyBridge`: `ScoutLocalization.Text/Get(UiStrings.X,idioma)`.
- Valores que se guardan o se intercambian como texto (tipo de resultado, modo de búsqueda, grupo, categoría de comando, preferencias): constantes de `src/Scout.Core/UiIdentifiers.cs` con su valor histórico en español. Nunca se traducen ni se renombran (están en `settings.json`); el texto visible sale de su `Label`/`Display`.
- Añadir o corregir un texto: editar `src/Scout.Core/Localization/translations.json`, ejecutar `Scout.Build sync-translations`, referenciar `UiStrings.X` y verificar con `Scout.Localization.Checks`.
- Añadir un idioma: ampliar `languages` en `translations.json`, añadir el parámetro a `S`/`UiString`, la rama en `ScoutLocalization.NormalizeLanguage`, `Text` y `DisplayName`, la opción en Preferencias/`Scout.Setup` y el idioma en `Scout.Localization.Checks`.
- Los comandos llevan su título y detalle como `UiStrings` (`Command.<id>.Title|Detail`); `CommandSpec.Title` sigue siendo el texto español del catálogo (título de búsqueda).
- `tests/Scout.Localization.Checks` verifica sincronización exacta `translations.json == UiStrings.cs`, fija con `golden.tsv` el texto de cada clave, etiqueta histórica y comando en cada idioma, y comprueba completitud (ningún texto en inglés igual al español salvo la lista de palabras idénticas), marcadores de formato, recursos XAML, ausencia de tablas paralelas en `Scout.Setup`/`Scout.App` y lectura íntegra de identificadores guardados.
  Tras un cambio de texto intencionado: `dotnet run --project tests/Scout.Localization.Checks -- --write-golden` y revisar el diff fila a fila; una fila `es-MX` histórica nunca debe cambiar.

## Ejecutar las pruebas

```powershell
dotnet run --project tools/Scout.ChecksRunner -c Release
```

El corredor (`tools/Scout.ChecksRunner`) compila `Scout.slnx` una vez (`Scout.Core` se construye una sola
vez para todas las suites), compila aparte y en serie los proyectos excluidos de la
solución, y ejecuta cada suite desde su binario con la raíz del repositorio como
carpeta de trabajo. Las suites son programas de consola que imprimen `PASS <nombre>`
y terminan con error en el primer fallo. Continúa tras un fallo, guarda un log por
suite y `summary.json`, y sale con código 1 si algo falla o no compila. Un bloqueo en
`.evaluation/checks/.runner.lock` impide dos corredores (y dos compilaciones) a la vez.

| Parámetro | Efecto |
| --- | --- |
| `--filter <patrón>` | Suites cuyo nombre coincide (`*` / `?`; sin comodines, subcadena). |
| `--build-only` | Solo compila e informa qué compila. |
| `--no-build` | Reutiliza la última compilación. |
| `--include-desktop` | Ejecuta también las suites que abren ventanas. |
| `--include-python` | Ejecuta también `tests/test_*.py` (`unittest`). |
| `--configuration` | `Release` (por defecto) o `Debug`. |
| `--stop-on-first-failure` | No ejecuta más suites tras el primer fallo. |
| `--log-directory <ruta>` | Por defecto `.evaluation/checks/<fecha>` (ignorado por git). |
| `--timeout-seconds <n>` | Límite por suite (600 s por defecto); al agotarse se detiene solo el árbol lanzado. |

Estados: `OK`, `FALLO`, `TIEMPO`, `NO COMPILA`, `OMITIDA`, `COMPILADA` (con `--build-only`).

Varias suites crean fixtures sintéticos en `.evaluation/` o en `%TEMP%` y los
conservan para inspección; `.evaluation/` está en `.gitignore`.

### Qué cubre cada modo

- **Por defecto**: compilación completa y las suites sin interfaz que usan
  fixtures sintéticos, incluidas las que en la validación portable de nube no se
  ejecutaban en Windows real (`Scout.Core01.Checks`, `Scout.Native.Checks`,
  `Scout.Identity.Checks --require-rust`, `Scout.Backend.Checks` completo con el
  decodificador Rust y la sonda NTFS de solo lectura, OCR de Windows en
  `Scout.Media.Checks`).
- **`-IncludeDesktop`**: añade las suites WPF/Win32 que abren ventanas o
  renderizan controles. Requiere sesión interactiva; mejor sin usar el equipo.
- **No cubre**: biblioteca personal, modelos GGUF/llama-server, GPU, energía
  física, elevación, instalación, NTFS/USN con privilegios, aceptación visual ni
  recorridos con Scout instalado. Eso sigue siendo aceptación manual en Windows.

## Suites por categoría

La tabla `$SuiteRules` de `tools/Run-ScoutChecks.ps1` recoge las excepciones;
cualquier suite nueva en `tests/<Nombre>/<Nombre>.csproj` se descubre sola y se
ejecuta sin argumentos.

**Se ejecutan por defecto (62)**: Actions, Backend, Batch, Cache, Calculator,
Catalog, CatalogStore, Changes, Checks, Core01, Device, Distribution, DocumentInspection,
Documents, Engine, Extraction, Filters, Hash, Health, Hybrid, IconCache,
Identity (`--require-rust`), Index, Jobs, LauncherState (estado de MainWindow sin ventana),
Llama (fixtures), Localization, Maintenance, Media,
MediaExecution, MediaIsolation, MediaPlanning, Metadata, Native, NativePriority,
Navigation (shell WPF sin mostrar ventanas), Ntfs.Service, Observability, Orchestration,
Pdf.Content, PdfProcessor, PdfTextCoordinator,
Pipeline, Proof, QueryAffinity, Recovery, Relocation, Requirements, Retention,
Retrieval, Scheduling, SearchCoordinator, Security, Setup, Shortcut, StartupRegistration,
Storage, TextPlanning, Timeline, UiData, Updates y Worker (con la ruta de Python)
— todas `Scout.<Nombre>.Checks`.

**Escritorio, solo con `-IncludeDesktop` (9)**:

| Suite | Motivo |
| --- | --- |
| Scout.ActionPanel.Checks | WPF: ventana para medir el panel de acciones. |
| Scout.Html.Checks | WPF + WebView2: ventanas de vista previa. |
| Scout.KeyBridge.Checks | Ventanas Win32 con los nombres del canal de activación de Scout. |
| Scout.Layout.Checks | WPF: ventanas para medir el diseño. |
| Scout.Material.Checks | WPF: ventanas con material de fondo. |
| Scout.Pdf.Layout.Checks | WPF: vista PDF en ventana. |
| Scout.Preferences.Checks | WPF: Preferencias; escribe capturas en `docs/qa-local-*` (ignorado). |
| Scout.Setup.Ui.Checks | WPF: panel de instalación. |
| Scout.Theme.Checks | WPF: ventanas por tema y color. |

**Solo compilar (8)**: necesitan argumentos con datos o recursos externos, o no son suites.

| Suite | Motivo |
| --- | --- |
| Scout.Backend.Benchmarks | Benchmark; exige ruta JSON de salida. |
| Scout.KeyBridge.LauncherFixture | Fixture auxiliar. |
| Scout.Migration.Checks | Copia de `index.sqlite` personal. |
| Scout.Multimodal.Checks | Fixtures multimedia y `media-tools.json` del runtime. |
| Scout.Pdf.Refresh.Checks | `--diagnose/--repair` sobre evaluación y modelo. |
| Scout.Quality.Checks | `--evaluate` con datos personales y modelo. |
| Scout.Section1.Checks | Hardware/energía real, llama-server y GGUF. |
| Scout.Semantic.Checks | Python con el módulo semántico (ML); sin argumentos no comprueba nada. |

**Manual, solo compilar (2)**: ejecutarlas puede interferir con el Scout del usuario.

| Suite | Motivo |
| --- | --- |
| Scout.Hook.Checks | Instala un gancho de teclado global real. Con Scout cerrado: `dotnet run --project tests/Scout.Hook.Checks -c Release`. |
| Scout.Startup.Checks | Arranca la app WPF completa con perfil aislado en `.evaluation/startup-*`. Con Scout cerrado: `dotnet run --project tests/Scout.Startup.Checks -c Release`. |

Las variantes con argumentos de las suites ejecutables (`--benchmark`,
`--native-windows`, `--live-*`, `--probe-live`, etc.) no las lanza el corredor;
varias leen el perfil real y solo deben usarse a mano y con su guía propia.

## Resultado de referencia

Primera ejecución completa (16-11-2026, base `0aad2b6`, SDK 10.0.402, Windows 11
sin elevación ni modo desarrollador): `pwsh tools/Run-ScoutChecks.ps1` tardó
11 min 45 s (compilación incremental 24 s). 51 suites OK, 19 omitidas por
categoría, 1 no compila y 5 fallan. Ninguno de estos fallos se debe a los archivos
de compilación: se reproducen con `dotnet run` sin `Directory.Build.props`.

| Suite | Causa observada |
| --- | --- |
| Scout.Navigation.Checks | No compilaba (stub desfasado frente a `InternalPages.cs`); corregido después: enlaza `UiText.cs` real y pasa por defecto. |
| Scout.DocumentInspection.Checks | `File.CreateSymbolicLink` exige privilegio de enlace simbólico (elevación o modo desarrollador). |
| Scout.NativePriority.Checks | Igual: `CreateSymbolicLink` en `PreparationReceiptChecks.cs`. |
| Scout.Extraction.Checks | Fallaba «empty repair preserves old body/version…»: el fixture guardaba su almacén dentro del corpus indexado y el barrido contaba sus SQLite bloqueados como errores. Corregido en la prueba. |
| Scout.Hash.Checks | Fallaba «corrupt checkpoint resets…»: el fixture corrompía la fila por la ruta original y el almacén la guarda en mayúsculas en Windows. Corregido en la prueba. |
| Scout.Hybrid.Checks | Fallaba «maximum output capped at 100»: desde 0.13.5 el límite lo fija quien llama (páginas de 100). La prueba comprueba ahora ese contrato. |

Tras el triaje (16-11-2026, `4b781df`): 58 suites OK, 19 omitidas y 2 fallos, ambos
por el privilegio de enlace simbólico (DocumentInspection y NativePriority). En los
tres casos de aserción el producto era correcto; no se cambió código de producto.

Con `-IncludePython`: 4 de 5 archivos OK; `test_real_corpus_tools` da 3 errores
`PermissionError [WinError 32]` al borrar logs temporales aún abiertos en Windows.
