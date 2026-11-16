# Scout 0.5 — Windows x64

Lanzador compacto, búsqueda local de proyectos y Google en la misma ventana. C# / WPF / .NET 10 / SQLite FTS5 / WebView2.

## Actualizar desde Scout 0.1

1. Cierra Scout desde **Salir** en el icono de bandeja. Cerrar la ventana solo lo oculta.
2. Extrae todo el ZIP nuevo, por ejemplo en `C:\Work\active\Scout_v0_5`.
3. Ejecuta `INSTALAR.cmd`. Actualiza la aplicación y sus accesos.
4. Tus carpetas, índice y perfil web se conservan en `%LOCALAPPDATA%\Scout`. No borres esa carpeta para actualizar.

Si el instalador dice que Scout está abierto, sal desde su bandeja antes de repetirlo. No es necesario volver a escoger todas las carpetas ni borrar el índice.

## Primera instalación

Extrae todo el ZIP y ejecuta `INSTALAR.cmd`. Instala .NET Desktop Runtime 10 x64 y WebView2 Evergreen Runtime mediante WinGet únicamente si faltan. Las dependencias pueden solicitar permisos de Windows. Copia Scout a `%LOCALAPPDATA%\Programs\Scout` y crea accesos con el nuevo icono en Inicio y Escritorio.

Si no hay WinGet, instala esas dos dependencias desde Microsoft y repite la instalación. Para ejecutar el programa no necesitas el SDK. Puedes usar directamente `app\Scout.exe` después de instalar las dependencias, conservando las bibliotecas junto al ejecutable.

## Revisión 0.5

Actualiza con `INSTALAR.cmd` tras salir de Scout desde su bandeja. No borres la configuración ni el entorno semántico.

- Busca **PowerShell 7** o **pwsh**. La entrada **Windows PowerShell** sigue siendo la versión clásica. **Abrir terminal** ahora prioriza PowerShell 7 y solicita tu carpeta personal al iniciar.
- **Acciones / Ctrl K** abre las acciones del resultado. El botón de opciones superior abre los ajustes generales. Ambos paneles permiten escribir para filtrar, usar flechas/Enter y cerrar con Escape o clic fuera.
- En **Apariencia y atajo**, elige **Lucide**, **Destello** y **ShellCyan** o **ShellViolet** para los nuevos tonos inspirados en PowerShell. Los ajustes existentes no se fuerzan; el icono del ejecutable y accesos de instalación sí se actualiza a Destello ShellCyan.
- Puedes activar **Cristal experimental (Windows 11)**. Requiere build 22621 o posterior; se mantiene fondo sólido si no se admite. Este efecto necesita probarse en Windows. Desactívalo si su apariencia no resulta adecuada en tu equipo.

Ver `docs/CAMBIOS_0_5.md` para alcance y límites. La tecla Windows sola aún no se intercepta; la firma digital queda para distribución.

## Parche 0.4.1

Corrige la comprobación final del instalador semántico para Windows PowerShell. Si ya ejecutaste el instalador y viste `SyntaxError` después de todos los `Requirement already satisfied`, extrae este paquete y ejecuta **VERIFICAR_SEMANTICA.cmd**. Reutiliza el entorno ya instalado sin borrar ni descargar dependencias. Una comprobación aprobada todavía no significa que el modelo esté descargado: eso ocurre al indexar por significado por primera vez.

Actualiza la app con `INSTALAR.cmd` para obtener el menú oscuro de bandeja. Incluye opciones útiles de Scout, versión y acceso a la configuración. Este parche no cambia el comportamiento de la tecla Windows ni elimina el aviso SmartScreen del ejecutable sin firma. Consulta `docs/INICIO_PROPUESTA.md`.

## Cambios de la revisión 0.4

- Barrita bajo el icono de las aplicaciones con ventana abierta. Identificación por ejecutable real de accesos directos; no cubre todos los lanzadores de Store o accesos intermediarios.
- Al abrir una app ya detectada se intenta activar su ventana existente.
- Extracción de iconos de ejecutables/accesos a 64 px, sin la flecha de acceso directo y sin el fondo añadido por Scout. Los fondos que formen parte del icono original se conservan.
- **Acciones → Elegir icono** permite asignar un PNG/ICO por aplicación o archivo. **Restaurar icono** vuelve al original.
- **Apariencia y atajo** permite escoger Lucide o Tabler para los seis controles vectoriales, Radar o Destello para Scout y Cyan / Violet / Amber / Coral. Incluye vista previa. La selección cambia la cabecera, ventana y bandeja; el ejecutable y accesos instalados llevan Radar Cyan provisional.
- Búsqueda local por significado con EmbeddingGemma 2, opcional y separada de la búsqueda por palabras.
- Se conservan tipografía, desplazamiento, carpetas, historial y perfil web anteriores.
- Windows sola aún no sustituye Inicio. Raycast sí dispone de ese modo; Scout necesita una implementación específica distinta del registro de combinaciones actual.

Los indicadores, extracción de iconos, cambios de apariencia y activación de ventanas necesitan validación en Windows; la compilación no sustituye esa prueba.

## Interfaz

- **Ctrl + Alt + Espacio** muestra u oculta Scout.
- Búsqueda en la parte superior; selector **Todo / Apps / Archivos / Sistema / Internet / Semántica** a la derecha.
- Resultados agrupados en filas compactas, con iconos reales de apps/archivos y tipo de resultado.
- Las aplicaciones principales tienen prioridad sobre utilidades de activación y desinstalación. El uso reciente mejora las sugerencias.
- **Flechas** eligen el resultado, **Enter** lo abre/ejecuta.
- **Ctrl + K** o **Acciones** abre el menú contextual: abrir, mostrar ubicación y copiar ruta según el resultado.
- El engrane contiene carpetas de proyectos, actualización del índice, pausa/reanudación y actualización de la lista de apps.
- El filtro de proyecto aparece al seleccionar **Archivos**.
- Para mover la ventana, arrastra la cabecera fuera de los campos/botones o el texto del pie de Scout. También puedes usar Alt + arrastrar sobre la interfaz WPF (no dentro de la página web). El menú incluye Centrar ventana. Sus bordes permiten cambiar el tamaño.
- Escape oculta el lanzador. Cerrar la ventana tampoco termina el proceso; usa **Salir de Scout**.

## Google en la misma ventana

Escribe `web: controlador PID` o selecciona **Internet** y pulsa Enter. La ventana de Scout conserva su tamaño y posición y muestra la página real de Google, sin crear otra ventana Scout. Los enlaces que intenten abrir otra ventana web se cargan en ese mismo visor.

El icono de cuatro cuadros regresa a los resultados sin cambiar el tamaño de la ventana. Hay dirección visible, página anterior, recarga y favicon del sitio. La barra superior permite lanzar otra búsqueda. Escape desde los controles del lanzador vuelve a los resultados; si la página consume el teclado, usa el icono de cuatro cuadros.

**Google bloquea el inicio de sesión en el visor utilizado en la prueba del usuario. No se presenta como una función compatible.** Si necesitas tu cuenta, selecciona **Mi navegador ↗**: abre esa página en tu navegador habitual, donde puedes usar tu sesión. Esa opción es explícita; las búsquedas normales siguen dentro de Scout. Iniciar sesión afuera no transfiere cookies ni sesión al visor.

El visor conserva su perfil propio en `%LOCALAPPDATA%\Scout\WebProfile`; no importa ni sincroniza el perfil de Chrome/Edge. No se modifica el agente de usuario para intentar sortear restricciones de autenticación.

## Comandos incluidos

Hay 45 comandos entre Windows, carpetas, herramientas y Scout. Busca por su nombre en español o los alias en inglés.

| Grupo | Funciones |
|---|---|
| Energía y sesión | Bloquear, apagar, reiniciar, suspender, hibernar, cerrar sesión |
| Ventanas | Mostrar escritorio; solicitar cierre de la ventana anterior, de todas las ventanas de apps o de las demás |
| Audio | Silenciar/activar sonido, subir/bajar 10%, niveles 0/25/50/75/100% |
| Multimedia | Reproducir/pausar, pista siguiente y anterior |
| Pantalla | Brillo 25/50/75/100% mediante WMI en pantallas compatibles |
| Utilidades | Limpiar portapapeles, vaciar papelera con confirmación de Windows |
| Ajustes | Sonido, pantalla, Wi-Fi, Bluetooth, energía y aplicaciones instaladas |
| Herramientas | Administrador de tareas, Explorador, terminal y recorte de pantalla |
| Carpetas | Descargas, Documentos y Escritorio |
| Scout | Carpetas de proyectos, actualización, pausa y salida |

Las solicitudes de cierre no matan procesos. Las apps pueden pedir guardar cambios o rechazar el cierre. Las acciones masivas excluyen Scout y ventanas del proceso Explorador para proteger el escritorio. **App anterior** se refiere a la ventana que usabas antes de invocar Scout con el atajo, no a la app seleccionada en la lista.

Apagar, reiniciar, cerrar sesión, suspensión/hibernación y cierre de ventanas piden confirmación. No se fuerza el cierre de apps. El comando de papelera deja la confirmación a Windows. Brillo depende de WMI: muchos monitores externos no lo exponen. Hibernación debe estar habilitada. Audio requiere un dispositivo de salida predeterminado.

## Búsqueda local

La búsqueda normal usa SQLite FTS5: nombres, rutas y texto de código, PDF con texto, DOCX y ODT. No carga ningún modelo. La búsqueda por significado se activa por separado como se explica abajo.

Se omiten dependencias y compilaciones (`node_modules`, `.git`, `bin`, `obj`, `build`, etc.), archivos ocultos y enlaces/junctions. La extracción se limita a 25 MiB por archivo, 500.000 caracteres y 500 páginas por PDF; lo demás permanece buscable por nombre. Los PDF escaneados todavía requieren OCR.

El índice persiste. La vigilancia detecta cambios y después de una espera breve recorre metadatos, extrayendo solo lo modificado. Hay una revisión de respaldo cada 5 minutos. Pausar detiene también la actualización automática. Seleccionar raíces de proyectos separadas permite filtrar IGNIS, SIMA, etc.

No se sube el índice ni tus documentos al buscador. Solo al elegir el resultado web se carga la consulta en Google. El sitio web tiene sus propias políticas y conexiones normales. Scout no genera respuestas con un LLM.

## EmbeddingGemma 2 opcional

1. Actualiza Scout con `INSTALAR.cmd` y ciérralo desde la bandeja.
2. Ejecuta `INSTALAR_SEMANTICA.cmd`. Instala Python 3.12 y un entorno CPU separado en `%LOCALAPPDATA%\Scout\semantic-runtime`; requiere Internet y varios GB de disco para dependencias y caché. El instalador normal nunca ejecuta este paso.
3. Abre Scout → **Apariencia y atajo → Activar búsqueda semántica local**.
4. Selecciona tus carpetas y usa **Opciones → Indexar por significado**. La primera vez descarga el modelo de Google desde Hugging Face. Este paso puede tardar bastante; hay avance por documento/fragmento y cancelación desde Opciones.
5. Selecciona **Semántica**, escribe lo que quieres encontrar y pulsa Enter. Devuelve archivos locales ordenados por similitud, sin generar una respuesta ni consultar Google.

Se usa `google/embeddinggemma-2`, revisión fijada en `semantic/model-lock.json`, solo codificador de texto, CPU float32 y vectores normalizados de 256 dimensiones. No es un chat ni un modelo generativo. Los archivos y consultas se procesan localmente; la conexión inicial descarga los pesos. Un modelo local sí consume RAM y CPU mientras se usa. **Liberar modelo de memoria** termina su proceso sin cerrar Scout; al volver a consultar se carga otra vez. También se libera automáticamente tras tres minutos sin tareas semánticas.

La actualización semántica es manual e incremental: conserva documentos procesados, actualiza cambios y elimina los quitados de las carpetas seleccionadas. Se fragmenta el texto extraído con solapamiento; no analiza imágenes/audio ni aplica OCR. Las limitaciones del extractor normal también se aplican. No mezclar índices producidos por revisiones diferentes del modelo. Los archivos que cambiaron después de indexarlos no se muestran hasta actualizar su índice semántico.

Esta primera versión calcula similitud exacta sobre los fragmentos guardados; aún no usa un índice vectorial aproximado para colecciones muy grandes. No hay una duración universal: depende del volumen de texto, cantidad de fragmentos, CPU y primera descarga. Para probarlo empieza con una carpeta pequeña.

## Validación y desarrollo

`docs/VALIDACION.md` distingue las pruebas automatizadas de las verificaciones pendientes en Windows. Compilación WPF y pruebas del núcleo sí se ejecutan; la interfaz, los comandos físicos y la autenticación web deben probarse en tu equipo.

Para compilar: .NET SDK 10 y `COMPILAR.ps1`. Código: `src/Scout.Core` y `src/Scout.App`. Pruebas: `tests/Scout.Checks`. Iconos: `src/Scout.App/Assets`.

## Desinstalar

Sal desde la bandeja, elimina `%LOCALAPPDATA%\Programs\Scout` y los accesos de Inicio/Escritorio. Solo si también quieres borrar índice, ajustes e historial local, elimina `%LOCALAPPDATA%\Scout`. Tus proyectos no se modifican.
