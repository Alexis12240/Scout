# Scout 0.3 — Windows x64

Lanzador compacto, búsqueda local de proyectos y Google en la misma ventana. C# / WPF / .NET 10 / SQLite FTS5 / WebView2.

## Actualizar desde Scout 0.1

1. Cierra Scout desde **Salir** en el icono de bandeja. Cerrar la ventana solo lo oculta.
2. Extrae todo el ZIP nuevo, por ejemplo en `C:\Work\active\Scout_v0_3`.
3. Ejecuta `INSTALAR.cmd`. Actualiza la aplicación y sus accesos.
4. Tus carpetas, índice y perfil web se conservan en `%LOCALAPPDATA%\Scout`. No borres esa carpeta para actualizar.

Si el instalador dice que Scout está abierto, sal desde su bandeja antes de repetirlo. No es necesario volver a escoger todas las carpetas ni borrar el índice.

## Primera instalación

Extrae todo el ZIP y ejecuta `INSTALAR.cmd`. Instala .NET Desktop Runtime 10 x64 y WebView2 Evergreen Runtime mediante WinGet únicamente si faltan. Las dependencias pueden solicitar permisos de Windows. Copia Scout a `%LOCALAPPDATA%\Programs\Scout` y crea accesos con el nuevo icono en Inicio y Escritorio.

Si no hay WinGet, instala esas dos dependencias desde Microsoft y repite la instalación. Para ejecutar el programa no necesitas el SDK. Puedes usar directamente `app\Scout.exe` después de instalar las dependencias, conservando las bibliotecas junto al ejecutable.

## Cambios de la revisión 0.3

- Inter integrada en el paquete; selector Inter / Segoe UI / Arial en **Apariencia y atajo**.
- Barra de desplazamiento oscura, estrecha y sin las flechas nativas; rueda con animación por píxeles y opción de desactivarla.
- Iconos de apps desde la lista de imágenes del Shell a 48 px, sin la insignia del acceso directo y cargados en segundo plano. La calidad depende del icono que suministre cada aplicación.
- Las filas de archivos muestran nombre y proyecto; ruta y fragmento se consultan con **Acciones → Ver detalles**.
- Menús sin el margen blanco anterior. Controles del visor con iconos vectoriales propios.
- Abrir y salir del visor conserva las dimensiones y posición; no hay ampliación automática.
- Buscar `.ico`, `.pdf`, etc. filtra por extensión exacta, sin buscar ese término dentro del contenido.
- **Apariencia y atajo** captura una combinación y prueba su registro; si Windows la rechaza, conserva el atajo anterior. El diálogo suspende temporalmente el atajo de Scout para poder grabarlo.
- Windows sola no se remapea en esta revisión. Pertenece a Inicio y requeriría un mecanismo separado. Puedes intentar combinaciones como Win + Alt + Espacio; las reservadas por Windows pueden fallar y se indica en pantalla.
- Se conserva el icono de Scout como provisional. En `docs/identidad/ICONOS.html` hay tres direcciones editables (S, Radar y Destello) para elegir antes de fijar la identidad.

El suavizado y la extracción del Shell están implementados pero deben evaluarse en tu Windows real. No se afirma que igualen el comportamiento de Raycast en todo hardware.

## Interfaz

- **Ctrl + Alt + Espacio** muestra u oculta Scout.
- Búsqueda en la parte superior; selector **Todo / Apps / Archivos / Sistema / Internet** a la derecha.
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

Sigue usando el índice de Scout 0.1. Busca nombres, rutas y texto de código, PDF con texto, DOCX y ODT. Es búsqueda por palabras/prefijos, no por significado. **EmbeddingGemma 2 todavía no está incorporado.**

Se omiten dependencias y compilaciones (`node_modules`, `.git`, `bin`, `obj`, `build`, etc.), archivos ocultos y enlaces/junctions. La extracción se limita a 25 MiB por archivo, 500.000 caracteres y 500 páginas por PDF; lo demás permanece buscable por nombre. Los PDF escaneados todavía requieren OCR.

El índice persiste. La vigilancia detecta cambios y después de una espera breve recorre metadatos, extrayendo solo lo modificado. Hay una revisión de respaldo cada 5 minutos. Pausar detiene también la actualización automática. Seleccionar raíces de proyectos separadas permite filtrar IGNIS, SIMA, etc.

No se sube el índice ni tus documentos al buscador. Solo al elegir el resultado web se carga la consulta en Google. El sitio web tiene sus propias políticas y conexiones normales. Scout no genera respuestas con un LLM.

## Validación y desarrollo

`docs/VALIDACION.md` distingue las pruebas automatizadas de las verificaciones pendientes en Windows. Compilación WPF y pruebas del núcleo sí se ejecutan; la interfaz, los comandos físicos y la autenticación web deben probarse en tu equipo.

Para compilar: .NET SDK 10 y `COMPILAR.ps1`. Código: `src/Scout.Core` y `src/Scout.App`. Pruebas: `tests/Scout.Checks`. Iconos: `src/Scout.App/Assets`.

## Desinstalar

Sal desde la bandeja, elimina `%LOCALAPPDATA%\Programs\Scout` y los accesos de Inicio/Escritorio. Solo si también quieres borrar índice, ajustes e historial local, elimina `%LOCALAPPDATA%\Scout`. Tus proyectos no se modifican.
