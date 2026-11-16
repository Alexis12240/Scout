# Scout 0.1 — Windows x64

Lanzador de aplicaciones, buscador local de proyectos y visor de Google. C# / WPF / .NET 10 / SQLite FTS5 / WebView2. No requiere un LLM ni una clave de API.

## Instalar

1. Extrae TODO el ZIP, por ejemplo en `C:\Work\active\Scout_v0_1`.
2. Ejecuta `INSTALAR.cmd`. Instala las dependencias Microsoft que falten mediante WinGet, copia Scout al perfil del usuario y crea accesos en Escritorio e Inicio. Windows podría solicitar permisos para instalar dependencias.
3. Scout se abrirá. Pulsa **Carpetas → Añadir carpeta**, selecciona los proyectos que quieres buscar y pulsa **Guardar**.
4. Usa **Ctrl + Alt + Espacio** para mostrar/ocultar Scout. Si el atajo está ocupado, usa su icono en la bandeja.

Si WinGet no está disponible, instala manualmente **.NET Desktop Runtime 10 x64** y **WebView2 Evergreen Runtime** desde Microsoft y repite la instalación. SDK y runtime son diferentes: para usar el ejecutable no necesitas el SDK.

La aplicación queda en `%LOCALAPPDATA%\Programs\Scout`. Puedes ejecutar también `app\Scout.exe` directamente después de instalar esas dependencias. Conserva todos los archivos de `app` junto al ejecutable.

## Uso

- **Todo / Apps / Archivos / Sistema / Internet**: elige el tipo de resultado.
- Escribe `matlab` para encontrar su acceso de Inicio, o `gateway` para un archivo.
- Escribe palabras que aparezcan en el contenido, por ejemplo `MQ_WARMUP_SEC` o `temperatura`.
- Selecciona una carpeta en el filtro para restringir los archivos al proyecto elegido.
- **Flechas arriba/abajo**, **Enter** y doble clic permiten abrir resultados.
- **Mostrar ubicación** selecciona el archivo en el Explorador.
- `web: controlador PID` o el modo **Internet** muestra una opción para buscar en Google. Enter abre el visor integrado, que tiene navegación y dirección visible.
- **Pausar** detiene la indexación y las actualizaciones automáticas. **Actualizar índice** la reanuda.
- Cerrar la ventana o Escape la oculta; para terminar Scout usa **Salir** en el icono de bandeja.
- Apagar y reiniciar requieren confirmación; no se fuerza el cierre de otras aplicaciones.

## Qué indexa esta versión

Nombres y rutas de archivos no ocultos en las carpetas seleccionadas. Extrae contenido de texto, código (Python, C/C++, C#, MATLAB, JS/TS, PowerShell, Arduino, etc.), PDF con texto, DOCX y ODT. PDFs escaneados requieren OCR y todavía se encuentran solo por nombre.

El contenido se limita a archivos de 25 MiB, 500.000 caracteres y 500 páginas por PDF; archivos más grandes permanecen disponibles por nombre. Los formatos no soportados se buscan por nombre/ruta. Si un lector falla, se conserva el nombre y se intenta leerlo en otra actualización.

Excluye `.git`, `.vs`, `.venv`, `venv`, `node_modules`, `bin`, `obj`, `build`, `dist`, `__pycache__`, `target`, `.pio`, `.next`, `vendor`, carpetas/archivos ocultos y enlaces/junctions. Omite nombres `.env`, claves `.key`, certificados `.pem/.pfx` y `credentials.json`. Esta exclusión no es un detector universal de secretos; selecciona únicamente carpetas que quieras indexar.

El índice se guarda entre sesiones. Una actualización recorre metadatos y reextrae únicamente archivos cuyo tamaño/fecha cambió; cambios de nombre y eliminaciones se reconcilian. Hay vigilancia de carpetas con espera de 3 segundos y revisión periódica de 5 minutos. No es una indexación a nivel NTFS/USN. Carpetas temporalmente inaccesibles conservan su índice.

## Datos y web

Configuración e índice: `%LOCALAPPDATA%\Scout`. Perfil WebView2: `%LOCALAPPDATA%\Scout\WebProfile`. Cookies y datos del visor se conservan en su propio perfil. No se importan cookies de Chrome/Edge ni se garantiza sincronización de favoritos con Google. Google puede restringir el inicio de sesión en un visor embebido: debe probarse en Windows antes de considerarlo compatible.

Los archivos indexados permanecen locales. En modo web se envía a Google la consulta que seleccionas y se carga su sitio real con sus políticas y conexiones normales. Scout no extrae automáticamente resultados de la página ni genera respuestas con IA.

## Límites actuales

- Búsqueda por palabras/prefijos, sin comprensión semántica ni sinónimos de un modelo. Todos los términos deben coincidir en alguna parte del registro.
- Lista apps mediante accesos `.lnk` del menú Inicio; puede faltar software portátil o apps sin acceso allí.
- Abre archivos con la app asociada; no salta aún a líneas de código ni páginas PDF.
- El filtro distingue las carpetas raíz que seleccionaste. Para separar IGNIS de SIMA, añade cada carpeta por separado.
- Sin OCR, audio/video, extensiones, inicio automático con Windows, historial web propio o atajo configurable todavía.
- No hay firma digital de distribución en este prototipo.

## Validación

Consulta `docs/VALIDACION.md` para los resultados de compilación y las pruebas. La interfaz WPF, el atajo, los comandos y el visor necesitan validación en un equipo Windows real; este paquete se construyó desde Linux.

## Compilar y continuar desarrollo

Instala .NET SDK 10. Ejecuta `COMPILAR.ps1`: primero verifica el índice y luego publica el ejecutable en `app`. Las pruebas del núcleo pueden ejecutarse en Linux con `dotnet run --project tests/Scout.Checks -c Release`.

Estructura: `src/Scout.Core` contiene extracción, consulta e índice; `src/Scout.App` contiene la interfaz, acciones y visor; `tests/Scout.Checks` contiene comprobaciones de regresión.

## Desinstalar

Sal de Scout desde la bandeja. Elimina `%LOCALAPPDATA%\Programs\Scout` y los accesos Scout del Escritorio y menú Inicio. Para borrar también índice, ajustes y perfil web, elimina `%LOCALAPPDATA%\Scout`. No se borran tus proyectos.
