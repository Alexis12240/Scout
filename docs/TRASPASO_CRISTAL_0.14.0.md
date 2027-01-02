# Traspaso del cristal de Scout 0.14.0

Para quien continúa sin haber visto el trabajo previo. Fecha: 26 de diciembre de 2026. `ESTADO_ACTUAL.md` y `DISENO_SCOUT.md` tienen el detalle; este archivo manda en lo pendiente.

**El motor no está terminado.** En diseño manda el manual «Motor de cristal de Scout», que no está en el repositorio: lo tiene Alexis. Sus etapas no son las de la tabla «La guía frente al código», que es anterior.

## Etapa 1 del manual: en el código, sin unir y sin verse en la laptop

Seis ramas apiladas, cada una sale de la anterior. Se unen en este orden, solo con el visto bueno de Alexis.

| PR | Rama | Qué trae | Falta del capítulo |
|---|---|---|---|
| 30 | `feature/cristal-tinte` | Negro en degradado (`BlackGlass`): 94 % arriba y más abierto abajo. Sustituye al gris 24 en barra, panel, isla de música y ventanas; los menús siguen en gris 24 | Verlo |
| 31 | `feature/cristal-desenfoque` | Panel a 4 px, sin grano. Una copia a la mitad (`BackdropCopy`) y el sombreador añade el resto; el manual pedía dos copias | Medirlo con video detrás |
| 32 | `feature/cristal-pruebas` | `preview.yml` corre las suites de la interfaz y guarda sus dibujos en `interface-renders` | |
| 33 | `feature/cristal-botones` | Un solo sistema en `Theme.xaml`; el principal es cristal teñido (`TintedFill`); ninguna letra roja | Instalador, orden de las barras de la vista previa, Favoritos y Carpetas, nombre de la acción en los diálogos de salir y de sistema |
| 34 | `feature/cristal-fila-alta` | Fila de 70 para el mejor resultado, con su botón. Un empate deja a todos iguales | Avisos en cápsula con Deshacer y Reintentar |
| 35 | `feature/cristal-disolver` | `ScrollEdge.Size` se hereda desde la ventana: 24, y 16 en menús y barras laterales. La máscara va en el contenido, no en la barra de desplazamiento | Medir un PDF de 500 páginas |
| 36 | `feature/cristal-musica` | Línea de avance (`TrackLine`), luz de la portada y sombra más ligera (`ContactShadow`, `LiquidLegibility`) | Hora de medición y velocidad en `NowPlayingSnapshot`, que es del back-end |

**Nada de esto se ha visto sobre el cristal real.** Las suites pasan en Windows sin tarjeta gráfica: comprueban medidas, colores y reglas, no la lente. Donde el resto de este archivo hable de gris 24, `BarGlassStops`, desenfoque de 8 o la máscara corta, manda esta tabla.

## Etapa 2 del manual y repaso de las dos: en el código, sin unir y sin verse en la laptop

PR 38, 39, 40, 42, 44 y 46 (sombreador, `GlassFrame`, lados claros, movimiento, luz del toque, iconos que se doblan). El repaso va encima, en `feature/cristal-pulido`, que sale de `feature/cristal-todo-junto`:

- **Presencia** (`GlassPresence`, `MainWindow.Presence.cs`): la lente se enciende en 130 ms al abrir; sin foco, lente, luz y sombra bajan y el contenido queda a la mitad. La luz de la orilla baja al 40 % solo mientras hay otra luz.
- **Material sólido:** si no se puede leer el fondo (escritorio remoto, ahorro de batería), casi negro con línea pareja; en contraste alto, negro y línea de 2 px.
- **Sin animaciones** (`StillFade`): islas en 120 ms y menús en 80, en su sitio. La orilla se queda quieta.
- **Menús:** con teclado, 180 ms sin rebote. Al elegir, la fila parpadea y no vuelve al botón. En la barra sola se recoge hacia la barra.
- **Al abrir un resultado** la fila parpadea y Scout se desvanece en 90 ms (`MainWindow.Leaving.cs`).
- **Música:** títulos largos que se disuelven, última canción en pausa si se cierra su aplicación y aviso «No hay música sonando».
- **Lector de pantalla:** dice cuántos resultados hay y cuál es el primero.

Encima, `feature/cristal-muestra` y `feature/cristal-menu-y-texto`:

- **Una sola cuenta** de los ajustes del cristal (`GlassChoice`), para la barra y para la muestra de Ajustes (`GlassSample`).
- **El botón se funda en su menú** en 60 ms y la sombra crece con él (`LiquidMenuMorph`, `ContactShadow.Area`).
- **Texto de Windows hasta 225 %** en barra, resultados, pie, avisos y menús (`TextScale.Follow`); las filas crecen. El reproductor llega a 120 % porque su cápsula mide 64. Ajustes, diálogos, bandeja, actualizador, páginas internas y la fila del navegador también: la ventana se ensancha y, con más de 130 %, los controles bajan a su propia línea. `Scout.Screens.Checks` dibuja todas a 150 y 225 % y falla si una corta un texto. El instalador y el desinstalador tienen su propia pieza (`ScoutAccessibility`) y su prueba exige píldoras hasta 225 %. Vista previa y widgets no lo siguen todavía.

Falta: subir la luz un 30 % sobre fondo negro (el manual pide verlo antes), el texto grande en las demás pantallas, y lo del back-end (hora y velocidad de la canción, sugerir nombres de archivos del índice).

## Etapa 3 del manual, vista previa y video: en el código, sin unir y sin verse en la laptop

Cinco ramas apiladas. La primera sale de `feature/cristal-musica`; la del video reúne además `feature/cristal-iconos`.

| PR | Rama | Qué trae | Falta del capítulo |
|---|---|---|---|
| 43 | `feature/cristal-buscar-documento` | Búsqueda en ámbar con cuenta, anterior y siguiente en texto, código, Word, Excel y PowerPoint (`MatchFinder`, `FindBar`, `PreviewView.Find.cs`) | Nada |
| 47 | `feature/cristal-lector-pdf` | Una fila de herramientas, búsqueda en todas las páginas (`PdfEvidence.SearchPages`, hasta 500), marcas y miniaturas (`PreviewView.PdfFind.cs`) | Medirlo con un PDF de cientos de páginas |
| 48 | `feature/cristal-video` | Reproductor nuevo (`VideoStage`). `VideoGlass` usa el sombreador de la barra con una `VisualBrush` del video | Medir cuánto cuesta dibujar los controles. Si pesa, dejar la lente solo en los tres del centro |
| 51 | `feature/cristal-herramientas` | Misma cabecera, papel blanco para Word y Excel, tamaño real en imágenes, diapositivas al lado, ajuste de líneas y salida para lo que no se puede ver (`PreviewView.Tools.cs`) | Nada |
| 64 | `feature/cristal-paginas-html` | Búsqueda en ámbar dentro de páginas HTML sin cambiar la página (`HtmlFind`), y «Documento» o «Código» (`PreviewView.Html.cs`); sin conexión, con un navegador aparte (`PageProfile`) al que no le funciona ninguna dirección | Nada |
| 65 | `feature/cristal-diapositivas` | PowerPoint dibujado como es, sin Office: `SlideDeck` lee, `SlideArt` dibuja (también las miniaturas) y `SlideSelection` deja copiar texto | Hecho en la PR 71 |
| 66 | `feature/cristal-word` | Word dibujado como es: `WordSheet` lee y `WordPaper` lo pone como texto que se selecciona y se copia | Páginas aproximadas, en una hoja continua |
| 67 | `feature/cristal-excel` | Excel dibujado como es: `NumberLook` y `WorkbookLook` leen, `SheetBoard` dibuja solo lo que se ve y deja copiar celdas. Sin estilos en el archivo, se ve la cuadrícula de antes | Filtros; .xls y .ods siguen como antes |
| 68 | `feature/cristal-lugares` | Carpeta con lo que cambió al último y ficha de aplicación con icono, versión y ubicación (`PreviewView.Places.cs`); Ctrl Espacio las abre con la misma cabecera | Versión de accesos que pasan por otro programa |
| 71 | `feature/cristal-vista-pulida` | Sale de `feature/cristal-todo-junto`. Espacio abre el documento al lado de la lista, 55 y 45 % (`MainWindow.Beside.cs`, `PreviewView.Beside.cs`), y Esc regresa un paso cada vez. Excel: iconos y minigráficas (`SheetMarks`). Word: fórmulas en una línea (`OfficeMath`), alto de filas y texto al centro. PowerPoint: sombras. EMF y WMF en los tres (`OfficeMetafile`) | Fracciones y raíces apiladas, sombras de texto, reflejos |
| 73 | `feature/cristal-al-seleccionar` | Sale de `feature/cristal-todo-junto`. Al seleccionar un archivo o una carpeta se ve el documento al lado de la lista, sin ficha ni botones repetidos, y abajo dónde está lo buscado (`PaintPlace`). Espacio lo amplía y Esc lo regresa. Los videos esperan quietos. Sin sitio para 320 px, la lista usa todo el ancho | Nada |
| 104 | `feature/cristal-video-controles` | Los controles del video se van a los 2 segundos aunque el puntero quede sobre un botón, y se reintenta si algo lo impide. `ScreenReader` dice si hay un lector de pantalla | Verlo con un video real |
| Sin PR | `feature/cristal-elegir-resultado` | Sale de `e954f4b`. Cada documento se abre donde dice el resultado: `PassageLocator` busca el pasaje por parejas de palabras en PDF, Word, Excel, PowerPoint, texto, código y HTML. Se leen los archivos que otro programa tiene abiertos (`SharedFile`). La página de un PDF no espera al lector de fondo y enseña una señal si tarda. La foto pulsada se ve en grande en Scout. Enter en una carpeta la enseña en Scout, primero lo que coincide con la búsqueda | Lo que coincide dentro de una carpeta no incluye la búsqueda por significado |
| Sin PR | `feature/cristal-office-real` | Sale de `d0d1b0d`. Word, PowerPoint y Excel ya se dibujan dentro de la ventana de Scout: ahí se usaba siempre el texto de respaldo porque el dibujo solo se pedía en ventanas sin transparencia (`LoadDrawnOfficeAsync`). Word se enseña en hojas completas, una debajo de otra: `WordPages` acomoda cada página sin saber nada de WPF, `WordFonts` le da las medidas de las letras y `WordBoard` dibuja solo las hojas cercanas, con búsqueda, selección y copiado | Verlo con documentos reales. No están: notas al pie en su página, marcas de agua, degradados en las formas de Word ni escritura de derecha a izquierda. `.doc`, `.odt`, `.ppt` y `.xls` siguen en texto |
| Sin PR | `feature/cristal-carpeta-con-vista` | Sale de `feature/cristal-version-2`. Dentro de una carpeta, el archivo elegido se ve junto a la lista, 55 y 45 % (`PreviewView.Inside.cs`). Enter, Espacio o su botón lo ponen en grande con el mismo documento, donde se leía (`LetGo`), y Esc regresa a la carpeta con esa fila elegida | Un video o una página HTML vuelven a empezar al ponerse en grande |
| Sin PR | `feature/cristal-mismo-hallazgo` | Sale de `6ff58ca`. Al agrandar la vista previa, volver al lado de la lista o cambiar la ventana de tamaño, lo encontrado queda otra vez en medio (`PreviewView.Keep.cs`): antes se conservaba la orilla de arriba y, con la página más ancha, salía de la vista. Vale para PDF, Word, Excel, PowerPoint, texto, código y HTML. Si alguien ya movió el documento, no se regresa. Un documento abierto con palabras anteriores se vuelve a abrir con las de ahora | Verlo en la laptop con documentos reales |

Alexis autorizó cambiar `PdfPreview.cs`, `PdfEvidence.cs`, `PdfSelection.cs`, `PdfSelectionOcr.cs`, `PdfGestures.cs` y `HtmlPreview.cs`. La suite `Preview` abre la vista previa real con archivos inventados y deja sus dibujos en `interface-renders`; el video se prueba con una imagen en su lugar.

## Etapa 4 del manual, los widgets: en el código, sin unir y sin verse en la laptop

Ocho ramas apiladas que salen de `feature/cristal-musica`. Se unen en este orden, solo con el visto bueno de Alexis. La última ya trae mezclada la etapa 2 (`feature/cristal-iconos`).

| PR | Rama | Qué trae | Falta |
|---|---|---|---|
| 37 | `feature/cristal-widgets` | Ventana sin reproductor ni volumen: Seguir leyendo, lo que Scout está haciendo, estado del equipo y accesos con su nombre y el icono de cada página (`PageIcons`) | Audífonos: no hay forma oficial de leer su batería |
| 45 | `feature/cristal-temporizador` | `ScoutTimer`, fila «Empezar», pausa, volver a empezar y quitar, y la cápsula de aviso (`NoticeWindow`) | Verlo. La cuenta sigue al cerrar Scout (rama 70), y suena también con Scout cerrado (tarea de Windows, ver recordatorios) |
| 49 | `feature/cristal-ventanitas` | Una ventanita por página, con su navegador (`WebWidgetWindow`, `WebWidgetPage`) y `GlassPlate`. `MainWindow.SmallGlass.cs` reparte el fondo vivo: una ventana chica a la vez, las demás con escarcha | Cuadro fijo de la página dormida; la página lleva la esquina de Windows, no la de 18 |
| 52 | `feature/cristal-avisos` | Avisos de las páginas (`WebNews`, `WebNap`), quinto icono y Novedades | Medir la memoria de dos páginas dormidas. Lo que una página lanza en segundo plano no llega a Scout |
| 55 | `feature/cristal-copiado` | Lo último que copiaste (`CopiedTexts`, `ClipboardWatch` en su propio hilo), apagado de fábrica | Probarlo con un administrador de contraseñas |
| 56 | `feature/cristal-cita` | Tu siguiente cita (`Agenda`, `AgendaReminder`, `CalendarFeed`). El enlace va cifrado en `calendar/`, nunca en las preferencias ni en los registros | Probarlo con un calendario real. Fuera: citas de todo el día y reglas por hora o número de semana |
| 58 | `feature/cristal-avisos-equipo` | Avisos de batería, disco y tareas (`MainWindow.OwnNotices.cs`, de uno en uno) y Ajustes: encender, avisar y texto (`WidgetSwitches`). Apagar una página borra su sesión (`WebSession`) | Probar el borrado con una sesión real. Al juntar con `feature/cristal-ajustes`, dar lugar a sus filas en `Groups` |
| 59 | `feature/cristal-aviso-doblado` | El icono del aviso nace doblado, y este traspaso | Verlo |
| 69 | `feature/cristal-iconos-web` | Sale de `feature/cristal-todo-junto`. `PageIconSource` pide a cada página encendida su icono, sin abrirla y solo a su propio sitio (`www.gstatic.com` para Google Calendar) | Verlo en la laptop. El de Outlook solo existe a 32 px |
| 70 | `feature/cristal-widgets-pulido` | Sale de `feature/cristal-todo-junto`. La cuenta del temporizador se guarda (`TimerFile`), icono junto al título de cada widget, las páginas del menú abren su ventanita, y con Scout oculto la ventana chica lee el escritorio por su cuenta (`AwayGlass`) | Ver el cristal con Scout oculto. Ajuste general de las tres formas de avisar: pide un campo en `Models.cs` |
| 80 | `feature/cristal-widgets-arreglos` | Sale de la base con todo unido. El temporizador se empieza desde la ventana (`TimerIdle`), escribiendo «temporizador 25 min» o por voz (`TryTimerOrder`); botón de widgets en la barra y orden «widgets»; textos de los widgets sin datos; la agenda lee el calendario guardado al abrir (`LoadCalendar`) y dice cuando no hay citas; la música de una página de Scout lleva su nombre y la abre (`PlayingPages`); lo que se abre junto a la barra no cae sobre una ventanita anclada (`BesideBar`), y la anclada que tapa a Scout se hace a un lado, o pasa atrás si no cabe, hasta que Scout se va (`MainWindow.PinnedPages`, `WebWidgetWindow.Aside`) | Verlo en la laptop. La voz depende del dictado |
| Sin PR | `feature/cristal-widgets-ordenar` | Incluye `feature/cristal-widgets-detalles`. La ventana de widgets tiene equis, y con Ordenar las tarjetas son filas cortas que se arrastran (`WidgetsContent.Arrange`, `WidgetOrder`). Un texto copiado se quita solo. Disco y batería marcan lo que queda. Ya está en `feature/cristal-version-2` | Verlo en la laptop |
| Sin PR | `feature/cristal-temporizador-pantalla` | Sale de `feature/cristal-version-2` (a033bd7). La cuenta se queda en la pantalla (`TimerCapsule`): se pega a una orilla, se aparta de lo de Scout (`TimerPlace`), se abre con el puntero y se esconde cuando otro programa llena la pantalla. Al final el aviso sale en su lugar y suena hasta un minuto (`TimerBell`) con uno de cinco tonos propios, hechos con `tools/make_timer_tones.py`, un archivo del usuario o nada. La lista vacía de lo copiado va sin tarjeta y un mismo texto no se repite. El tiempo de la batería solo sale cuando deja de saltar (`SteadyTime`) | Verlo y oírlo en la laptop. No se probó con dos pantallas ni con un juego real |
| Sin PR | `feature/cristal-ventanita-en-su-lugar` | Sale de `feature/cristal-version-2` (e45adb5). La página que se abre desde los widgets crece donde ellos estaban (`BesideBar.InPlace`) y solo baja lo necesario para no tapar la barra. Los widgets se cierran al pasar a otra aplicación (`PutWidgetsAway`), salvo con F8. En una ventanita anclada, Esc cierra Scout y ella se queda | Verlo en la laptop. Una página sin anclar sigue al frente mientras la barra esté abierta. Salir de Scout del todo también cierra las ancladas |

**Entrar en tus servicios** (`feature/cristal-conectar-servicios`, sale de `feature/cristal-pulido-etapa-5`). Lo pidió Alexis.
- `ServicesList`: el último paso del asistente, «Tus servicios», con los seis servicios y su botón para entrar. Entrar en uno lo enciende. Lo decidió Alexis el 27 de diciembre; sustituye a los interruptores del paso 4 y a la tarjeta que salía después.
- Ajustes, Widgets, Accesos web: `AccountLine` pone el estado y un botón bajo cada página encendida. Cerrar una sesión pregunta antes y nombra lo que se cierra con ella.
- `WebSession` sabe si hay sesión por el nombre de una cookie, sin leer su valor. WhatsApp y Outlook no dejan una señal fiable: ahí solo se dice «Ya la abriste».
- Se entra en la página real, dentro de la ventanita. Si no deja entrar, ofrece abrirla en el navegador de siempre.
- `WebSession.SharedWithBrowser` está en `true` en la unión con el back-end: las ventanitas y el navegador de Scout comparten perfil.
- Falta probar con cuentas reales cada servicio. Google puede rechazar navegadores dentro de otra app.
- El primer arranque es un solo recorrido (`MainWindow.FirstRun.cs`): apariencia, atajo, voz y servicios. Al guardar la voz sigue al último paso; al cancelarla vuelve al suyo. El paso pendiente se guarda en `first-run`, en la carpeta de datos, y si se cierra a medias sigue ahí al arrancar de nuevo. Omitir lo termina. Se prueba con `Scout.Startup.Checks --first-run`.

Las ventanas chicas dibujan su tinte y su orilla encima de la lente; no pasan un `GlassLayers`.

## Etapa 5 del manual: en el código, sin unir y sin verse en la laptop

Nueve ramas apiladas; la primera sale de `feature/cristal-musica`. Se unen en este orden, después de la etapa 1.

| PR | Rama | Qué trae | Falta |
|---|---|---|---|
| 41 | `feature/cristal-instalador` | Instalador y desinstalador, siempre oscuros, con anillo de avance | Una instalación real |
| 50 | `feature/cristal-actualizador` | Oferta, descarga, lista para reiniciar y fallo, con un botón principal | Cortar el internet en una descarga real |
| 53 | `feature/cristal-ajustes` | Secciones a la izquierda y tarjetas con el control a la derecha (tabla `Groups`) | Verla sobre el cristal real |
| 54 | `feature/cristal-dialogos` | `ConfirmDialog.Ask` recibe un `Question`: pregunta, consecuencia y botón con el nombre de la acción | Ver el oscurecido sobre el panel real |
| 57 | `feature/cristal-favoritos` | Acciones en la fila elegida (`PageRow`), una equis por carpeta y Deshacer | Arrastrar con el ratón |
| 60 | `feature/cristal-diagnostico` | Tarjetas con anillo, estado y un botón; lo técnico plegado | Dibujar la limpieza |
| 61 | `feature/cristal-paginas` | Modelos (`ModelCard`), voz, asistente de inicio y licencias en Acerca de | Micrófono y descarga reales |
| 62 | `feature/cristal-bandeja` | Filas de 36, sin iconos | Abrirla desde la bandeja real |
| 63 | `feature/cristal-navegador` | Una fila con solo el dominio y candado (`MainWindow.Browser.cs`, `WebAddress`) | Navegar en una página real |

`feature/cristal-pulido-etapa-5` sale de `feature/cristal-todo-junto` y cierra lo que faltaba de la 41, la 50 y la 53. Alexis autorizó cambiar `Updates.Download.cs` (back-end): una carpeta de trabajo puede traer un `package.zip` a medias, se pide solo el resto y la huella siempre cubre el paquete completo. `Setup.Ui` corre en Actions con las animaciones de Windows encendidas, como en una PC normal. La muestra del cristal en Ajustes (`GlassPreview`) usa `GlassSample`, de `feature/cristal-muestra`, con un fondo inventado: el manual pide el mismo sombreador pero no dibuja la muestra.

`Scout.Screens.Checks` abre estas pantallas en Windows con datos inventados y deja sus dibujos en `interface-renders`. Los fondos de esos dibujos son de mentira: no enseñan el cristal. El menú contextual y los desplegables no se tocaron, porque viven en `App.xaml` y `Theme.xaml`.

## Repaso de forma de toda la interfaz (27 de diciembre): sin unir y sin verse en la laptop

Rama `feature/cristal-forma`, encima de `feature/cristal-pedir-musica`. Alexis eligió cada punto con imágenes.

- **Cuadros de confirmación y bandeja** (`MaterialWindow` en `TrayPopup.cs`): esquina de 23 y 19, la orilla de `GlassRim` y Cancelar con relleno. Se aparta del manual, que pide el acrílico de Windows: con esquina propia, Windows no difumina el fondo, así que el material es casi sólido y no sigue el ajuste de transparencia. La ventana mide 12 de más por lado, para la sombra.
- **Interruptor:** `LiquidThumb.AttachToAll()` se enciende al arrancar. Usa `SizeChanged`: `Loaded` no llega a una clase si el control no lo escucha.
- **Casilla `PickBox`** (Theme.xaml) para elegir varias cosas de una lista; lo que se enciende es interruptor.
- **Campos:** `FieldBrush`, `FieldLineBrush` y `FieldFocusBrush` (blanco al 8, 20 y 60 %). El foco se dibuja encima para no mover el texto, y solo si el campo tiene línea.
- **Tarjetas de la vista previa** sin línea; **Ajustes** termina en la misma línea en todas las secciones, tenga barra o no; los **botones sin relleno** empiezan donde el texto (`PageCard.TextLine`).

## La unión con el back-end: en una rama aparte, sin unir y sin verse en la laptop

`feature/cristal-integracion` junta `feature/cristal-todo-junto` (0447bb6), `feature/cristal-texto-ventanas` (6dcf51e) y `feature/cristal-permisos` con `feature/scout-0.14.0-backend` (1904bd2). No se escribe en ninguna de esas ramas.

- Sesión web: ventanitas, panel grande y navegador usan `WebProfile`. `WebWidgetProfile` solo guarda tamaños e iconos. Una página abierta vive en un solo lugar (`MainWindow.WebPages.cs`); apagarla en Ajustes cierra también esa cuenta en el navegador.
- Música: si Windows no puede pausar una página, la isla se lo pide a la página.
- Almacenamiento: «Archivos repetidos» y «Lo que ya no usas» son del back-end con el aspecto nuevo. Todo va a la papelera; si algo no cabe en ella, Windows pregunta antes de borrarlo.
- Órdenes del sistema: se pregunta antes con el diálogo nuevo cuando la orden cierra o apaga algo.
- F8 copia una captura al portapapeles; Mayús F8 deja ver Scout 30 segundos.
- Hecho en el back-end y sin conectar: el grafo de contexto (`LocalContextGraph`). Lo demás se conectó en `feature/cristal-tres-funciones`, que sale de esta unión, con la opción que eligió Alexis:
  - **Adelantar la canción** (`NowPlayingBar.Seek.cs`): se toca o se arrastra la línea de la isla. Cambia el «No se arrastra» del manual. La isla no crece: la línea pasa de 3 a 5, sale la perilla y el tiempo ocupa el lugar del artista. Solo si la aplicación lo permite (`NowPlayingSnapshot.CanSeek`); si no acepta, la línea regresa y se dice.
  - **Completar** (`QueryCompletion.cs`, `InlineCompletion.cs`): el resto de la palabra en gris; lo escribe la flecha derecha. Sale de aplicaciones, comandos y documentos ya encontrados. Solo con el cursor al final, sin selección y si cabe entero. Tab sigue siendo de los filtros.
  - **Órdenes de voz** (`VoiceOrders.cs` decide, `MainWindow.Voice.cs` ejecuta): lo sencillo se hace solo y se avisa, con «Deshacer» en volumen, brillo, silencio, tema, Wi-Fi y Bluetooth. Lo delicado siempre pregunta. Borrar archivos y mandar mensajes no se hace por voz. Lo que no se entiende bien se queda como búsqueda.
  - En `VoiceIntentEngine` se corrigió: el volumen exacto en vez del comando más cercano (60 daba 50), «baja el brillo», «vacía la papelera», «limpia el portapapeles», «cierra Scout», «pon Spotify», «abre la calculadora», y distinguir pausar de reproducir.
  - **Back-end hasta `02f4827`**: se juntó también en esa rama. `Backend.Checks` fallaba porque todo archivo de código bajaba en el orden, aunque tuviera todas las palabras pedidas; ahora ese caso ya no baja (`HybridSearch.cs`, en su propio commit para que el back-end lo tome).
  - **Nombres propios y consultas de dos palabras** (`d5670a4` del back-end): un archivo llamado como lo que se pide («cfe.pdf») conserva su peso aunque se escriba en minúsculas, y «enfriar motor» ya usa el significado. La rareza de una palabra se mide solo entre los resultados de esa búsqueda, así que con pocos resultados una palabra común también puede contar como rara.
  - **Orden por significado** (`HybridSearch.Fuse`): cuando la búsqueda por significado da escala (`SemanticHit.Standout`, desviaciones respecto al promedio de todos los archivos; hacen falta 20 o más), el orden es esa distancia más las palabras pedidas que tiene el archivo, y no la suma de puestos. La fórmula es de DigUp (MIT). Con 90 archivos inventados y 62 búsquedas: 47 primeros antes, 54 ahora, 60 DigUp. No cambia el índice.
  - **El nombre en el significado** (`SemanticStore.Names.cs`, `SemanticNamePass`): cada archivo tiene un vector más, hecho con su nombre y el principio del texto, en la tabla aparte `semantic_names`. Un archivo vale lo que su mejor fragmento o su nombre, lo que quede más cerca; el texto que enseña no cambia. Al final de cada pasada se completan los que faltan, de 16 en 16 y, si es automática, hasta 10 minutos por vuelta: un índice de antes se completa solo, sin tocar sus vectores. Con las mismas 62 búsquedas: 58; con 42 nuevas y 428 archivos: 39 (36 sin nombres, 40 DigUp). Falta verlo con el índice real de la laptop.
  - **Archivos de programas al final** (`FileUse`): lo que dejan los programas en el disco (datos, registros, idiomas, licencias, extensiones que nadie abre a mano, todo lo de AppData y Archivos de programa) va después de lo de la persona, en su propio grupo, y no gasta los lugares de las búsquedas por nombre, por texto ni por significado. No se esconde: escribir su extensión o su nombre completo lo trae primero. Una sola palabra ya usa el significado. Con 1,322 archivos inventados, 894 de ellos de programas con texto, y 128 búsquedas: de 92 a 96 primeros, y los archivos de extensión rara entre los diez primeros bajan de 302 a 5.
  - **Carpetas de programas** (`ProgramFolderMap`, `ProgramFolders.cs`; rama `feature/cristal-significado-mas`): un `.txt`, `.html`, `.csv` o un dibujo no dice de quién es, pero lo que tiene alrededor sí. Con los nombres ya guardados, Scout reconoce las carpetas con un programa instalado (un `.exe` y tres `.dll` o más) y las que están llenas de datos (12 archivos o más, 7 de cada 10 de programa), en cualquier parte del disco. Nunca lo son la carpeta elegida, Descargas, Documentos, Escritorio y parecidas, ni las que tienen un proyecto; los PDF, los de Office y las fotos de cámara no se juzgan así. Con el mismo juego de 128 búsquedas: de 96 a 115 primeros, sin rehacer el índice. Es ruido inventado: falta verlo con los programas de la laptop. Además, una sola palabra que también abre algo de Scout («mascota», «fondo») ya busca por significado, y el código fuente ya no gana con una sola palabra. **Estado** dice cuántos nombres faltan por aprender.
  - **La coincidencia que se enseña es la que se halló** (`WordEvidence`, `HybridSearch.Fuse`, `ContentCandidateFusion`): Alexis vio en su laptop textos que llevaban a otra página y resultados que no venían al caso. El fragmento y su página o momento salen siempre del mismo hallazgo; si el texto no sabe su página, `Hit.Media` va vacío y la vista previa busca las palabras. «De» y «la» ya no eligen la página ni el momento. La palabra completa va antes que las que solo empiezan igual («mole» y «molestia») en documentos, PDF, texto reconocido y audio. Un documento sin ninguna de las palabras solo sale si está entre los 12 más cercanos por significado; antes se rellenaba hasta 100 (mediana de 100 a 23 resultados en las 128 búsquedas, con los mismos aciertos). Fotos, audio y video quedan fuera de ese límite. Pendiente: una página de PDF sin texto todavía puede ganar por su imagen.
  - **Filtros a la vista** (`SearchFilters`, `MainWindow.Filters.cs`; reemplaza «salen al pulsar Tab»): Todo, Documentos, Fotos y Más salen con cada búsqueda; Tab los recorre sin salir de la caja y Más abre la lista con aplicaciones, videos, audio, todos los archivos e Internet. Elegir un tipo es lo mismo que escribirlo (`tipo:imagen`), y lo escrito manda. **Fotos** (`PhotoTile`, `PhotoShelf`, `MainWindow.Photos.cs`): la misma lista en cuadrícula de tres, con la miniatura que guarda Windows; en Todo, tres fotos o más salen en una fila bajo los resultados y no entre los documentos.
  - **Pedir una canción** (`MusicOrder.cs` entiende, `MainWindow.MusicOrder.cs` abre; rama `feature/cristal-pedir-musica`): «reproduce X en Spotify», Apple Music o YouTube Music. Escrito sale una fila alta con «Buscar»; dicho, se abre la ventanita con la búsqueda hecha.  Sin decir dónde, usa la última página de música abierta (`WebWidgetProfile/music.txt`, solo su nombre). «Pon X» sin decir dónde sigue abriendo aplicaciones. Falta probarlo con cuentas, micrófono y música reales. **Suena sola** (rama `feature/cristal-suena-sola`, 28 dic; Alexis cambió su elección anterior y la quiso en los tres servicios sabiendo que las condiciones de Spotify y YouTube hablan de medios automáticos): `SongPress.cs` toca reproducir una vez por orden. Apple Music: primer resultado y ahí su botón (en un artista, su canción más conocida). Spotify: el mejor resultado si es artista o álbum; si no, la primera canción. YouTube Music: va a la primera canción y la página la pone. Si en 20 segundos no hay qué tocar, queda la búsqueda a la vista. «Busca X en…» solo busca. Visto con las páginas reales sin cuenta: Apple Music suena (el fragmento), Spotify oye el botón y pide entrar; YouTube Music no se pudo ver. Los selectores son de las páginas: si cambian, se vuelve a la búsqueda.
  - **De la barra a la isla** (rama `feature/cristal-cancion-desde-barra`, opción A de Alexis): sin decir dónde, debajo de la fila alta salen en «También en» las otras páginas de música encendidas. La ventanita abierta por una orden, escrita o dicha, se cierra sola cuando la canción empieza y queda la isla (`LeaveOncePlaying`; `SongWait.cs` distingue la canción nueva de la anterior). Solo una vez por orden; si está anclada, si la isla no tiene qué enseñar o si pasan cinco minutos, se queda abierta. Si la página estaba en el panel grande sin verse, pasa a la ventanita.
  - **Una música a la vez** (rama `feature/cristal-un-servicio-a-la-vez`): cuando una página de música empieza a sonar (ventanita o panel grande), la que sonaba baja en 450 ms y se pausa (`MainWindow.OneMusic.cs`, `SongFade.cs`); su volumen propio vuelve a donde estaba. Se le piden al navegador todos los reproductores de la página, porque varios sitios los tienen fuera del documento. Las aplicaciones instaladas de música (Spotify, Apple Music, iTunes) solo se pausan, sin fundido; si es la aplicación la que empieza, la página sí baja. Un video en el navegador del usuario o una nota de voz no cuentan. Probado en Windows con páginas inventadas; falta con cuentas reales y con aplicaciones instaladas.
  - **Órdenes escritas de los widgets** (rama `feature/cristal-ordenes-escritas`): lo que hacen los widgets y la música se pide en la barra o de voz y sale como primera fila (`WidgetOrders.cs` entiende, `MainWindow.WidgetOrders.cs` hace). Pausa, reanudar, siguiente, anterior, widgets, WhatsApp y las demás páginas, temporizador en marcha, lo copiado, seguir leyendo, agenda, equipo y tareas. Solo cuenta si toda la frase lo dice. Lo que se llame igual queda debajo; sin música o con la página apagada, un archivo o una aplicación con ese nombre exacto va primero. Una página encendida va antes que la aplicación instalada con el mismo nombre. Antes, «pausa» llevaba a pausar el índice y las páginas no salían en el buscador.
  - **Pausa y reproducción** (rama `feature/cristal-pausa-y-play`): la fila «Reproducir / pausar» mandaba la tecla de Windows con Scout delante y se perdía siempre; la isla y las órdenes daban por hecho lo que Windows solo había pasado a la página. Ahora todo entra por `MainWindow.Playback.cs`: pide a Windows, mira en la página si de verdad paró o siguió (`PagePlayers.cs`) y, si no, se lo pide a la página. Si nada responde, se dice. «paus» ya ofrece pausar mientras suena algo.
  - **Más formas de pedir lo que ya había** (rama `feature/cristal-mas-ordenes`): `WidgetOrders.Commands.cs` reconoce la frase entera («toma una captura», «vacía la papelera», «abre la carpeta Documentos», «pausa el índice», «ver atajos», «adelanta 30 segundos», «¿qué canción es esta?») y `MainWindow.CommandOrders.cs` lo hace, escrito o dicho. Lo que vacía o cierra sigue preguntando. Las cuentas con palabras («cuánto es 240 por 12», «el 15 por ciento de 320») las traduce `SpokenSum.cs` a signos para la calculadora; sin «cuánto es», «dos por dos» o «1920 x 1080» siguen siendo búsquedas. Probado en Linux; falta oírlo en la laptop.
  - **Ventanas y equipo** (misma rama): `MainWindow.MachineOrders.cs` cierra una aplicación o va a ella por su nombre (`OpenApps.cs` la busca entre las ventanas abiertas; cerrar pregunta antes y nunca es a la fuerza), pasa la ventana a la otra pantalla, silencia el micrófono de Windows y dice qué usa la memoria. «Apaga la compu en 30 minutos» usa la cuenta del temporizador, avisa un minuto antes con «Cancelar» y se cancela si se cierra Scout; no se usa la espera de `shutdown.exe` porque cierra a la fuerza lo que no se guardó. Sin comprobar con dos pantallas ni con un micrófono de verdad.
  - **Ventanas por su nombre** (`feature/cristal-ventanas-por-nombre`, `MainWindow.Arrange.cs`): «maximiza Chrome», «minimiza Word», «restaura…», «pon Excel a la izquierda» o «a la derecha» y «pasa Chrome a la otra pantalla». Sin abrir pero instalada, la abre y la coloca; minimizar o restaurar hablando dice que no está abierta. Las formas de pedirlo están en `Arrangements` (`WidgetOrders.Commands.cs`). «Cambia a Chrome» ya no encoge una ventana maximizada (`RunningApps.Activate`).
  - **Lo de Scout por su nombre** (`feature/cristal-lo-de-scout`, `ScoutPlaces.cs`): «almacenamiento», «ajustes», «modelos» o «widgets» abren lo de Scout, con lo de Windows debajo; «de Windows» lo cambia. Con el nombre completo no se buscan archivos.
  - **Lo que ninguna regla conoce** (misma rama, `IntentGuess.cs`, `MeantOrder.cs`, `MainWindow.Meant.cs`): una tabla de 862 KB aprendida de ejemplos dice qué se pide y, si duda, se pregunta al modelo de significado si ya está encendido. Escrito sale primero como sugerencia, con los archivos debajo; dictado es la pregunta «Tal vez querías…». Nunca hace nada por su cuenta. En 116 frases que no había visto acierta 105, y 108 con el significado; antes, con reglas, cerca de una de cada cuatro. Para enseñarle otra forma se añade a `tools/Scout.Learning/Ejemplos/ordenes.txt` y se corre `Scout.Learning`; las `frases-nuevas*.tsv` de `LauncherState` solo miden y nunca se copian ahí. Falta la laptop.
  - **«Pausa» que no paraba** (`feature/cristal-pausa-que-para`, `MainWindow.Playback.cs`, `PagePlayers.cs`): antes de contestar se vuelve a preguntar a Windows qué suena, y en una página que se oye se buscan también los reproductores que no están a la vista. El registro guarda `playback`: lo pedido, la respuesta y, a los 2,5 s, si algo siguió sonando. Falta confirmarlo en la laptop.
  - **Dónde va una ventana, dicho de cualquier forma** (`feature/cristal-a-la-derecha`, `WidgetOrders.Places.cs`): «ponlo a la derecha», «mándala al lado izquierdo», «Chrome del lado derecho», «pon a la derecha Word», «maximízalo», «quiero que lo pongas en la mitad derecha». Sin nombre es la ventana que estaba enfrente; en «abre Chrome y ponlo a la derecha», la que se acaba de abrir. Lo que el dictado suele oír mal está en `MovingSlips`, supuesto y no medido con voz. Una forma nueva se añade primero a `PlaceChecks.cs`. «A la derecha» solo, sin nada más, sigue siendo una búsqueda. «Abre Chrome a la derecha» o «en la otra pantalla» (`feature/cristal-abre-y-coloca`) la abre y la coloca, o mueve la que ya está abierta; una ventanita de Scout solo se abre, en su sitio de siempre.
  - **Correcciones y titubeos al hablar** (`feature/cristal-correcciones`, `SpokenRepair.cs`): «pon a Molotov, no, mejor a Caifanes», «al ochenta, no, al treinta», «eh, este, abre el, abre el Excel». Solo con lo dictado, en las palabras en vivo, en las finales y en las del segundo oído (`DictationController.Meant`). La corrección se acepta solo si lo que queda es una orden que Scout puede hacer, o una búsqueda; si no, las palabras se quedan como se oyeron. Lo que se anota no se toca, y en un recordatorio solo cambia la hora. Una forma nueva, o una frase que no debe tocarse, se añade primero a `RepairChecks.cs`.
  - **«Pon algo de música»** (`feature/cristal-algo-de-musica`, `MusicOrder.Vague`): sin pedir nada en particular, suena algo de sus favoritos en el servicio que diga; en YouTube Music empieza por una canción al azar de las que se ven, en Apple Music y Spotify por donde empiece su botón. Sin decir servicio, primero sigue lo que estaba en pausa. «Pon música» antes regresaba una canción.
  - **«Tal vez querías»** (`feature/cristal-tal-vez-querias`): lo dictado que no es una orden pero se parece a una se pregunta en la cápsula, «¿Maximizar Google Chrome?», con «Buscarlo» y «Hacerlo», en vez de buscarse; se contesta también con «sí», «no» o «búscalo». Alexis eligió esta forma (29 dic). `OrderGuess.cs` compara la primera palabra con los verbos y solo propone lo que se puede hacer en ese momento; `GuessChecks.cs` guarda lo que debe proponer y lo que nunca. Lo escrito se busca como siempre.
  - **Recordatorios, notas, fechas y búsquedas en internet** (misma rama): `WidgetOrders.Assistant.cs` y `ReminderText.cs` entienden «recuérdame a las 5 llamar al doctor», «pon una alarma a las 7», «apunta comprar leche» y «busca tacos en YouTube»; `DateAnswers.cs` contesta «cuántos días faltan para el 15 de enero» y «qué hora es en Tokio» sin internet. La fila enseña el día y la hora antes de aceptar; sin hora, la pregunta. `AssistantList` y `AssistantFile` guardan recordatorios y notas en `assistant.bin`, cifrado para ese usuario. Avisan (`CheckReminders`, cada 5 s) también con una película delante, hasta que se contestan. **Con Scout cerrado del todo** (`feature/cristal-ordenes-seguidas`): `ReminderWake` deja en el Programador de tareas de Windows la hora de lo próximo y la de la próxima alarma o temporizador (`ScoutReminderTask`, dos tareas del usuario, sin contraseña ni permisos de administrador y sin decir de qué tratan), y a esa hora Windows abre Scout oculto. Solo la alarma y el temporizador despiertan una laptop dormida, si Windows lo permite. Si estaba apagada o dormida, Scout se abre al volver a entrar o al desbloquear y dice «Era para…». El desinstalador quita las dos tareas. Prueba real, cerrando Scout: `--closed-reminders`. Tarjeta «Recordatorios y notas» en los widgets, solo si hay algo. **Recordatorios que no se pierden** (`feature/cristal-recordatorios-firmes`): si la frase llega cortada, Scout espera 3,5 s antes de darla por terminada (`VoiceOrders.UnfinishedPause`), guarda la hora y pregunta «¿Qué te recuerdo?» o «¿A qué hora?», y lo siguiente que se diga lo completa (`TryRest`); sin respuesta, las palabras quedan en la barra. Se corrige con «mejor que diga…» y «agrégale…», con Deshacer (devuelve la frase) o tocándolo en los widgets. Se repiten con `Repeat`: todos los días, los lunes y jueves, de lunes a viernes, cada 8 horas; cada mes no. `AssistantFile` escribe hasta el disco y conserva la copia anterior (`.before`), usada si la última está dañada; si no se pudo guardar, lo dice. Una alarma sin contestar vuelve a sonar cada 5 minutos, cuatro veces en total, y suena aunque el temporizador esté en silencio. Las frases que entiende están en `ReminderChecks.cs`: una forma nueva se añade primero ahí. Falta verlo en la laptop y oírlo con un micrófono.
  - **Ajustes tras la prueba en la laptop** (rama `feature/cristal-ordenes-claras`): «recuérdame a las ocho veintitrés» se quedaba con las ocho y pasaba a mañana; ahora cualquier minuto cuenta si detrás no va algo que se pueda contar («a las 8 20 correos» son veinte correos). En Spotify, `PlayFirst` vuelve a tocar hasta cuatro veces si no suena y el botón no dice «Pausar»; sin cuenta, abre su invitación a entrar, avisa y espera cinco minutos para tocar la canción. Falta verlo con una cuenta real.
  - **La intención de lo pedido** (misma rama): `SearchQuery.Request.cs` separa lo que se busca de dónde («busca cocodrilo en mis fotos», «los PDF que descargué ayer», «busca notas en la carpeta Escuela») y lo dice en `AskedMode`; `FollowRequest` mueve el selector, sin quitar lo elegido a mano. `OwnMusic.cs` reconoce los favoritos y las listas del usuario, y `PlayOwn` los busca en su biblioteca del servicio: si no están, o hay varias que podrían ser, avisa y no toca otra cosa. `GeneralQuestion.cs` lleva a internet las preguntas de cultura general; las que hablan de algo del usuario se quedan en sus archivos. Las frases están en `RequestChecks.cs`: una forma nueva de pedir algo se añade ahí primero. Falta verlo con cuentas reales: las listas de Spotify y YouTube Music solo se han probado con páginas inventadas.
  - **Varias órdenes, para luego y seguir con lo último** (rama `feature/cristal-ordenes-seguidas`): `OrderPlan.cs` parte «pon pausa y abre Word» solo si cada parte es una orden por sí sola, y separa la hora de «baja el volumen al 20 en media hora». Lo programado se guarda con los recordatorios (`Reminder.Does`); si Scout estaba cerrado a esa hora, lo ofrece y no lo hace. Lo que vacía, cierra o apaga no se programa. `RunSteps` junta los avisos en uno y nombra lo que falló. `OrderFollow.cs` entiende «más», «otra vez», «deshazlo» y «mejor a las 9» durante cinco minutos tras la última orden. `OrderModes.cs` y `PreferencesWindow.Modes.cs` son los modos del usuario (Ajustes, Voz): un nombre y sus órdenes, escritas como se pedirían; debajo se lee lo que entendió. Si una parte no se entiende, el modo no hace nada y dice cuál.
  - **Archivos por cuándo llegaron** (misma rama): `MainWindow.FileOrders.cs` abre lo último que se descargó, la última captura o el último PDF, foto o documento de Word; «mis capturas» las enseña en la cuadrícula de fotos y «crea una carpeta» pregunta el nombre. Un programa descargado no se ejecuta: se enseña en su carpeta (`NewestFile.Runs`).
  - Pruebas: `Scout.Startup.Checks --voice-orders` da las órdenes en la ventana real; `Screens` dibuja la línea y el texto gris. Falta oírlo con un micrófono y una canción de verdad.

Pruebas: `.github/workflows/integration.yml` corre todas las suites sobre la unión y sobre el back-end solo, para saber de dónde viene cada fallo. `Scout.Startup.Checks --web-pages` prueba sesión y música sin internet.

Pruebas que ya fallaban en el back-end solo, y su causa:

- `Metadata`: era un fallo de Scout. La vía rápida al abrir el catálogo daba por buenos los disparadores con solo ver uno; ahora mira los nueve que sabe reparar.
- `Extraction` y `Jobs`: el back-end ya lee varios archivos a la vez y las pruebas contaban uno por turno. De paso apareció un fallo de Scout: al cancelar un turno, solo el primer archivo recién cambiado volvía al frente de la cola, y los otros perdían su lugar. Tiene su propia prueba.
- `Actions`: era un fallo de Scout. «oscurecimiento» ya no encontraba su ajuste.
- `Health`, `Core01` y `KeyBridge`: las pruebas se habían quedado atrás de cambios hechos a propósito (un argumento nuevo, «buscar» no se busca, un cuadro de video se abre en su propio instante, el número de versión, que ahora se lee del repositorio).

**Páginas a su medida** (rama `feature/cristal-ventanitas-web`): `PageFit` sabe el ancho que pide cada página y `PageFitter` la reduce con el zoom del navegador, hasta 60 %; la usan la ventanita y el panel grande. Medido sin sesión: WhatsApp pide 580 y Spotify 800; Apple Music y YouTube Music caben en 370. Lo demás se aprende al abrir la página. No se toca nada de la página, porque las condiciones de los cuatro servicios lo prohíben. La ventanita lleva atrás y adelante cuando hay a dónde ir; un enlace que pide otra ventana se abre en Scout si es del mismo servicio y en el navegador del usuario si no (`PageLinks`). **WhatsApp con chats** (rama `feature/cristal-whatsapp-completo`, opción A de Alexis, 29 dic): con sesión, la lista se lleva casi la mitad y a la conversación le quedaban 290 de los 400 que pide una foto. Ahora cuenta como página de 880 y abre de 780 por 620, con la letra al 85 %; el tamaño que alguien eligió se queda. Calculado sobre una foto de la laptop, sin verse aún. Falta medir los calendarios con sesión.

**Portada de música** (rama `feature/cristal-musica-recibe`, elegida por Alexis el 27 dic): las ventanitas de Spotify, Apple Music y YouTube Music abren con `MusicWelcome`: buscar (`MusicOrder.Address`), lo que suena (el mismo `SystemMediaWidgetService` de la isla, que no cambia) y tres atajos (`MusicPlaces`). La página no se carga hasta que se usa uno. `WebWidgetWindow.Welcome.cs` lleva el paso de una a otra: atrás sin historial, o el icono, regresan a la portada y la música sigue. Entrar para iniciar sesión o con una canción pedida va directo a la página. Buscar otra cosa recarga la página y corta la canción; la portada lo dice antes. Falta verla en Windows con música real.

**Portada de los calendarios** (rama `feature/cristal-calendarios-recibe`, elegida por Alexis el 27 dic; WhatsApp no lleva): Google Calendar y Outlook abren siempre con `CalendarWelcome`: hasta tres eventos del enlace iCal ya conectado (`CalendarFeed`, la misma lectura del widget de agenda), abrir el calendario y evento nuevo (`CalendarPlaces`). De la página no se lee nada. Scout guarda un solo enlace: la portada del otro servicio lo dice y ofrece cambiarlo, sin enseñar eventos ajenos. Los eventos de todo el día no salen, y cuando no hay otros se avisa. Falta verla en Windows con un calendario real, y comprobar con sesión que «Evento nuevo» abre el formulario. Las portadas miden de nuevo todo su contenido cada vez (`WebWidgetFrame.HeightWithWelcome`): lo que llegaba con la portada ya medida, como la canción al abrir, no contaba y la ventanita quedaba cortada (visto en la laptop el 27 dic; prueba `GrowWelcomes` de Theme).

Una página del navegador o de una ventanita pregunta antes de leer lo copiado o mandar avisos (`PagePermission`). La respuesta se guarda con la sesión. Se ve y se cambia en Ajustes, Widgets, «Permisos de las páginas» (`PermissionLines`, rama `feature/cristal-permisos`): la lista es de Scout (`PagePermissions`, en `WebProfile/permissions.json`) y el navegador recibe cada cambio en cuanto haya una página abierta, antes de cargarla. Los avisos de un acceso web encendido los decide su propio interruptor y no salen en la lista.

### Las páginas web por detrás (rama `feature/cristal-paginas-agiles`, sin verse en la laptop)

- **Rendimiento:** la página del panel grande se leía como parte del escritorio, y cada cuadro suyo obligaba a leer, desenfocar y dibujar todo el cristal. Ahora `MainWindow.FollowPages` deja fuera, con la misma regla que la ventana principal (F8 incluido), la página del panel grande, las ventanitas, la ventana de inicio de sesión y la vista previa HTML. Además `DesktopFrameStream` compara sin copiar, y lo que queda a más de 60 DIP hacia adentro de una página, que ningún cristal enseña, lo mira diez veces por segundo. La orilla sigue en cada cuadro. Falta medirlo en la laptop.
- **Música:** una ventanita se dormía en cuanto se escondía en silencio y podía cerrarse entre dos canciones. Ahora espera 3 minutos de silencio para dormir y 15 para cerrarse (`WebNap.Quiet`). En el panel grande, la canción siguiente cancela la espera.
- **Avisos:** Scout solo oye los avisos que lanza la propia página. Los que la página le pide a su service worker se lanzan ahora desde la página (`WebNap.NoticeScript`). Los que nacen dentro del service worker siguen sin llegar; en ese caso queda la cuenta del título. Otro mensaje de una conversación ya contada también avisa.
- **WhatsApp sigue conectado** con Scout oculto, con la memoria al mínimo que permite el navegador, en vez de despertar cada 2 o 5 minutos. Con ahorro de batería o sin red vuelve a dormir. Google Calendar y Outlook siguen despertando cada tanto. Falta medir su memoria.
- **«Abriendo» hasta que se pueda usar** (rama `feature/cristal-pagina-lista`): antes se quitaba cuando la página llegaba, aunque siguiera vacía. Ahora la página se dibuja y toma su tamaño por detrás, y sale cuando ya tiene algo que tocar, hay contenido en el centro y no solo el marco con una rueda, y lleva unos 0.6 s quieta (`PageCalm`). Una página claramente dibujada sale aunque siga pidiendo cosas: Spotify nunca se quedaba quieta y agotaba los 10 s en la laptop de Alexis. Un atajo de la portada sigue el enlace de la propia página, si lo tiene, sin recargarla ni cortar la música (`PageStep`). Atrás hacia una página que se recarga también enseña «Abriendo». A los 10 s de haber llegado sale como esté. Si en 25 s no llega nada, lo dice y deja reintentar; si llega después, sale sola. Moverse dentro de la página no vuelve a «Abriendo». No se dejan páginas abiertas de antemano, para no gastar memoria. Falta verlo con las páginas reales.
- **Contornos vacíos en el escritorio** (rama `feature/cristal-sin-contornos`): el navegador de una ventanita va en una ventana propia. Si la ventanita se minimizaba, se cerraba y Windows la restauraba, esa ventana volvía sola: vacía, con el borde de Windows y recibiendo los clics. Además, al irse Scout, el cristal cambiaba en todas sus ventanas, también en las escondidas, si salen en las capturas; en el video de Alexis aparecen justo entonces, junto con un cuadro blanco del panel grande. Ese segundo caso no se pudo ver en las máquinas de prueba. Ahora solo Scout puede enseñar esa ventana (`StayAway`), a las escondidas no se les cambia nada (`LiquidBackdropCapture.Follow`) y ya no lleva borde de Windows. Una ventanita minimizada vuelve con su página en su lugar. Repetido en Windows con `LeftoverWindowChecks`; falta confirmarlo en la laptop.
- **Cerrar sesión y abrir antes** (rama `feature/cristal-sesion-y-apertura`): cerrar la sesión de una página borraba sus cookies, también las del sitio donde se entra, pero lo demás que guarda el navegador solo de la dirección de la página; ahora se vacían todas (`WebSession.Origins`). Comprobado sin cuenta en el sitio real: al empezar a entrar, `idmsa.apple.com` solo deja cookies, que ya se borraban, así que esto no demuestra por qué Apple no reconoció a Alexis después de salir. El texto añadido para oír avisos ya no se mete en las páginas donde se entra ni en las de música. La página de música se carga detrás de su portada y, si se cierra sin entrar, duerme y se va a los tres minutos. «Abriendo» termina en cuanto la página está dibujada, sin esperar a que conteste: Apple Music, con lo suyo ya guardado, se dibujaba en medio segundo y se enseñaba a los cuatro (medido en Chromium, en Linux y sin sesión). **Falta:** verlo en la laptop con cuentas y medir la memoria de la página que se carga antes.
- **Páginas del panel grande, escondidas** (misma rama, `MainWindow.IdlePages.cs`): antes se dormían a los tres minutos pero no se cerraban nunca, y con una sonando ninguna descansaba. Ahora cada una va por su cuenta: a los tres minutos se cierra; si había sonado, duerme a los tres y se cierra a los quince. No se toca la que suena, la que tiene algo en marcha aunque esté en silencio (`PagePlayers.Goes`) ni la que descarga. La que está en silencio también se respeta en las ventanitas. Una página conocida vuelve donde estaba. Un video a pantalla completa ocupa el monitor y no solo el panel. **Falta:** verlo en la laptop con un video de YouTube y medir memoria y procesos.
- **Una sola cosa sonando, en cualquier página** (misma rama; Alexis, 30 dic: de YouTube Music a Apple Music sonaron las dos y el widget se quedó con la primera). Vale para toda página de Scout: ventanitas, panel grande y ventanas emergentes. `PageSound.cs` y `PagePlayerLog.cs` siguen los reproductores desde el navegador, por si no oye una canción protegida. Un sonido de menos de cinco segundos no detiene nada. Una página que no se detiene en 1,2 s se queda sin sonido hasta que se detenga (`Stopped` en `MainWindow.OneMusic.cs`): antes, si tardaba más de cuatro segundos en contestar, seguía sonando para siempre. El widget prefiere lo que suena a lo que Windows dice que es lo actual. **La causa en su laptop no está confirmada:** se repite el efecto con una página ocupada, no con sus cuentas.
- Pruebas: `Widgets` (tiempos y cuenta) y `Scout.Startup.Checks --web-pages` (captura, avisos y sueño, con páginas inventadas).
## Menos trabajo en reposo y repaso de fugas (27 de diciembre): sin unir y sin verse en la laptop

Rama `feature/cristal-menos-trabajo`. Medido en Linux con la base real y un diario de Windows simulado, 10 minutos con Scout oculto y sin tocar ningún archivo:

| | Antes | Ahora |
|---|---|---|
| Sincronizaciones forzadas del disco | 573 | 120 |
| Escrituras | 11 617 | 3 404 |
| Archivos temporales de la base que se crean y borran | 2 255 | 251 |
| Procesador por pasada | 10 ms | 6 ms |

- El diario de cambios contesta de memoria mientras nada cambie, y la posición de lectura del diario de Windows se guarda una vez por minuto o con el primer cambio que importa. Un cierre brusco relee como mucho ese tramo; no se pierde ningún cambio.
- El medidor de la tarjeta gráfica solo corre mientras el análisis lo consulta y se apaga a los 30 segundos. Falta medir en la laptop cuánto ahorra.
- La portada de la canción se lee una vez, no en cada aviso de posición (hasta 512 KB cada uno).
- Los últimos PDF vistos (hasta 64 MB) se sueltan un minuto después de ocultar Scout.
- Lo que un corte de luz, un cierre forzado o una actualización dejan en la carpeta temporal (pedazos de páginas, texto, audio, el paquete completo) se borra al día siguiente.
- Los detalles técnicos de Estado ya no releen los dos registros cada segundo.
- Quitar o devolver la búsqueda de Windows llama a las herramientas del sistema por su ruta completa.
- Revisado sin encontrar fallos: actualizaciones, instalador, servicio NTFS y su canal, ayudante de teclado, calendario, vista previa de HTML, permisos de páginas, descarga de modelos y registros.

## El dictado (27 de diciembre): en `feature/cristal-dictado`, sin unir y sin verse en la laptop

Alexis lo probó y no escribía nada. Quiere que el texto salga en la barra mientras habla y que la orden se entienda al terminar.

- **Scout pedía a Windows un modo que deformaba la voz.** `AudioCategory_Speech` activa un procesado de Windows. Con un cable de sonido virtual, el parecido con la grabación original baja de 0.99 a 0.62 y Whisper escribe otra cosa. Se quitó del dictado y de «Hey Scout», que tienen que oír lo mismo. No está probado que la laptop falle por esto. Un perfil de «Hey Scout» grabado antes puede pedir grabarse otra vez.
- **Se callaba los fallos.** Si el motor no arrancaba, fallaba al transcribir o el micrófono no daba sonido, el botón seguía «escuchando» sin decir nada. Ahora lo avisa en el momento, con «Reintentar», y con el nombre del micrófono si no llega sonido. Queda anotado en el registro de fallos, sin lo que se dijo.
- **Se quedaba en frío.** Cancelar u ocultar Scout cerraba el motor a medio cargar, y el siguiente intento empezaba de cero. Ahora la petición termina y el motor queda listo.
- **Si la gráfica falla**, sigue con el procesador y el modelo que le toca, hasta cerrar Scout. El tope de memoria del proceso pasa de 2 a 3 GiB, porque el modelo grande ya ocupaba 1.6.
- **Los límites de tiempo no cortaban nada:** las tuberías ignoran la cancelación una vez que empieza la lectura. `DictationFraming` corta la espera. Con eso el proceso también se cierra solo cuando no se usa.
- **Texto en vivo:** las pasadas parciales (`TranscribePartial`) analizan solo lo dicho y no 30 segundos. La pasada final sigue completa.
- **Termina solo** tras 1.8 s de pausa, o a los 6 s si no oyó ninguna voz. Los umbrales están sin calibrar con una voz real.
- **Mientras escucha**, la barra vacía dice «Te escucho…», sin avisos aparte.
- **Escrito o dicho, lo mismo:** al pulsar Entrar, una orden de dos palabras o más pasa antes por las reglas de las órdenes de voz (`TryWrittenOrder`), si no se eligió otra fila. Abrir aplicaciones sigue como estaba.
- El registro guarda cuánto tardan el motor (`engine-ready`) y las primeras palabras (`first-words`), con el momento en que se oyó la voz por primera vez. Cuando la frase no se repasa con el modelo grande, `not-heard-again` dice por qué: sin descargar, cargando, tarde, lento o con fallo. Al modelo grande se le da medio segundo de silencio delante (`CarefulHearing.LeadIn`): con voz baja y ruido de cuarto, en 1049 grabaciones artificiales, de 13,1 a 12,0 % de palabras mal; con sonido limpio no ayuda. Durante el silencio TinyASR sigue adivinando el último sonido: si no ha sonado nada más (`soundAt`), sus palabras de más no hacen que el modelo grande escuche otra vez, y deja de repasar para no quitarle procesador. El silencio se mira aparte (`FollowSilenceAsync`), sin esperar el turno de TinyASR; en Windows, sin tarjeta gráfica y catorce dictados seguidos, el texto final llega entre 0,3 y 1,8 s después de la pausa y antes tardaba hasta 5,2. El modelo grande empieza a repasar a los 0,4 s de silencio, sin esperar a que Scout deje de escuchar (`HearAhead`), con prioridad normal mientras alguien espera, y se carga después del motor en vivo. Si llega tarde dos veces seguidas ya no se le espera. `careful-loaded` y `careful-took` dicen en qué tarjeta y cuánto tardó de verdad. Cargado solo por abrir la barra se suelta al minuto (`UnusedAhead`), y volver a abrirla no lo alarga; después de dictar espera cinco, y hasta veinte si está enchufada, en la tarjeta gráfica y sin otro programa que la necesite (`UnusedPluggedIn`). Ocupa 2,6 GB de la tarjeta. Con ella se carga sin dejar el archivo en la memoria del proceso (`--load-mode none`); cuánta memoria normal ahorra está sin medir en una tarjeta de verdad. En la laptop de Alexis tardó 19 y 20 s en cargar: `careful-stages` dice en qué (u programas comprobados, c tarjeta elegida, b empieza, r leído, h escucha, f primera respuesta, en milisegundos desde el inicio).
- **A quién se le cree** (`SecondHearing`): al modelo grande siempre que oyó algo, aunque se parezca poco a lo escrito en vivo o aunque en vivo no saliera nada. Con ruido o música sin voz se queda callado. La única excepción es una orden que el texto en vivo sí tenía entera y el grande no. Con frases que uno de los dos oyó mal, dichas por Alexis, las palabras mal bajan de 24,5 a 15,5 %.
- **Pruebas:** `dictation.yml` usa whisper.cpp b5454 y el modelo base de verdad, con una grabación pública. Primero directa y después por un micrófono de Windows, con un cable de sonido virtual. Otra prueba compara el sonido que llega con la grabación y falla si algo lo deforma.
- **Sin probar:** la gráfica, el modelo grande y un micrófono y una voz reales.

### Segunda ronda (28 de diciembre): en `feature/cristal-dictado-2`, sin unir

Alexis lo probó en la laptop, sin enchufar y con una película: tardó mucho y falló. Aceptó probar un motor nuevo para el español.

- **El modelo grande repetía palabras** porque el texto en vivo le daba un tramo recortado. Los modelos de hasta 12 capas (base y small) lo aguantan; los grandes oyen siempre sus 30 s. La pasada final oye todo con cualquiera: base perdía una frase dicha en voz baja.
- **Otros fallos corregidos:** «auto» elegía entre 99 idiomas y ahora solo entre español e inglés; un modelo hecho para la gráfica ya no corre en el procesador; el índice espera mientras se dicta; se quita el punto final.
- **Motor en vivo** (`LiveRecognizer.cs`, sherpa-onnx 2.0.4): el modelo Kroko, solo en español y con el procesador. Se descarga en Ajustes, Modelos, «Dictado» (156 MB), y se usa desde ese momento. Con otro idioma elegido, o sin él descargado, dicta Whisper.
- **Una orden se analiza entera en cada paso**, porque el motor trabaja en trozos de 1.3 s y las palabras salían tarde. Pasados 8 s va por trozos.
- **El sonido le llega sin limpiar** (`Untreated`) y con el volumen ajustado al vuelo (`VoiceLeveler`). La limpieza de ruido de Scout duplicaba los errores de este motor.
- **Nombres de aplicaciones** (`DictationText.FixAppNames`): solo tras «abre» y parecidos, o tras el último «en».
- **Medido** en Linux con cuatro núcleos, 24 órdenes de voces sintéticas mexicanas y 24 personas leyendo. Palabras mal de cada 100: órdenes 3, con ruido 4, con otra voz detrás 11, personas 3. Whisper base, en las mismas: 36, 51, 48 y 16. Son pocas grabaciones y sirven para comparar, no como promesa. Los ajustes se eligieron con esas mismas grabaciones.
- **Licencia:** la página del autor dice CC-BY-SA, pero su ficha dice «test». Scout no incluye el modelo, solo enlaza a donde está publicado. Hay que aclararlo antes de publicar Scout.
- **Pruebas:** `dictation.yml` lo descarga y dicta en español, en voz baja, sin sonido y cambiando a inglés.
- **Sin probar:** la voz de Alexis, su micrófono y cuánto tarda en cargar en la laptop.

### TinyASR en lugar de Kroko (29 de diciembre): en `feature/cristal-tinyasr`, sin unir

Alexis eligió al que mejor lo oiga. Con su voz, 48 frases y sin modelo grande, TinyASR se equivoca en 22,4 de cada 100 palabras y Kroko en 38,3; cumple 19 y 15 órdenes de 36.

- **Motor** (`TinyRecognizer.cs`): el código de TinyASR, sin cambios, está en `native/tinyasr` (Apache 2.0, commit c2e03f2) y `tools/Build-Tinyasr.ps1` lo compila junto con Scout. Necesita el enlazador de Visual C++; en una computadora sin él, Scout se compila sin este motor y avisa. En GitHub, si no compila, falla.
- **Modelo:** se descarga en Ajustes, Modelos, «Dictado» (34 MB). Kroko ya no se ofrece: quien lo tiene dicta con él hasta descargar TinyASR, y después puede quitarlo.
- **Texto que no salta** (`SteadyWords`): el motor se corrige mientras oye. La primera palabra sale enseguida y las demás cuando dos pasadas seguidas coinciden.
- **Medido** en Linux, 96 grabaciones, con el código de Scout. Primera palabra: 0,8 s después de empezar a hablar; Kroko, 1,2. Correcciones a la vista por frase: 0,2 y 1,5. Procesador: 0,3 s por cada segundo de voz y 0,6. Memoria: 130 y 310 MB. Texto final: 0,1 y 0,2 s.
- **En lo que pierde:** con voces artificiales se equivoca más que Kroko (órdenes 8 y 5 %, ruido 12 y 7, película 26 y 13) y cumple 112 pedidos de música de 198, contra 121. Con el modelo grande cargado, manda lo que oye ese.
- **Sin probar:** el micrófono y la voz de Alexis dentro de Scout.

## Avisos sin abrir el panel (27 de diciembre): en `feature/cristal-avisos-sin-panel` (PR 88), sin unir y sin verse en la laptop

Alexis no quiere que el panel grande se abra solo para enseñar un mensaje corto. Eligió la cápsula bajo la barra.

- **Con el panel cerrado**, todo aviso de `ShowNotice` cuelga bajo la barra, o bajo la isla de música si está abierta (`PlaceNotice`). La ventana crece solo lo que mide el aviso y vuelve a su sitio. Con el panel abierto, el aviso va dentro, como antes.
- **Sin resultados**, el panel mide lo que ocupa su frase (`FitPanel`, `MainWindow.Empty.cs`).
- **Al abrir**, si la lectura del disco no estaba lista, Scout enseñaba solo la página Estado, también encima de la bienvenida. Ahora sale un aviso con «Ver» (`NotifyOffer`).
- **Un solo movimiento** para los avisos y la cápsula de los widgets: `Spring.Floating`, fundido de 100 ms con menos movimiento y línea de 2 en contraste alto.
- **Prueba:** `Scout.Startup.Checks --quiet-notices`; deja sus dibujos en el artefacto `notices`.
- **Falta:** con Scout oculto, estos avisos no los ve nadie.

### Las cápsulas de avisos y lo que se abre (28 de diciembre): en `feature/cristal-aviso-con-resultados`, sin unir y sin verse en la laptop

- **Lugar** (`NoticeSlot`): bajo la barra sola; con los resultados, la música u otro aviso abiertos, arriba de la barra. Sin lugar arriba, debajo de lo abierto o a un lado. Nunca sobre la barra. Se mueven solas al abrir o cerrar (`FollowNotices`) y `GlassBounds` da siempre su destino.
- **Se cierran** con la equis (W02 del manual) y **se arrastran**; donde se sueltan se quedan hasta irse. Miden 384 de ancho, antes 349.
- **Lanzadas** (rama `feature/cristal-lanzar-avisos`) van al lado al que se mandan y se quedan ahí, a las mismas esquinas y orillas que el temporizador (`LandNotice`), sin caer sobre la barra. Antes se soltaban sin contar el impulso. Sin animaciones no se lanzan.
- **Tocadas** en cualquier parte (rama `feature/cristal-tocar-avisos`) hacen lo mismo que su botón si este abre algo o reintenta (`Notice.Whole`). Si pospone, cancela, deshace o ejecuta una orden, el toque solo quita el aviso. La equis siempre cierra; atraparlas en el aire solo las detiene.
- **Con Scout oculto** solo salen batería, disco, citas, mensajes, temporizador y trabajos que fallaron. Lo que terminó bien espera a que Scout esté a la vista, hasta 10 minutos, y se va con la barra.
- **«Análisis semántico listo» e «Índice de archivos listo»** llevan «Buscar», que trae Scout con su barra y repite la búsqueda escrita. Antes abrían Ajustes.

## Al abrir y cerrar, y el botón de música (27 de diciembre): en `feature/cristal-capsula`, sin unir y sin verse en la laptop

Decisión de Alexis: la barra sale de una cápsula y vuelve a ella, aunque el texto ya no esté en el primer cuadro como pide el manual, y la portada viaja del botón a la isla.

- **Ajustes, «Al abrir y cerrar Scout»** (`ScoutSettings.Entrance`, `EntranceModes`): Cápsula (de fábrica), Se recoge, Se apaga y De golpe. Con «Movimiento» apagado, todas menos De golpe solo se apagan en 90 ms; en alto contraste no hay movimiento.
- **La cápsula** (`CapsuleMotion.cs`, funciones puras; `MainWindow.Leaving.cs`) usa el reloj y el sombreador de las islas, sin cambiarlos: la barra es una caja más angosta. Abre con `Spring.Liquid` y se va en 230 ms; con el reproductor o los resultados a la vista, 300 ms: primero los absorbe como gotas. Al abrir, salen como gotas cuando hay lugar. Con una página, la vista previa o las acciones abiertas, «Cápsula» pasa a «Se recoge»; con una página web, se va de golpe.
- **Nadie espera**: al irse, el teclado vuelve al programa anterior en el primer cuadro y Scout queda encima hasta que desaparece. Escribir al abrir termina la entrada. El atajo a media salida lo trae de vuelta desde donde iba.
- **El botón** (`PlayingBars.cs`, `MainWindow.PlayingBars.cs`): cinco barras con el color de la portada y puntos en pausa. La portada de 22 está mientras haya canción, también en pausa, y la canción conserva la suya si su reproductor deja de darla. Las barras se mueven mientras se use cualquier ventana de Scout. Siguen el volumen real (`HardwareSliderService.PlaybackPeak`, que se lee fuera de la ventana); sin lectura, llevan un ritmo propio. El manual pedía siete barras con el acento.
- **La portada** (`CoverPath.cs`) baja con la gota y luego cruza hasta su lugar; nunca se ve dos veces.
- **Prueba**: `Scout.Startup.Checks -- --entrance` abre y cierra la ventana real de las cuatro formas y deja dibujos.

## Recorridos que se rompían, atajos y tamaños (27 de diciembre): en `feature/cristal-flujos-y-escalas`, sin unir y sin verse en la laptop

- **Páginas web enteras:** el ancho que pide cada sitio se aprende una vez y lo comparten el panel y las ventanitas (`PageNeeds.cs`; en disco solo los sitios del catálogo). La página se enseña ya medida. Bajo 60 % no encoge más: ahí se desplaza de lado.
- **Preguntas de las páginas:** las hace un diálogo de Scout (`PageDialogs.cs`). Las páginas de música se dejan sin preguntar. Si se elige quedarse, «Abriendo» se quita.
- **Ampliar y volver** (rama `feature/cristal-ventanita-crece`): la misma ventanita crece y regresa a su tamaño y a su lugar, con el mismo navegador (`WebWidgetWindow.Large.cs`). La página no se carga de nuevo y la canción sigue. Ya no pasa al panel grande. Cerrada en grande, abre chica. Pruebas: `--fragile-flows` y `--page-turn`. Falta verlo en la laptop con una cuenta.
- **Pantalla chica:** las ventanas caben siempre, y el tamaño elegido vuelve cuando hay sitio (`SizeWish.cs`).
- **Atajos** (`MainWindow.Keys.cs`): los de un resultado responden con el teclado en cualquier parte de Scout. Sobre una página web responden los generales. Dentro de la vista previa de Office que pone otro programa solo responde Esc.
- **Medidas comunes:** las páginas de Scout abren con 620 de alto y 640 de ancho útil. WhatsApp y Spotify abren a 640 × 620; un tamaño puesto a mano se respeta.
- Pruebas: `Scout.Startup.Checks --fragile-flows` y `--shortcuts`. Las dos fallaban con el código de antes.

## Fluidez de las ventanitas (27 de diciembre): en `feature/cristal-fluidez`, sin unir y sin verse en la laptop

- **Causa común de la pérdida de cuadros, leída en el código y no medida en la laptop:** las ventanitas web, los avisos y el panel de widgets eran ventanas por capas, y Windows las volvía a leer de la tarjeta gráfica en cada cuadro. Todas comparten el hilo de dibujo con la barra. Ahora usan `PerPixelAlpha`, como la barra. Sin tarjeta gráfica siguen por capas.
- **Lo que cuesta:** la orilla de 12 px donde va la sombra de esas ventanas ya no deja pasar los clics, como en la barra.
- **Portada y página:** `WebWidgetWindow.Turn.cs`. El cristal va de un tamaño al otro con `Spring.Shape`, también de regreso y si se cambia de idea a la mitad; lo que se va se apaga en 90 ms y lo que llega entra detrás.
- **La página con su cristal:** al abrir y cerrar, `WebWidgetPage.Crop` recorta su ventana sin que la página se vuelva a acomodar. Al crecer usa el lugar del cuadro anterior, porque el navegador se mueve antes que el cristal.
- **La luz de una pulsación** se va con su botón (`LiquidPress`), y las secciones de Ajustes entran con `Motion.Reveal`.
- **Prueba:** `Scout.Startup.Checks -- --page-turn`; deja las tiras `turn-*.png` en el artefacto `page-turn`.
- **De los widgets a la página** (lo eligió Alexis en una simulación): `GlassHandOver`. La ventanita nace encima del panel, del mismo tamaño y con una imagen de lo que tenía; el icono tocado viaja a la cabecera y el panel se cierra cuando ella ya está en pantalla. Si el usuario movió o fijó la ventanita, nace de la gota como antes.

## Fluidez de uso diario (28 de diciembre): en `feature/cristal-fluidez`, sin unir y sin verse en la laptop

- **Lo que más frenaba, medido función por función en Windows (servidor sin gráfica):** el documento de al lado de la lista. Un archivo de texto o de código se dibujaba entero, hasta 2000 líneas, cada vez que se elegía otra fila, y además se preguntaba a WPF el lugar de cada coincidencia. Ahora se dibuja lo que se ve alrededor del resultado y el resto por turnos de unos 5 ms (`DrawRest` en `PreviewView.TextSyntax.cs`); al lado solo se dibuja lo cercano, y en grande, todo. El total de coincidencias y sus marcas salen de las líneas, no de WPF.
- **Trabajo de fondo:** `ForegroundUse` dice si Scout está a la vista y en uso. El análisis por significado y la indexación esperan entonces hasta 20 s por tanda, 3 min con batería. El proceso del modelo tiene menos prioridad de procesador y de gráfica que la ventana, y con batería descansa 400 ms entre tandas.
- **Cristal, con la misma calidad:** ya no se copia el escritorio entero en el hilo de la ventana; la luz se lee del último cuadro del flujo. Con el escritorio quieto, el flujo no vuelve a leerlo por cada cuadro que dibuja Scout; en cuanto algo se mueve detrás lo sigue a su ritmo.
- **Saltos quitados:** con las flechas la lista se movía dos veces (`ScrollEdge`); el lugar del documento se abría y cerraba de golpe (`MoveBeside`); el documento desaparecía entre fila y fila; el submenú era una ventana por capas.
- **`SpringRun`:** un valor que conserva su velocidad al cambiar de destino a la mitad. Lo usan el alto del panel, el lugar del documento y los botones al pulsar. `WebWidgetWindow.TurnTo` y el cierre del menú líquido todavía empiezan desde parado.
- **Informe de Estado, «Fluidez»:** cuadros por segundo, cuadros tarde y el peor, según lo que había en pantalla y lo que estaba en marcha. Solo mira mientras se usa la ventana y no guarda textos ni rutas.
- **Prueba:** `Scout.Startup.Checks -- --smoothness`. `feature/cristal-medir-fluidez` es solo para medir: no se une.
- **Falta:** verlo en la laptop, con cristal real y a 144 Hz. De un documento de Word largo ya solo se dibujan las hojas cercanas.

## La vista previa al entrar y salir (28 de diciembre): en `feature/cristal-previa-fluida`, sin verse en la laptop

- **Pedido:** al pulsar Tabulador la vista del documento tardaba y perdía cuadros, y también al quitarse. Pasaba con Word, PDF y carpetas.
- **Causa, medida en Windows (servidor sin gráfica):** la lista se acomodaba de nuevo en cada cuadro del movimiento (de 10 a 19 veces), y el documento se construía y se dibujaba a mitad de camino. Un Word leído como texto paraba la ventana hasta 454 ms al entrar y 214 ms al salir: WPF acomoda un `FlowDocument` largo unos 200 ms de una vez.
- **Ahora:** `PlaceBeside(waits)` acomoda el documento sin que se vea, hasta 160 ms; `MoveBeside` cambia el ancho de la lista una sola vez y solo desplaza 32 y desvanece lo ya dibujado. Al salir, el documento se va entero y después la lista toma su lugar. Si se vuelve a pedir a medio camino, regresa el mismo desde donde iba.
- **También:** `TakeView` tiene una vista ya construida para el siguiente documento; `RevealLaidOut` acomoda lo que crece antes de moverlo, al ver en grande y al volver; con el lado vacío la espera baja de 180 a 90 ms; el Word sin estilos y el de LibreOffice se dibujan primero alrededor de donde se abren (`RenderWordDocumentAsync`, con `DrawRest`).
- **Medido después, en el mismo servidor:** la peor pausa mientras se mueve va de 16 a 54 ms y la lista se acomoda una vez. No se comprobó con cristal real ni a 144 Hz.
- **Prueba:** `--smoothness`, en `SmoothSideChecks.cs`.

## Lo elegido del manual de Apple (28 de diciembre): en `feature/cristal-manual-apple`, sin unir y sin verse en la laptop

- **Orilla de las listas** (`ScrollEdge.cs`, `ScrollSoftness.cs`, `ScrollEdge.ps`): la franja de 24 se desenfoca hasta 4.8 en la pura orilla mientras se disuelve, con la misma curva y en un solo paso de dibujo. El efecto va en el panel que rodea al contenido, porque puesto en el contenido dibujaría también todo lo que está fuera de la vista. Es ps_2_0 para que las pruebas, que dibujan sin tarjeta de video, también lo enseñen. Sin tarjeta queda la máscara de antes, y los campos de una línea y las tiras que van de lado la conservan siempre.
- **De widgets a página** (`Spring.Page`): 0.35 s sin rebote; lo de antes se va y lo nuevo llega en los primeros 115 ms.
- **Rebote al abrir los widgets** (`Spring.Opening`, 10 %): Ajustes, Widgets, «Al abrir los widgets» (`ScoutSettings.WidgetBounce`) devuelve el 25 % para comparar. Los avisos siguen con `Spring.Floating`.
- **Texto gris de las tarjetas** de los widgets y de las bienvenidas de música y calendario: el cristal se cierra lo mismo que en Ajustes (`LiquidLegibility.Cards`), para que se lea con una ventana blanca detrás.
- **Iconos en menús**: la regla de Apple de junio de 2026, en un grupo todas las filas con icono o ninguna. Alexis eligió que todas lo lleven, también en los submenús, cada una con un dibujo distinto (los servicios web comparten el globo). Primero había elegido la regla anterior, uno por grupo.
- **Botones medianos según el lugar** (`ButtonCapsule`): los de 32 con texto son rectángulos con esquina de 9 en paneles y tarjetas, y cápsulas dentro de piezas redondas, que lo dicen con el recurso `RoundButtons` (la barra y los avisos). Los grandes y los de solo icono no cambian. En el instalador, `Capsule.Share`.
- **Lo que borra** (cambia la regla «ninguna letra roja» del manual): letra (255,179,171) sobre un velo rojo profundo al 40 %, en los botones que borran, en su último paso, en el desinstalador y en las filas «Quitar de favoritos» y «Olvidar». El velo de la simulación, más claro, bajaba de 4.5 a 1 con una ventana blanca detrás; este da 4.7 en el peor caso calculado. Con el puntero encima baja un poco. Los avisos de error siguen con el rojo solo en el icono.
- **Falta:** medir en la laptop si la orilla nueva cuesta cuadros al desplazar. Si cuesta, la máscara sigue en el código y basta dejar `ScrollEdge.Softness` en nulo.

## Los siete capítulos a medias (28 de diciembre): en `feature/cristal-capitulos`, sin unir y sin verse en la laptop

Sale de `feature/cristal-manual-apple`. Cierra lo que la revisión del manual contra el código encontró a medias.

- **Movimiento.** Los tiempos sueltos viven en `Motion`. Lo que cambia de destino a la mitad sigue con la velocidad que llevaba: mover la barra, la vuelta de las páginas, los menús al cerrarse, las filas de widgets y `Spring.Leave`. Volver a abrir mientras algo se va ya no salta. `Spring.Opening` y `Spring.Page` no cambiaron. Pruebas: `MotionChecks`.
- **Listas desplegables.** `Glass/DropDown.cs`: nacen del botón que las abre, con la misma apertura que los menús. Se engancha solo desde `MenuMaterial.Attach`.
- **Islas unidas.** Mientras hay cuello, el tinte se mide sobre toda la gota (registro `drop`, c14, y `LiquidIslandMotion.Joining`), la sombra es una sola (`ContactShadow` con `Below` y `Above`) y el cuello perdió la línea clara que lo cruzaba. En reposo se ve igual que antes: 1 nivel de diferencia como mucho, en simulación. Pruebas en Material: `CheckOneDrop` y `CheckOneShadow`.
- **Paso a liso.** `Glass/GlassVeil.cs` y `MainWindow.Solid.cs`: 200 ms de mezcla que puede arrepentirse a la mitad. Con las animaciones apagadas es inmediato.
- **Rendimiento.** «Copiar informe» trae los números del manual: turnos perdidos según los hercios de la pantalla (más de 1.5 veces lo que dura un cuadro; debe quedar bajo 5 %), lo que tardan 95 de cada 100, el retraso del fondo desde que Windows lo mostró (debe ser 1 cuadro o menos) y los fondos nuevos en reposo (0 con el escritorio quieto). Solo mira mientras se usa Scout.
- **Las 35 capturas.** No se pueden sacar en la nube ni con captura de pantalla. Hay una página con los siete fondos que cambia sola, para grabar con otra cámara. La simulación con el sombreador real sobre los siete fondos no enseñó orillas falsas ni manchas; el menú de acciones no entra en esa simulación.

## Catorce ideas del manual de Apple (28 de diciembre): en `feature/cristal-ideas-apple`, sin unir y sin verse en la laptop

Sale de `feature/cristal-version-2`. Alexis eligió estas catorce. La portada viva queda descartada: la isla de música se queda como está.

- **Sin resultados.** Con un filtro puesto y nada en él, dice dónde sí hay y lleva ahí con un botón (`MainWindow.Elsewhere.cs`).
- **Abierto hace poco.** Los últimos cinco archivos y carpetas van arriba al bajar con la barra vacía. «Borrar todo» los olvida también en el disco y se puede deshacer; se apaga en Ajustes (`MainWindow.Opened.cs`).
- **Tabulador** escribe la palabra gris. Sin palabra gris, pasa al siguiente filtro como antes. La flecha derecha sigue igual.
- **Lo copiado.** Quitar uno se puede deshacer durante 6 s; vaciar pregunta antes. El apartado Estado se llama «Estado de Scout».
- **La foto crece** desde su miniatura y regresa a ella (`Glass/PhotoFlight.cs`). Solo si la miniatura está a la vista.
- **El papel blanco** entra en 180 ms en PDF, Word, Excel y presentaciones. Las páginas HTML viven en otra ventana y no pueden.
- **Las preguntas** nacen del botón que las pide y regresan a él (`QuestionBirth.cs`). Lo de atrás solo se oscurece cuando no hay regreso. Pedidas con el teclado o un menú, se abren al centro.
- **Iconos y palomita:** `IconSwap` cruza un icono con el siguiente; `CheckTrace` dibuja la palomita.
- **Botones:** si el dedo se sale 12 px se apagan, y al volver se encienden (`LiquidPress`).
- **Temporizador:** movido despacio se queda justo donde se suelta (junto a una orilla se pega a ella). Lanzado va a una de las cuatro esquinas o al medio de una orilla: la más cercana a donde iba, con la proyección del manual (velocidad por 0.5 s). El manual lo pegaba siempre a una orilla; Alexis lo cambió el 28 de diciembre. Al lanzarlo nunca cambia de pantalla (`TimerPlace`, `TimerAcross` en los ajustes).
- **Micrófono:** los dos anillos que seguían la voz se quitaron el mismo día: ahora escucha la mascota (ver «Cómo escucha Scout»).
- **Bienvenida:** la primera vez, el título entra letra por letra en menos de un segundo (`Glass/LetterReveal.cs`).
- **Preguntas (`ConfirmDialog`):** siempre oscuras y sólidas, también con Windows en claro (`MaterialWindow.OverGlass`). Dibujan su propia curva y Windows no desenfoca detrás de ellas, así que cualquier transparencia deja leer la barra.
- **Términos, privacidad y licencias:** los textos están en `src/Shared/LegalText.cs` y los enseñan el instalador (enlace junto a «Instalar», sin otra pantalla) y «Acerca de». Dicen lo que hace el código: si algo cambia dónde se guardan o envían datos, se cambia ahí. Las licencias completas viajan en la carpeta `licenses`.
- **Después de actualizar:** un saludo corto (`Glass/UpdateGreeting.cs`), una vez por versión, con tres cosas que probar; no repite el asistente ni pide cuentas. Las tres de cada versión se ponen en `worthTrying`; sin ellas solo saluda. La versión ya vista es `LastSeenVersion`; la compilación exacta se guarda en `greeted-build`, así que cada descarga de prueba saluda una vez aunque repita número. Sale también al abrir Scout a mano o desde el instalador, no solo con el atajo; lo comprueba `tools/Test-ScoutWelcome.ps1` con el programa real.
- **Reparar una instalación rota:** con un archivo de Scout borrado (por ejemplo, por un antivirus), el instalador se negaba a reinstalar y a actualizar, aunque «Reparar» manda a usarlo; con uno dañado, instalaba una vez y después bloqueaba actualizar y desinstalar. `TransactionalInstaller` anota ahora lo que ya venía roto y lo reemplaza. Sigue negándose si hay archivos ajenos en la carpeta. Probado en Linux con archivos reales; falta en Windows.

Todo respeta «Animaciones» apagadas. Se prueba con `Scout.Screens.Checks` y `Scout.Startup.Checks -- --small-touches`.

## Cómo escucha Scout (28 de diciembre): en `feature/cristal-escucha`, sin unir y sin verse en la laptop

Alexis eligió una sola pieza de cristal, o asomarse por la orilla de abajo, y que sea la mascota la que se mueva con el sonido, en el nivel «Viva». Descartó las piezas sueltas, el eco alrededor de la mascota y la gota con luz.

- **Sin la barra a la vista** sale `TalkCapsule`: la mascota, lo que va oyendo a su derecha y después lo que hizo, con su botón si se puede deshacer. No toma el teclado. Una búsqueda se vuelve la barra con sus palabras; lo delicado saca a Scout y pregunta como siempre. Todo eso está en `MainWindow.Talk.cs`.
- **Con la barra a la vista** no hay cápsula: escucha la mascota que ya está ahí y el micrófono se pone del color de acento, sin cuadro de detener ni anillos. «A la vista» es que se vea (`BarInSight`): la barra sigue abierta cuando se usa otro programa, y tapada por él escuchaba sin que nadie la viera. Tapada, a medio irse o preparándose oculta, se cierra y sale la cápsula.
- **Las teclas** (`ShortcutMap.Talk`): un toque escucha hasta que se calla; mantenidas, hasta que se sueltan. Esc cancela mientras escucha. **«Hey Scout»** no enseña nada mientras solo lo sospecha: la mascota sale cuando la segunda comprobación lo confirma. La primera comprobación es poco exigente a propósito (`VerifiedMatchThreshold`, `VerifiedTemplateFloor`), porque la segunda decide: con voces artificiales bajas, de 1080 llamadas sospecha 935 y antes 800, y al final responde a 542 y antes 471; en casi dos horas de otras frases solo aceptó las que nombran a Scout, a cambio de comprobar unas cinco veces más. La segunda (`WakePhraseReader`) se prepara con la sospecha y no se cierra aunque tarde. Esa comprobación recibe también frases parecidas que no son la llamada (`VerifierPrompt`); con la llamada sola la escribía donde no estaba. Con voces artificiales, de 288 frases parecidas aceptaba 42 y ahora 5; de 60 llamadas reconocía 28 y ahora 18, porque esas voces dicen mal «Scout». Falta medirlo con voces de verdad. El perfil de voz se guarda cifrado con la cuenta de Windows (`VoiceProfileSeal`); el que ya estaba, y sus copias, se cifra al abrir Scout, sin volver a grabarlo.
- **El movimiento** es `MascotListening`, sin WPF. Es el único gesto en el que el cuerpo cambia de forma; los de `MascotReaction` siguen rígidos. Usa el volumen antes de la ganancia automática (`Decibels`), porque después susurrar y gritar suenan igual, y aprende cuánto es lo normal en cada micrófono. No guarda sonido.
- **Esc y la tecla Windows** son teclas de la misma ventana y cada una necesita su número en `HotkeyRegistrations`: con el mismo, soltar Esc al terminar de escuchar dejaba la tecla Windows sin respuesta hasta abrir Scout otra vez. Lo prueba `Scout.Startup.Checks -- --shortcuts`.
- **En Ajustes, Voz:** «Dónde te escucha» (`TalkPlace`). Por la orilla de abajo el cristal sale recto, sin ensancharse en la base.

- **La música baja** mientras el micrófono está abierto y regresa al cerrarse (`MusicDucking`, `OtherSounds`), por cualquier forma de hablarle. Baja cada programa al 15 % de lo que tenía, no el volumen de Windows, así que no choca con «sube el volumen al setenta». Lo que se debe se escribe antes de tocar nada: si Scout se cierra mal, lo devuelve al volver a abrir. Un volumen que alguien movió mientras tanto se respeta. Mientras Scout escucha vuelve a mirar cada 0.4 s, así que también baja una canción que empieza o cambia con el micrófono ya abierto, y lo que suena en un programa que tiene otro micrófono abierto. El informe dice cuántas bajó («music-down», «music-later»), sin nombres. Con «Hey Scout» baja desde la sospecha (`WakeHush`), porque comprobar la llamada tarda y la orden viene detrás; si no era, regresa y durante 30 s las sospechas no la mueven. Si alguien la sube mientras otro programa tiene el micrófono, ese programa deja de contar, y al hablarle a Scout vuelve a bajar.
- **También con otras aplicaciones** (`MicrophoneUsers`): cuando Windows apunta que un programa tomó o soltó el micrófono, Scout pregunta enseguida a los micrófonos quién graba. Como ese apunte puede no llegar, también pregunta cada segundo y medio. El programa que lo usa no se baja, porque puede ser la voz de una llamada (`ProgramFamily` junta sus procesos). Si la música suena en una pestaña del mismo Chrome que tiene el micrófono, Windows les da un solo volumen: se pausa y sigue al soltarlo (`SongsOfCallers`). No cuentan los que lo tienen abierto todo el día (`MicrophoneTurns`): los que ya grababan al abrir Scout, los que no tienen ventana y pasan de un minuto, los que pasan de cinco sin que suene ninguna voz, y los conocidos, como NVIDIA Broadcast u OBS. Se apaga en Ajustes, Voz.

Se prueba con `Scout.Widgets.Checks` (movimiento) y `Scout.Startup.Checks -- --talk` (cápsula, con imágenes). Falta oírlo con un micrófono de verdad.

## Órdenes dichas de otra manera (28 de diciembre): en `feature/cristal-ordenes-voz`, sin unir y sin verse en la laptop

Alexis dictó «Sube el brillo al cien por ciento»: se escribió bien y se buscó como archivo. Las reglas solo conocían los números en cifras y una forma de cada verbo.

- `OrderText.Plain` deja cada orden en su forma simple antes de mirar las reglas: «¿puedes abrir…?», «quiero que subas…», «por favor». Lo que no empieza por el verbo de una orden queda igual y se busca.
- `SpokenLevel` lee el nivel de una frase entera: cifras, palabras, «a la mitad», «al máximo», «un veinte por ciento más» y los finales que el dictado pierde («al máxi»). Sustituye a la regla que tomaba cualquier «volumen 3» por una orden: «Manga volumen 3» ya es una búsqueda.
- `DictationText.FixAppNames` compara también cómo suenan los nombres y si se oyeron en dos palabras: «anti gravity», «antigraviti», «guasap». Si la aplicación no está, un aviso lo dice y las palabras quedan como búsqueda.
- Los nombres que se dicen en inglés se comparan sin quien los hace («Chrome» y «Google Chrome») y con lo que el motor suele escribir en su lugar. El verbo mal oído («a ver WhatsApp», «Abrecrom») solo cuenta si detrás va una aplicación instalada o una de las páginas de los widgets.
- Con 26 nombres: de 192 órdenes en las voces con las que se ajustó, y en otras 192 de tres voces que no se usaron para ajustar, se abre la que se pidió en más de la mitad y nunca otra. Dar a Kroko la lista de nombres no lo mejora.
- `WarmUpAsync` carga el motor en vivo un momento después de abrir la barra si se dictó en los últimos siete días; se suelta a los cinco minutos sin usarse.
- El dictado termina a los 0,7 s de silencio si lo dicho ya es una orden completa, a los 1,2 s si puede seguir («abre Word» con WordPad instalado, «sube el brillo») y a los 1,8 s en lo demás (`VoiceOrders.Pause`). Lo que quedó claramente a medias, «abre…», «busca…», «anota que…», espera 3,5 s (`OrderText.Halfway`, `feature/cristal-frases-a-medias`). Con «Hey Scout», a los 1,4 s como mucho, salvo que la frase haya quedado a medias y pida una espera mayor; y a los 15 s en total, o 30 s si siguen saliendo palabras (`Silence`, `Longest`).
- Medido con `LiveRecognizer` y tres voces sintéticas en español que dicen 32 frases: de 90 órdenes se cumplían 38 y ahora 71; ninguna hizo otra cosa. Falta la voz de Alexis.
- TinyASR (Telegram) medido con las mismas grabaciones: palabras mal en órdenes 9 %, con ruido 14 %, con película 22 %; Kroko 3, 4 y 11 %. Usa unos 110 MB frente a 280 y su licencia era GPL 3. Desde el 29 de diciembre es Apache 2.0 y se cambió por la voz de Alexis: ver «TinyASR en lugar de Kroko».

## Pedir música y niveles con una palabra mal oída (28 de diciembre): en `feature/cristal-pedir-cancion`, sin unir y sin verse en la laptop

Alexis pidió «Reproduce Eslabon Armado en YouTube Music» y se escribió «Reproduces la bon armado…»; pidió «sube el volumen al 70» y se escribió «de setenta». Las dos se buscaron como archivos. Corregida a mano, la del volumen tampoco enseñaba nada: solo se cumplía al pulsar Enter.

- `LevelQuery` toma también la orden entera: en cuanto se escribe «sube el volumen al setenta» sale el control, con el nivel que pone Enter.
- `SpokenLevel` acepta una palabra corta cualquiera en lugar de «al» si hay verbo y un número que cierra la frase.
- La primera palabra es la que peor se oye. `DictationText.FixFirst` la corrige solo cuando lo que sigue no deja duda: «con un temporizador de diez minutos», «pone una alarma a las seis», «ahora la carpeta de descargas» (`feature/cristal-primera-palabra`). El modelo grande escribe «Oye, ¿puedes…?»: el signo ya no impide entender la orden.
- `VoiceLeveler`, medido con voz baja artificial, palabras mal antes y ahora: Kroko sin golpe 12,4 y 11,4 %, con un golpe nueve veces mayor 48,7 y 11,6 %; TinyASR no cambia (22,6 y 22,4; 19,8 y 18,6 %).
- `MusicOrder` conoce más formas de pedir y los verbos como los oye el dictado («se produce», «con música de»). Los dudosos solo cuentan con una página de música, «música de» o un artista conocido.
- `ArtistNames` es una lista de artistas para corregir nombres por cómo suenan. Lo que no se parece a ninguno se busca tal como se oyó. Se amplía a mano.
- Una canción con su página ya es una orden completa: el dictado termina a los 0,7 s.
- Con Kroko y seis voces sintéticas: música, de 114 a 373 pedidos bien de 594; niveles, de 271 a 290 de 324. En unas 4300 transcripciones anteriores ninguna búsqueda se tomó por música. Falta la voz de Alexis.

## Más ligero y más rápido por dentro (28 de diciembre): en `feature/cristal-mas-ligero`, sin unir y sin verse en la laptop

Alexis pidió buscar más cuellos de botella, aligerar, quitar lo que ya no se usa y ordenar el código por carpetas.

**Peso, en MiB publicados, antes y después:** aplicación 292 → 276; ayudante del teclado 141 → 79; instalador 203 → 141; instalado, unos 733 → 592.

- `Scout.KeyBridge` ya no lleva WPF: `MessageLoop.cs` hace su bucle de mensajes con Win32. `WindowsKey.cs` se comparte con la aplicación por `SCOUT_KEYBRIDGE`.
- `Scout.Setup` usa `net10.0-windows` y no arrastra la proyección de WinRT. Las bibliotecas solo traen español e inglés.
- Fuera el código sin ninguna llamada, incluido `OpenWakeWordEngine.cs`, que nunca se conectó. `LocalContextGraph` tampoco está conectado, pero está terminado y se queda.
- Ojo al quitar propiedades de clases que se leen de JSON por su constructor: `SpeakerVoiceprintProfile` necesita `Centroid` y `UpdatedUtc` aunque nadie las llame.

**Índice.** Medido en Linux con 33.000 archivos inventados y el ritmo de batería: primera pasada de nombres, de 98,9 s a 20,1. Con 8.250 archivos ya indexados, el repaso pasa de 14,2 s a 0,4. En Windows falta medirlo.

- `UnchangedMetadataSql` leía todas las ubicaciones de la carpeta por cada archivo cuando la base no tenía estadísticas. El orden de la consulta va fijado, y `CatalogStore.Checks` lo vigila.
- `ReusedCommands` prepara cada orden SQL una vez por pasada.
- El turno del repaso dura 100 ms; ya no se corta además cada 100 archivos, porque cada corte paga un descanso de 40 ms.
- `WriterGate` da la escritura en orden de llegada. Sin él, un repaso sin descansos dejaba esperando a los cambios hasta el final.
- `SearchNames` ordena posiciones y no fichas enteras. Una palabra que está en todos los nombres, de unos 70 ms a 40, con los mismos resultados.
- La base del trabajo pendiente ya no escribe en reposo: 30 turnos seguidos, ninguna sincronización.

### Pausas al abrir Ajustes y al dictar (29 de diciembre): en `feature/cristal-sin-pausas`, sin unir y sin verse en la laptop

Alexis probó la 75c2706 y a ratos se quedaba detenida. Su informe, con batería: en páginas la peor pausa fue de 580 ms y en widgets de 135; con la barra sola, 72. El hilo de la ventana estaba al 13 %.

- **Ajustes** preguntaba a Windows, en el hilo de la ventana y cada vez que se abría, por los micrófonos, los idiomas para leer imágenes y el servicio de búsqueda. Ahora `WindowsFacts` lo pregunta aparte, un momento después de que sale Scout; la página se dibuja con la última respuesta y agrega lo que haya cambiado. Lo mismo vale para el informe de Estado.
- **Micrófono:** cancelar un dictado, o empezar otro, lo cerraba en el hilo de la ventana, y si Windows todavía lo estaba abriendo, la ventana lo esperaba. Todo lo que se le pide va en orden y aparte (`DictationController.OnMicrophone`). «Hey Scout» también (`OnWakeMicrophone`).
- **«Hey Scout» con música:** a lo que oye el micrófono se le resta lo que suena en Windows (`PlaybackTap`, `PlaybackCanceller`), porque con una canción nunca hay silencio y la frase no se distinguía. Aprende solo el retraso y el eco del cuarto; con audífonos o sin nada sonando no cambia nada. Con cinco voces artificiales, cuatro canciones y la música igual de fuerte que la voz, se sospechan 133 de 200 llamadas y antes 34. Con la computadora ocupada lo que suena llega tarde: el micrófono lo espera hasta 300 ms, y solo entonces. Si en medio segundo no se quitó nada, busca la canción hasta 200 ms antes y 300 después (`Astray`): oída antes de la hora que da Windows no se podía aprender nunca, y se quedaba sin quitar. Si la canción salta unos milisegundos (al volver, o si Windows se atora) `Jumped` busca cuánto y conserva lo aprendido del cuarto. Lo que suena se queda en memoria y se borra. Falta un cuarto de verdad.
- **Modelo de voz grande** (2.3 GB en la tarjeta gráfica): se cargaba 1.2 s después de abrir la barra. Ahora espera a que nadie toque nada (`ForegroundUse.RestAsync`) y no se carga si Scout se esconde antes; al empezar a dictar se carga como siempre. Él y el que confirma «Hey Scout» ceden el paso a las ventanas (`WorkerPriority.Yield`). En la sesión del informe no aparece usado, así que esa pausa no venía de ahí.
- **Queda:** con una página abierta la mitad de los cuadros pierde su turno a 144 Hz. El hilo de la ventana está libre, así que apunta al dibujo del cristal grande con batería; sin medir con tarjeta real.
- Pruebas: `Scout.Startup.Checks -- --window-freeze` (Windows y micrófono lentos a propósito) y `--smoothness`, que ahora abre también Ajustes, Estado, los widgets y el menú.

### Dictar con música (2 de enero): en `feature/cristal-pausa-por-voz`, sin unir y sin verse en la laptop

Alexis dictó «pausa» varias veces con música y falló. Sale de `feature/cristal-version-2`. Que Scout creyera que no sonaba nada va aparte, en `feature/cristal-pausa-que-para`.

- **No dejaba de escuchar:** la música contaba como voz, así que nunca había silencio. Al dictado se le quita ahora lo que suena en Windows, igual que a «Hey Scout» (`AudioCaptureService`). Con seis voces artificiales, diez órdenes y la canción bajada al 15 %, no terminaba en 44 o 45 de 60. Quitándola termina en las 60 si la canción suena más baja que la voz (mediana de 1,6 y 3,2 s) y en 46 si suena más alta (5,9 s); para las otras 14 está lo de las palabras nuevas: cuando se escribió algo, termina 2,2 s después de una orden y 4,2 s después de una búsqueda, sin cortar ninguna. En 10 de 60, con la música más alta que la voz, no se escribe nada y termina a los 10 s.
- **No dejaba de escuchar:** la música contaba como voz, así que nunca había silencio. Al dictado se le quita ahora lo que suena en Windows, igual que a «Hey Scout» (`AudioCaptureService`). Con seis voces artificiales, diez órdenes y la canción bajada al 15 %, no terminaba en 44 o 45 de 60. Quitándola termina en las 60 si la canción suena más baja que la voz (mediana de 1,6 y 3,2 s) y en 46 si suena más alta (5,9 s); para las otras 14 están las palabras nuevas: con ellas termina 2,2 s después de una orden y 4,2 de una búsqueda, sin cortar ninguna. En 10 de 60 no se escribe nada y termina a los 10 s.
- También se entiende algo mejor. Palabras mal de Cohere, con la canción más baja, algo más baja y más alta que la voz: de 15, 21 y 31 % a 14, 18 y 27. TinyASR: de 29, 36 y 42 a 28, 31 y 39. Sin música, igual.
- **Lo que no sale de la computadora** (televisión, otra bocina) no se puede quitar: si no hay palabras nuevas durante la pausa y 1,3 a 2,2 s más, termina (`VoiceOrders.OutOfWords`), y a los 10 s si nunca se escribió nada. Nunca con las teclas pulsadas.
- **La orden se hacía dos veces** al pulsar Enter mientras Scout escuchaba: una con Enter y otra al terminar. Enter deja de escuchar y hace lo escrito.
- **Sin nada escrito y con el modelo grande cargando** se decía «no te oí». Ahora se le espera hasta 12 s, si hubo voz.
- **Carga del modelo grande** (`feature/cristal-carga-agil`): entre 8 y 24 s en la laptop. llama.cpp lee su archivo de 2,1 GB de 4 en 4 KB. Scout lo lee antes en trozos de 4 MB (`CarefulHearing.ReadAhead`) y Windows se lo da ya leído. Con el archivo fuera de la memoria, en cuatro discos de GitHub: de 38 a 5 s, de 65 a 11, de 90 a 6 y de más de 120 a 9. Falta la laptop: «careful-stages» dice ahora también la parte de texto (t) y la lectura (d).
- En las pruebas donde la voz es lo que suena por el cable, `AudioCaptureService(keepPlayback: true)`.

### Repaso de todas las transiciones (29 de diciembre): en `feature/cristal-transiciones`, sin unir y sin verse en la laptop

Sale de `feature/cristal-sin-pausas` y la lleva entera. Alexis notó cuadros perdidos al ampliar la ventanita web, un corte sin animación al ampliar la vista previa y toda la interfaz trabada cuando los resultados aparecen de golpe.

- **Vista previa:** crece del lado al panel y del panel a toda la pantalla, y regresa igual (`MainWindow.WholeScreen.cs`, `GrowFromSide`). La ventana cambia de tamaño una sola vez y el documento se acomoda una sola vez; lo demás es cristal y recorte.
- **Ventanita web:** la ventana que sostiene al navegador era de WPF, y WPF espera a que se dibuje todo lo pendiente cada vez que una de las suyas se mueve. Al crecer se mueve en cada cuadro. Ahora es una ventana simple de Windows (`PageHost`).
- **Resultados:** las filas se construyen por turnos, de arriba a abajo, con 2.5 ms por cuadro (`RowInTurn`). Mientras llega su turno, cada una ya tiene su lugar, su altura y su selección. Con las animaciones apagadas se construyen todas a la vez.
- **Sombra** (`ContactShadow`): pinta solo su orilla en vez de recortar la superficie entera. Material comprueba que se ve igual.
- **Reloj de las islas:** el primer cuadro avanza como mucho 1/60 s, así que nada salta después de acomodar algo pesado.
- **Queda:** al terminar de recogerse los resultados, y al volver de toda la pantalla, la ventana cambia de tamaño y eso ocupa un cuadro largo. Ya no hay nada en movimiento en ese momento.
- Prueba: `Scout.Startup.Checks -- --transitions` recorre todas, ida y vuelta, y dice cuántos cuadros llegaron tarde y qué los retrasó.

### WhatsApp entrecortado al ampliar y al volver (29 de diciembre): en `feature/cristal-ventanita-fluida`, sin unir y sin verse en la laptop

Alexis probó la 15553e1. El navegador cambiaba de tamaño a la vista: al ampliar, en el primer cuadro; al volver, en el último. Una página con muchos mensajes tarda en acomodarse, y se notaba.

- Al cambiar de tamaño, una foto de la página va con el cristal (`PagePicture`): se disuelve en sus propios colores borrosos y encima entra nítida la página ya acomodada. Ninguna letra se estira.
- Mientras tanto el navegador se acomoda fuera de la vista (`WebWidgetPage.ArrangeAside`) y regresa cuando nada se mueve (`WebWidgetWindow.Picture.cs`). No se recarga ni se duerme, así que la música sigue.
- La foto se pide al acercar el puntero al botón, y el movimiento no la espera. Vive solo en memoria. Si el navegador no la da a tiempo, la ventanita se comporta como antes.
- Prueba: `--page-turn`, con una página de mensajes que tarda 120 ms en acomodarse, comprueba que nunca toma su tamaño a la vista.

### Lo que se juntaba al aparecer y al cerrar los resultados (29 de diciembre): en `feature/cristal-detalles-fluidez`, sin unir y sin verse en la laptop

Pedido de Alexis: «de vez en cuando hay algún que otro detallito en cuanto a rendimiento». Sin decir dónde.

- La vista previa espera a que el panel haya salido y el cristal se haya asentado (`IslandsInMotion`, `RowInTurn.Waiting`). Antes se construía a mitad de la apertura.
- Al cerrar los resultados o el menú de la barra, el panel se esconde y la ventana se encoge cuando ya nada se mueve (`whenStill`, `SettleClosing`). Cambiar el alto de la ventana espera a todo lo pendiente de dibujar, y caía en el último cuadro del cierre. Si se vuelve a escribir en ese momento, los resultados regresan sin encogerse.
- Al cerrar se suelta el documento de esa búsqueda. Antes salía junto a los resultados de la siguiente.
- Medido en Windows sin tarjeta gráfica, mismo equipo, dos veces antes y dos después: la peor pausa mientras los resultados se cierran baja de 125-147 ms a 69-86 ms. Al salir por primera vez, de 179-264 ms a 131 ms; las siguientes quedan igual. Abrir el menú y Ajustes queda igual.
- `--transitions` comprueba todo lo anterior, y `WindowPace` dice aparte lo que se retrasa mientras algo se mueve.

### Volver a abrir Scout después de un rato (29 de diciembre): en `feature/cristal-abrir-sin-esperar`, sin unir y sin verse en la laptop

Sale del informe de Estado de Alexis con la 15553e1: una pausa de 2,5 s al abrir (`stall-hidden-motion-gc526`) y dos errores `dispatcher` seguidos en `TrySimpleTransformToAncestor`.

- Al minuto de ocultarse, `ReleaseIdleModel` compactaba la memoria con todo detenido y le devolvía a Windows cada página en uso. La siguiente apertura tenía que traerlas de vuelta. Ya se había quitado una vez (`docs/ACTIVACION_Y_BUSQUEDA.md`) y volvió con la unión del back-end. Ahora solo se sueltan los datos de búsqueda, sin detener nada. **Regla:** no llamar a `SetProcessWorkingSetSize` ni a una recolección que compacte.
- A cambio, oculto conserva su memoria a la vista: unos 340 MB en la prueba, donde antes bajaba a unos 20. Windows puede tomarla cuando otro programa la necesite. En la laptop el vaciado no la bajaba: con él quedaba en 438 a 459 MB privados.
- La causa de los 2,5 s encaja con el informe, pero no se repite en el equipo de pruebas, que tiene memoria de sobra. Lo confirma el siguiente informe de la laptop.
- El error de las dos veces: la luz de un botón pulsado cuya fila desaparece con su propio clic (`PressGlow.GetDesiredTransform`). Repetido en una prueba, con el mismo error. No es el de abrir una página desde los widgets.
- Las aplicaciones se revisan cuando la barra ya salió y nadie escribe (`ReviewAppsLater`). Lo nuevo del menú Inicio no espera.
- Prueba: `--reopen`.

### Memoria de la tarjeta gráfica (29 de diciembre): en `feature/cristal-abrir-sin-esperar`, sin unir y sin verse en la laptop

- En la laptop, «Dedicated Usage» del proceso llegó a 8 464 MB abriendo y cerrando WhatsApp, con 25,86 MB comprometidos y 330,93 MB en el adaptador entero. No es una fuga: ese contador suma lo que se pide y no resta lo que se devuelve. **Regla:** mirar «Total Committed» o «Local Usage».
- Contado superficie por superficie (`GraphicsLedger.cs`, en las pruebas): WPF pide de una a dos por cuadro y las devuelve todas; en uso hay de 7 a 40 MB.
- Lo que sí sobraba: la lente de una ventanita que crece pedía cada vez un tamaño nuevo, que no sirve para el cuadro siguiente. `LensRoom` le da un poco más de sitio, en escalones de 64 y 128. En quince aperturas, de 135 tamaños a 18, y un 17 % menos de memoria pedida. Falta ver en la laptop si se nota.
- Con más sitio que cristal, el programa `rest` pinta el contorno (`units.w`) y no hace falta recortar, que era otra superficie por cuadro. El aspecto es el mismo.
- `DesktopFrameStream.Duplicate` suelta lo que tomó si falla a medias; antes quedaba una lectura sin dónde copiar que se daba por buena.
- El equipo de Windows de las pruebas sí dibuja el cristal en vivo, por procesador: sirve para comprobarlo y fotografiarlo (`SCOUT_GLASS_SHOTS`), no para medir su velocidad.
- Prueba: `--graphics-memory`.

### Memoria de la ventana oculta (29 de diciembre): en `feature/cristal-memoria-ventana`, sin unir y sin verse en la laptop

El informe de Alexis con la f20a3e5 da 438 MB de memoria propia a la ventana con Scout oculto.

- En Windows de pruebas, sin tarjeta gráfica y con 30 000 archivos inventados: de 130 a 200 MB. Lo que guarda el código son unos 40 MB; .NET reserva unos 90 en total. Lo demás hasta los 438 no aparece ahí: puede ser el controlador de la gráfica, las páginas o el catálogo real.
- Probado sin mejora clara, descartado: `GCConserveMemory`, `GCgen0size`, `TieredPGO=0` y `gcConcurrent=0`. Dos medidas iguales ya se separan 37 MB.
- Oculto y sin nada pendiente, gasta 0,2 s de procesador por minuto.
- El informe de Estado dice ahora de qué se compone, en ese momento y la última vez con Scout oculto (`WindowMemory`). Con el siguiente informe de la laptop se sabe qué parte hay que bajar.
- Prueba: `--quiet-engine`.

### Lo que se suelta al ocultar y la voz primero (30 de diciembre): en `feature/cristal-memoria-al-ocultar-2`, sin unir y sin verse en la laptop

- Los PDF vistos (hasta 64 MB) solo se soltaban si además se había buscado por significado. Ahora salen un minuto después de ocultar Scout, siempre (`ReleaseSeenDocuments`).
- Leer archivos y calcular significado cedían el paso al teclado y al ratón, no a la voz: quien habla no toca nada. Ahora esperan mientras se comprueba «Hey Scout» y mientras se dicta (`ForegroundUse.NoteVoice`), hasta 20 s, o 3 min con batería. Lo que se prepara para la voz no espera.
- El informe de Estado dice cuántos minutos llevaba oculto Scout al medir su memoria.
- Pruebas: `--seen-documents` y Scheduling.

### Borrar o mover un archivo que Scout está leyendo (29 de diciembre): en `feature/cristal-lectura-sin-bloqueo`, sin unir y sin verse en la laptop

- Al leer el texto de un archivo o calcular su huella, Scout lo abría sin permitir borrarlo, moverlo ni guardar otro encima. En un audio duraba toda la transcripción. Ahora lo permite (`FileShare.Delete`). Escribir dentro sigue esperando, para no leer media versión.
- Comprobado en Windows con el archivo abierto: borrar, mover, borrar y poner otro, y `File.Replace` funcionan. Un `File.Move` encima (`MoveFileEx`) se niega siempre que alguien lo tenga abierto, lo abra como lo abra.
- Si el archivo se va o lo reemplazan a media lectura, cuenta como un cambio (`ExtractionSourceLeft`), no como un fallo, y no se publica nada de lo leído. Un fallo de disco con el archivo en su sitio se sigue contando.
- **Regla:** todo archivo del usuario se abre con `SharedFile.Open` o con `FileShare.Delete`.
- Pruebas: `Scout.Extraction.Checks` (`LeftWhileReadChecks`) y `Scout.Hash.Checks`; el bloqueo solo existe en Windows.

### La primera barra y la primera vez de Ajustes (30 de diciembre): en `feature/cristal-varias-ventanas`, sin unir y sin verse en la laptop

Alexis notó bajones pequeños sin enchufar: al minimizar muchas ventanas de Scout y al abrir la barra por primera vez. En su informe de la aa9eb74 la peor pausa, 416 ms, fue con una página abierta y con batería.

- **Primera barra:** si Scout se abre a mano, lo que deja preparado (letras, primeras filas, música) caía a mitad de la animación. Ahora espera a que la barra haya salido (`OnceStill`) y va en turnos cortos.
- **Ajustes:** la primera vez leía todos sus controles y estilos. Se construye uno donde nadie lo ve, una sola vez, cuando nadie usa Scout (`WarmPages`), y se suelta.
- Medido en Windows sin tarjeta gráfica, dos veces antes y dos después. Parada más larga de la ventana en la primera barra: de 59-214 ms a 40-77. Abrir Ajustes por primera vez: de 185-187 ms a 80-137; las siguientes, 30-70 como antes. Que los 416 ms vinieran de ahí es una deducción.
- **Varias ventanas a la vez:** al minimizarlas y restaurarlas Scout casi no trabaja (1 a 6 % del tiempo). Al irse, cada ventanita cuesta de 3 a 13 ms. Repartir el cristal una sola vez para todas no mejoró nada y se quitó.
- Prueba: `Scout.Startup.Checks -- --several`, y con `--hidden` empieza oculta. `WindowPace` dice qué ocupó la ventana más de 15 ms.

### Buscar por significado con un índice grande y abrir un PDF (2 de enero): en `feature/cristal-significado-grande`, sin unir y sin verse en la laptop

El registro de Alexis con la 099dfd1 da de 25 a 28 s por búsqueda con significado, 24 de 26 canceladas, y hasta 3,5 s para un PDF.

- **Búsqueda, causa:** su índice (358 733 fragmentos) pasa de los 256 MiB reservados. Entonces cada búsqueda volvía a contar los fragmentos recorriendo la tabla entera, y cada letra cancelaba y tiraba la copia reducida a medio hacer.
- **Búsqueda, arreglo:** se pregunta primero por la copia reducida, que ya dice cuántos hay. Hacerla es una tarea aparte que una búsqueda cancelada no detiene, la escriben cuatro lectores en orden de disco, y se adelanta al terminar de leer archivos, enchufada. El modelo, las dimensiones y el índice no cambian.
- Índice inventado de ese tamaño, en Linux y con el disco frío, dos veces, con los mismos resultados:

| | Antes | Ahora |
|---|---|---|
| Primera búsqueda, sin copia reducida | 4,7 y 4,9 s | 1,5 y 1,5 s |
| Scout recién abierto, con la copia hecha | 3,9 y 3,5 s | 0,46 y 0,50 s |
| Búsquedas siguientes | 0,69 s | 0,11 a 0,15 s |
| Después de cuatro letras seguidas | 1,6 s | 0,07 s |
| Memoria máxima al hacer la copia | 584 MB | 395 MB |

- **PDF, causa:** en cada PDF se leían enteros los 90 MB del lector (131 bibliotecas) para comprobarlo, los pasos iban uno tras otro, y cada página se comprimía como PNG para descomprimirla enseguida. Sin el lector se abría un proceso por página.
- **PDF, arreglo:** el lector se comprueba entero una vez por sesión y después solo lo que cambie de tamaño o de fecha; los pasos van a la vez; la página llega sin comprimir (`PdfRaster`) y es idéntica punto por punto. Sin el lector, un solo proceso dibuja todas las páginas y se va a los 20 s. Una página escaneada muy ampliada ya no choca con el límite de 16 MB.
- En Windows de pruebas, hasta ver la primera página, mediana de dos pasadas:

| | Antes | Ahora |
|---|---|---|
| Lector de Scout, texto de 120 páginas | 0,94 y 0,94 s | 0,29 y 0,28 s |
| Lector de Scout, escaneado | 1,46 y 1,49 s | 0,15 y 0,14 s |
| Sin el lector, texto | 0,53 y 0,57 s | 0,12 y 0,13 s |
| Sin el lector, escaneado | 0,53 y 0,54 s | 0,07 y 0,08 s |

- El registro anota `pdf-page`: cuánto se esperó de verdad hasta ver la primera página y en qué. El tiempo `preview` de un PDF incluye además buscar el pasaje en todo el documento, con la página ya a la vista.
- **Falta:** medirlo en la laptop, y cuánto de los 25 s era la revisión continua de carpetas, que se arregla aparte.
- Pruebas: Retrieval y `--pdf-speed`.
### Cuadros perdidos con páginas y resultados al lado (2 de enero): en `feature/cristal-cuadros-estables`, sin unir y sin verse en la laptop

Sale de la versión única 099dfd1. En el registro de Alexis se perdían del 24 al 34 % de los cuadros con una página abierta y del 14 al 25 % con un documento al lado; con la barra sola, 5 %. El hilo de la ventana estaba casi libre: lo lento era dibujar.

- **Causa:** WPF vuelve a pasar el sombreador por toda la lente en cada cuadro en que se mueve algo encima (una lista, el cursor del texto, la mascota), aunque el escritorio de atrás no haya cambiado.
- **Arreglo** (`LiquidBackdropCapture.Surface`): la caja de cada lente guarda su cristal ya dibujado (`BitmapCache`), a la misma resolución que la pantalla. Se vuelve a dibujar en cuanto cambia lo de atrás, el tamaño, el tinte o la luz. Vale para barra, panel, reproductor, widgets y ventanas pequeñas.
- **Se ve igual:** al 100, 125 y 150 %, una diferencia de 1 sobre 255 como mucho en el cristal, por el redondeo.
- **Medido en Windows sin tarjeta, al 150 %:** página que se desplaza, de 22 a 37 cuadros por segundo; lista con documento al lado, de 25 a 41. Lo mismo que sin ninguna lente. Al 100 %, la página gasta menos de la mitad de procesador y los cuadros no suben, porque ahí manda acomodar la página. Con una película detrás y mientras el panel crece, igual que antes.
- **Prueba:** `Scout.Startup.Checks -- --still-glass`; con `SCOUT_GLASS_SHOTS` guarda las fotos. El fondo de prueba tiene que quedar detrás de Scout: por eso también comprueba que sin la lente la foto cambia.
- **Sin probar:** cuánto mejora en la AMD de la laptop, y si influye la revisión continua de carpetas. Se ve en el siguiente registro («frames»).
- **No sumar otra capa con efecto encima de todo el panel:** el borde que se disuelve (`ScrollSoftness`) todavía se repite en cada cuadro, y ahí sí cambia lo que dibuja.

### Mapa de carpetas

Hecho en `feature/cristal-carpetas`: solo se mueven archivos y se corrigen rutas. `App.xaml` se queda en la raíz, porque WPF lo busca ahí. Un archivo nuevo va en la carpeta de su parte, y una ruta a `Assets` desde un XAML empieza por `/`.

| `Scout.App` | Qué lleva |
|---|---|
| `Glass` | El motor de cristal |
| `Ventana` | La ventana principal: abrir, cerrar, tamaño |
| `Busqueda` | La barra y los resultados |
| `Ordenes` | Lo que se pide escrito o hablado |
| `VistaPrevia`, con `Pdf` y `Office` | Ver un archivo dentro de Scout |
| `Widgets` | Calendario, temporizador, copiado |
| `Musica` | Canciones, volumen y brillo |
| `Paginas` | Las páginas web y sus ventanitas |
| `Voz` | Dictado y «Hey Scout» |
| `Semantica` | Buscar por significado |
| `Indice` | Leer y vigilar los archivos |
| `Descargas` | Actualizaciones y modelos |
| `Ajustes`, `Atajos`, `Avisos`, `Favoritos`, `Almacenamiento`, `Arranque`, `Piezas` | Lo que dice su nombre |

`Scout.Core` usa los mismos nombres y añade `Trabajo` (turnos y reparto en segundo plano), `Documentos`, `Pdf`, `Multimedia`, `Indice/Ntfs`, `Textos` y `Sistema`.

## El registro de rendimiento (30 de diciembre): en `feature/cristal-registro`, sin unir y sin verse en la laptop

Alexis usa Scout un día entero y entrega un solo archivo: Ajustes, Estado, «Guardar registro». Todo se queda en su PC; Scout no lo envía.

- `PerformanceLog` (Scout.Core) escribe una línea por suceso en `rendimiento/AAAA-MM-DD-NNN.jsonl`, dentro del perfil. Junta lo de 10 s para no despertar el disco, guarda 14 días y 40 MB como mucho, y 1200 sucesos de cada clase por hora.
- **Sin datos privados por su forma:** nombre, dos palabras fijas del código y números. Nunca texto escrito o dicho, archivos, direcciones ni nombres de aplicaciones. Un suceso nuevo usa `PerformanceLog.Add` o `Time` con palabras fijas.
- Solo lo enciende `App.OnStartup`: los procesos auxiliares y las pruebas no miden.
- **Qué mide:** arranque y cierre; cada apertura hasta que se ve; la tecla Windows y la cápsula que escucha (pedida, dibujada, si de verdad estaba a la vista y cuándo se fue); dictado, «Hey Scout» y órdenes, sin lo que se dijo; búsquedas por etapa; vista previa y páginas; motor de significado; cuadros por segundo de cada uso; pausas de la ventana desde 100 ms; fallos; suspensión.
- **Fugas:** `PerformanceSampler` anota cada minuto a la vista y cada cinco oculto la memoria propia, el procesador, los identificadores y la memoria de la tarjeta (`Total Committed`), de la ventana y de cada auxiliar por su función.
- El archivo lleva también `resumen.txt` y los registros de fallos que ya existían, sin carpetas ni nombres de programas.
- Un arranque sin `end` se cerró de golpe.
- **Suspensión:** lo que la computadora durmió se resta de cada tiempo y va aparte en `asleep` (2 de enero, `feature/cristal-registro-2`). Antes, pedir «hiberna» salía como una orden de 14 horas.
- **Solo lo de Scout:** una aplicación abierta desde Scout nace de su proceso, pero ya no cuenta como auxiliar suyo, ni lo que ella abra. Una herramienta sin nombre propio cuenta solo si está en la carpeta de Scout o en su perfil (`other`).
- Pruebas: `Scout.Observability.Checks` y `Scout.Startup.Checks -- --measures` (Windows).

## Dónde está todo

| Rama | Qué es |
|---|---|
| `feature/scout-0.14.0-clean` | La buena. Cada subida se compila sola en GitHub. Continúa aquí. |
| `feature/scout-0.14.0-backend` | Trabajo del back end, sin integrar. |
| `experimental/arrastre-panel-0.14.0` | Commit `10d48e3`. Seis modos para medir el arrastre. Es código de medición: no la mezcles entera. |

La rama local antigua `feature/scout-0.14.0` tiene una ruta personal en su historial: **no se sube nunca**.

## Compilar y probar

```powershell
dotnet build Scout.slnx -c Release                          # todo
dotnet run --project tests/Scout.Material.Checks -c Release # una suite
dotnet run --project tools/Scout.ChecksRunner -c Release    # las portables
.\tools\Get-ScoutPreview.ps1 -Branch feature/scout-0.14.0-clean   # baja la compilada a C:\ScoutBuilds\nube
Scout.exe --data-directory C:\ruta\de\prueba                 # perfil aislado
```

- Compila `Scout.App` antes de `Material`: la suite lee `Scout.dll`.
- No borres `C:\ScoutBuilds\runtime-0.13.36`: las vistas previas enlazan sus modelos.
- Scout se oculta de las capturas. `F8` lo hace visible 30 s, pero en ese rato **la lente no está activa**.
- El HLSL del cristal está una sola vez, en `GlassShader.cs`, con dos entradas: `rest` (`LiquidGlass.ps`, una isla quieta) y `joined` (`LiquidFusion.ps`, las tres mientras se mueven). Se compila con `D3DCompile`, `ps_3_0`, nivel 3. Si cambias el texto, recompila los dos `.ps`. El doblez de los iconos tiene el suyo, `IconBend.ps` (entrada `main`), con el texto en `IconBend.cs`. `Material` compara los tres byte por byte.
- En reposo el sombreador también pinta el tinte y la orilla; `BarTint`, `BarRim` y sus parecidos se esconden y solo salen cuando no hay fondo que leer (escarcha, contraste alto, F8). Una isla nueva lo consigue pasando a `AttachSurface` un `GlassLayers` con su lente, su tinte, su orilla y su sombra.

## Reglas de Alexis

- Fondo siempre vivo y a resolución completa: nunca una imagen congelada, tampoco al arrastrar o sin foco.
- Barra, reproductor y resultados siempre oscuros, también con Windows en claro.
- La barra es una cápsula y conserva mascota (con su animación y su halo), reproducción, micrófono, ajustes y cerrar.
- El asistente no cambia. Sin anillo de avance alrededor de la mascota.
- Las pruebas no tocan `%LOCALAPPDATA%\Scout`. El repositorio es público: revisa cada subida; nada de datos personales, voz, modelos, registros o capturas.
- Commits a nombre de Alexis, sin coautoría de herramientas.

## La guía anterior frente al código (25 de diciembre)

| Etapa | Estado | Aplicado | Falta |
|---|---|---|---|
| 1. El parecido | Hecha | Gris 24 en barra y paneles: 83 % tras el texto de la barra y cristal limpio abajo, 74 % parejo en el panel. La guía pedía negro puro arriba; Alexis lo rechazó al verlo. Además, rellenos blancos translúcidos, sin pulido ni destello en la barra y las islas | El actualizador conserva la capa de pulido |
| 2. La orilla | Hecha | Curva de la lente, línea oscura a los lados y luz abajo | Revisar en pantalla la línea tenue de arriba (alfa 0,18), añadida para verla sobre negro; la guía pedía ninguna |
| 3. Una sola fórmula | **A medias** | Cápsula, separación de 12, sombra, y misma fórmula en reposo y en fusión | El texto HLSL ya es uno solo, `GlassShader.cs`. Los lados de la barra y de la isla de música se aclaran siguiendo el contorno (`Sides`, 0.35); el panel no, a propósito. `GlassFrame` describe cada cuadro y es la única entrada al sombreador, quieto o en movimiento; cada isla dice de qué está hecha en su `GlassLayers` |
| 4. Respuesta | **A medias** | Desenfoque de 3 a 5 al escribir (la guía pedía de 0,6 a 2; se leía el texto de atrás), luz al pulsar botones, menú que nace y vuelve a su botón, submenús. Una sola tabla de movimiento, `Spring` (respuesta, forma, líquido, ambiente), y tres niveles en `Motion`: completo, reducido (solo funde) y ninguno. Luz del toque dentro del cristal (`TouchLight`, `GlassTouch`): 4 % encima, 16 % al presionar y 35 % en las islas vecinas. Iconos que se doblan (`IconBend`, fuerza media): los tres de la música cuando se rompe el cuello y al tocarlos, y el micrófono al empezar a dictar | En movimiento reducido las islas y los menús aún se van de golpe, filas del menú que se aclaran desde borrosas, botón que se funde en el menú, sombra del menú que crece, entrada de la lente al abrir, cursor con halo |
| 5. Efectos y widgets | Hecha | Luz al escribir y al responder («La orilla»). La de buscar se quitó: Alexis la vio redundante con la mascota, anillo en actualizador, instalador y Almacenamiento, ventana de widgets (`Ctrl+G`), rehecha en la etapa 4 del manual | «La orilla» solo se encendió a mano |
| 6. El resto de la casa | En ramas, sin unir | Ver «Etapa 5 del manual» | Verla en la laptop |

## Atajos que se cambian

`ShortcutMap` (Scout.Core) es la única lista de lo que hace el teclado: las teclas de fábrica, las que cambió el usuario y sus comandos. En `settings.json` solo se guarda lo distinto de fábrica. De fábrica, `Ctrl+G` abre los widgets y `Ctrl+R` el reproductor; `Mayús+F4` y `F4` ya no hacen nada, pero se pueden volver a poner.

- Se cambian en Ajustes, Atajos. Dos acciones no comparten teclas: Ajustes dice de quién son y ofrece intercambiarlas.
- «En todo Windows» pide las teclas a Windows (`HotkeyRegistrations`, números desde 1000). Lo que actúa sobre un resultado solo sirve dentro de Scout.
- Hablarle a Scout es la acción `ShortcutMap.Talk`, `Ctrl+Mayús+Espacio` en todo Windows. Un toque hace lo mismo que el micrófono de la barra.
- **Mantener la tecla Windows** 0.4 s también le habla (lo eligió Alexis el 29 de diciembre; `Ctrl+Mayús+Espacio` se queda como alternativa). Solo con «Tecla Windows» encendida, y se apaga en Ajustes, Atajos. Soltarla después de hablar termina; soltarla antes deja que escuche hasta que se calla. Con otra tecla vuelve a ser de Windows y deja de escuchar. La tecla está retenida, así que nadie puede mirar si sigue abajo: lo dice `WindowsKey`, desde Scout o desde el auxiliar (avisos 13 a 15, protocolo 5). Un auxiliar anterior solo conoce el toque: Ajustes ofrece «Actualizar», que pide permiso de administrador.
- **La tecla Windows no se pierde.** Una tecla soltada sobre una ventana de administrador no llega a Scout: antes de cada toque se olvidan las que ya no están abajo (`WindowsModifierRouter.ForgetLost`). Con Scout ocupado, dos toques seguidos lo dejan abierto. El auxiliar devuelve la tecla a Windows solo si Scout lleva 3 s sin responder, no por una pausa corta, y Scout lo vuelve a llamar hasta que contesta.
- **Ventanas de administrador.** Una copia sin el auxiliar lo ofrece con un aviso y su botón «Activar» (`MainWindow.KeyBridgeOffer.cs`): si ya se usaba en otra copia, al abrirla; si nunca se ha usado, después de ver una ventana de administrador. El permiso sigue siendo de una sola copia y lo pide Windows. El auxiliar no tiene que ver con `Scout.Ntfs.Service`, el componente opcional que lee la lista de archivos del disco.
- **Un proceso menos.** Quien arranca el auxiliar (`launcher.rs`) se quedaba abierto esperándolo, así que había dos. Ahora solo espera cinco segundos, por si el arranque falla, y se va. `Install-And-Move.ps1` comprueba que queda uno y que sigue vivo.
- Con `Ctrl` sostenido medio segundo, cada icono de la barra enseña su tecla. Falta verlo sobre cristal real.
- Se rechazan las letras solas, `Ctrl+Alt` con una letra (es AltGr) y copiar, pegar y parecidas.

## Los procesos de Scout (30 de diciembre)

- **El componente del disco (`Scout.Ntfs.Service`)** empezaba con Windows y no se cerraba nunca, aunque solo hace falta para la primera lista de archivos. Ahora se instala a petición, Scout lo despierta cuando queda disco por leer (`MftDiscovery`) y se cierra a los dos minutos sin uso (`BrokerServer`).
- **Los cambios del disco** se leen siempre con el diario de Windows, sin el componente (`NtfsSources.TryOpenChanges`). Antes iban por él cada cinco segundos, y si un día no contestaba se pasaba al diario, que lleva su propia posición: todas las carpetas se revisaban otra vez. Quien ya lo tenga instalado hará esa revisión una última vez.
- Un componente de antes (`AlwaysOn`) sigue funcionando igual; en Estado, detalles técnicos, sale «Actualizar el componente de lectura», que pide permiso de administrador. En una descarga de prueba, que no lo trae, el botón ya no aparece.
- `Install-And-Rest.ps1` lo instala de verdad en la máquina de pruebas. `Scout.Startup.Checks -- --processes` escribe qué procesos hay sin páginas, con una, con dos y después de cerrarlas.

## Cuentas, nombres de programas e iconos de carpetas

- **Cuentas:** escrito, `1,500*2` daba 3 y dictado daba 3000. Ahora los dos leen el número con `SpokenSum.Plain`: la coma que solo puede separar miles separa miles, y también valen `1,234,567` y `1.234,50`. Un solo punto siempre es decimal. Por eso `round(2,345;2)` es ahora 2345. Se añadieron litros, galones, semanas y los nombres completos de kilos y kilómetros.
- **Programas:** «power point», «photo shop», «ppt», «fotoshop», «navegador» y «file explorer» no encontraban nada. Los nombres están en `ApplicationSearch.Known`; un nombre partido en dos se busca también junto.
- **Iconos:** una carpeta y un archivo sin extensión compartían icono en `FileIcons`, así que el primero en salir se lo ponía a los demás. Ahora cada carpeta pide el suyo. Lo cubre `Scout.Preview.Checks`. Falta verlo en la laptop.
- **Porcentajes:** `200+10%` daba 200.1 escrito y 220 dictado. Ahora un porcentaje suelto sumado o restado es esa parte de lo que va antes, en los dos: `200-15%` es 170 y «200 más 10 por ciento menos 5 por ciento», 209. `20%` solo sigue siendo 0.2, `200*(1+10%)` 220 y `50%+10%` 0.6.
- **Aprender qué se abre** (`QueryAffinityStore`): viene encendido (`QueryLearningEnabled`) y se enciende una vez en los perfiles que ya existían; quien lo apague después lo conserva apagado (`LearningVersion`). Antes se olvidaba en cuanto cambiaba el contenido del archivo, y nunca subía más de dos lugares. Ahora sigue al archivo aunque se edite, y a la tercera vez abierto con la misma búsqueda sube hasta donde lo dejan el nombre exacto, la frase exacta o tener todas las palabras. Se apaga y se borra en Ajustes, Búsqueda. Solo archivos; las aplicaciones ya se ordenan por uso.
- **Fechas:** «archivos de hoy», «ayer», «esta semana» y `fecha:` usaban el día de UTC, que en México cambia a las seis de la tarde: desde esa hora, «hoy» dejaba fuera lo hecho durante el día. `SearchQuery.Parse` usa ahora los días de la zona del usuario.

## La revisión de carpetas que no terminaba (2 de enero)

El registro de la 099dfd1 mostró una vuelta entera a todas las carpetas cada 46 s, también con Scout
oculto. El lector de cambios de Windows cuenta lo que pasa en todo el disco; lo que no se sabía ubicar
hacía revisar todo, y nada espaciaba esas revisiones.

- Una carpeta que Windows no deja abrir al usuario no tiene nada en el índice, que se hace listando
  carpetas como ese mismo usuario. `NtfsChangePump` lo pregunta ahora (`Inaccessible`), como ya hacía el
  servicio, y no la cuenta como cambio sin ubicar.
- De lo borrado, Windows solo dice a un usuario normal en qué carpeta estaba. Un archivo borrado junto a
  una carpeta elegida (por ejemplo, en la carpeta del usuario) se tomaba por un cambio de la carpeta de
  arriba y pedía revisar todo: medido en Windows, en las 116 lecturas de 10 minutos. Un archivo no puede
  ser esa carpeta; una carpeta sin nombre queda como cambio sin ubicar.
- Una carpeta borrada se recuerda (`buried`): el último apunte de un archivo suyo puede llegar después.
- Lo que siga sin explicación pide revisar todo, pero con descanso: 5 minutos la primera vez, el doble
  cada una, una hora como mucho (`CatalogRefreshPolicy`, motivo `usn-unresolved-rest`). Un cambio que sí
  se sabe de una carpeta elegida no espera.

Pruebas: `Scout.Changes.Checks` (en Windows, con una carpeta cerrada de verdad) y
`Scout.NativePriority.Checks`.

## Más documentos por dentro

- **Qué se lee** (`DocumentKinds.cs`): Word, Excel y PowerPoint 97-2003, los que llevan macros o son plantilla, RTF, hojas y presentaciones de LibreOffice, libros EPUB, correos `.eml`, `.msg` y `.mht`, subtítulos, contactos, calendarios y más textos y código. Los lectores están en `Documentos/`: `CompoundFile`, `OldOfficeText`, `RtfText`, `MailText` y `BookText`, sin bibliotecas nuevas. No se leen `.xlsb` ni los que tienen contraseña (`document_encrypted`).
- **Word** añade sus notas, comentarios, encabezados y pies al final del texto. Por eso `.docx` pasa a la versión 2 y los que ya estaban se leen otra vez, poco a poco. Ningún otro formato que ya se leía se repite.
- **Archivos grandes:** Office, LibreOffice y EPUB se leen hasta 200 MB, porque solo se abren sus palabras. Los que una versión anterior dejó fuera por pesar más de 25 MB se piden una sola vez (`ReadLargeOfficeOnce`, esquema 14002).
- **Vista previa:** los de macros y plantillas se dibujan como los normales; lo demás, como texto. Los `.doc`, `.xls` y `.ppt` siguen usando la vista de Windows cuando hay Office.
- **Pruebas:** `MoreDocumentChecks.cs`, con muestras en `tests/fixtures`. Además se dañaron al azar unas 280,000 copias de ocho muestras: ninguna cerró el lector ni tardó más de 50 ms. Falta probarlo con archivos hechos por Office y en la laptop.

## Pendientes, en orden

1. **Que Alexis vea en su pantalla la etapa 1** (tabla de arriba) y lo corregido después de `7eb1ba8`:
   - `LiquidLegibility`, con fondos claros, sube el tinte.
   - Al responder, la luz respira mientras una etapa tarda y se apaga a los 8 s sin avance. Antes se quedaba quieta.
   - La fila bajo el ratón (`RowHoverBrush`, 4 %) ya no parece otra fila seleccionada (`SelectionBrush`, 16 %).
   - Menús casi opacos (`MenuGlassAlpha`), línea tenue arriba en la barra, y Escape devuelve el foco al buscador.
2. **Arrastre con el panel abierto:** 74 cuadros/s en una pantalla de 144. Ver abajo.
3. **Ver en Windows la etapa 2 del cristal** (un solo sombreador, `GlassFrame`, lados claros, tabla de movimiento, luz del toque e iconos que se doblan). Está compilada y con pruebas, pero nadie la ha visto sobre cristal real.
4. **Etapa 4:** el resto de la fila.
5. **Etapa 6:** ya está en el código, es la etapa 5 del manual. Falta que Alexis la vea.
6. Widgets con páginas, calendario y mensajes reales, y «La orilla» con una respuesta semántica real.
7. Suite `Startup`: falla con «Parameter count mismatch» desde antes del rediseño, porque `CreateAdapter` cambió de parámetros.

## El arrastre

Laptop con RTX 3060 y 144 Hz, 5 pasadas alternadas, medianas:

| | Antes del rediseño | `7eb1ba8` |
|---|---|---|
| Barra sola | 141 cuadros/s | 139 |
| Panel abierto | 75 | 74 |
| Ventana visible al arrancar | 928 ms | 939 ms |
| Cuadro más largo al arrancar | 86 ms | 76 ms |

Además, el fondo del cristal aparece desfasado cerca de la mitad de los refrescos, hasta unos 15 px. Se midió sobre el código anterior y con Scout visible para capturas, lo que podría influir.

**Descartado**
- Esperar el cuadro con un temporizador más preciso: no ayudó y se revirtió.
- Un `NOPRESENT` por cada movimiento: hay de 0 a 2 por arrastre, con 168 a 300 movimientos.
- La refracción: quitarla no cambia nada.
- Mover la ventana un cuadro después: 84 cuadros/s, pero el fondo se desfasa hasta 41 px.

**Ayuda, pero no basta:** evitar que WPF apague el dibujo al mover la ventana sube de 73 a 83. Es parte de la causa, no toda.

**Los seis modos ya se midieron**, con cuatro pasadas cada uno y el panel abierto. El código está en `experimental/arrastre-panel-0.14.0` (`SCOUT_DRAG_TEST=A` hasta `F`). Para repetirlo, en `tools/evaluation/arrastre` de esa rama: `dotnet build -c Release` en `hook`, `driver` y `vigia`, y `SCOUT_BUILD=<compilación> bash todo.sh` desde Git Bash, sin tocar el equipo.

| Modo | Qué hace | Cuadros/s |
|---|---|---|
| A | Como hoy | 78 |
| B | Solo redibuja, sin mover la ventana | 90 |
| C | Solo mueve, sin redibujar | 69 |
| D | Como hoy, con el contenido del panel oculto | 85 |
| E | Sin el aviso con el que WPF apaga el dibujo | 88 |
| F | La ventana ocupa el monitor y solo se mueven las islas | 88 |

Ninguno se acerca a 144. Hasta solo redibujar se queda en 90, así que el límite no es solo mover la ventana. F alinea mejor el fondo, pero enseña un cuadro vacío al cambiar de tamaño; con una vista auxiliar viva se evitó, y en otra comparación con más carga dio 65 frente a 66 de A. **No hay una mejora demostrada.** El detalle está al final de `DISENO_SCOUT.md`. Siguiente pregunta útil: qué limita el modo B.

## Qué se probó de verdad

- **En la laptop, `7eb1ba8`:** cifras de arriba; resplandores al escribir y al buscar; menús y submenús con teclado y ratón; abrir y cerrar widgets, volumen y brillo; lectura sobre blanco, negro, texto y video.
- **En un Windows de la nube, sin tarjeta gráfica:** compilación, arranque y cierre, posición de widgets y submenús, y las suites `Material`, `Layout`, `Theme`, `Navigation`, `LauncherState`, `Preferences`, `Localization`, `ActionPanel`, `Widgets`, `LauncherQol`, `Html` y `Setup.Ui`.
- **Sin probar:** música real, accesos web, respuesta semántica real, motor de voz, varios monitores y otras escalas de pantalla.
