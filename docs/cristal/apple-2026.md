# Lo que dice Apple del cristal de 2026

Esta es la parte de fuentes de la meta: qué dijo Apple en 2026 sobre Liquid Glass, Spotlight y Siri AI, qué se ve en sus videos y qué no documenta. La guía de la meta usa estos valores.

**En una frase:** Apple hizo el cristal menos transparente y más ordenado, y a Spotlight y Siri les dio una versión propia, negra arriba y clara abajo, que se ve en todas sus demostraciones pero que no explica en ninguna guía.

Cómo leer las marcas: **\[A\]** lo dice Apple, **\[M\]** lo medí sobre los cuadros del video o sobre tus capturas, **\[E\]** es una estimación mía. Los minutos son del reproductor de Apple Developer.

## Qué abrí y qué no

| Fuente                                                                                    | Qué hice                                                        | Para qué sirvió                                                        |
|-------------------------------------------------------------------------------------------|-----------------------------------------------------------------|------------------------------------------------------------------------|
| Keynote WWDC26 (sesión 101)                                                               | Vi en el reproductor 7:20 a 8:30, 39:12 a 40:35 y 42:37 a 43:50 | Es el único lugar donde Apple enseña Spotlight y Siri AI en movimiento |
| Platforms State of the Union (102)                                                        | Vi 22:38 a 23:05                                                | La comparación entre el cristal anterior y el nuevo                    |
| AppKit, sesión 289                                                                        | Vi 14:26 a 15:41, leí el resto                                  | Cristal interactivo en la Mac, bordes de desplazamiento, esquinas      |
| SwiftUI 269, UIKit 278, efectos gráficos 322, búsqueda 292, marca y color 251, y 250, 277 | Leí la transcripción                                            | Reglas de color, menús y estados                                       |
| Guías de diseño (HIG): Color, Botones, Materiales, Menús, Siri, Snippets                  | Leí las páginas vigentes                                        | Cuándo se tiñe un control                                              |

**Lo que no pude ver:** el rebote del cristal interactivo de la sesión 289. Lo intenté dos veces y los cuadros salieron quietos, así que de eso solo tengo lo que Apple dice con palabras.

## Los cambios que Apple sí anuncia

### 1. Difumina mejor lo que tiene detrás

- «To ensure exceptional readability, we tuned Liquid Glass so it diffuses complex content behind it much more effectively, while also creating more depth and separation» **\[A, 101, 7:20\]**.
- En la sesión 102 lo enseñan con una línea que recorre la pantalla **\[A, 22:45\]**.

> **Imagen de terceros no incluida.** Comparación de Apple, 102, 22:45. A la izquierda de la línea está el cristal de 2026 y a la derecha el anterior. WWDC26, sesión 102, minuto 22:45.

Medí las dos mitades en los mismos píxeles, con el mismo fondo quieto:

| Qué                                                       | Antes      | 2026     | Lectura                           |
|-----------------------------------------------------------|------------|----------|-----------------------------------|
| Contraste de la ilustración detrás, abajo del reproductor | 20.8       | 7.5      | Queda en 36 % **\[M\]**           |
| Contraste de la ilustración detrás, arriba                | 12.3       | 4.4      | Queda en 36 % **\[M\]**           |
| Escalón del borde amarillo sobre blanco                   | 164        | 86       | Queda en 52 % **\[M\]**           |
| Ancho de ese borde, de 10 a 90 %                          | 10 a 11 px | 5 a 6 px | El borde fino sigue ahí **\[M\]** |
| Fondo de la barra sobre gris claro                        | 251        | 236      | Ya no se va a blanco **\[M\]**    |
| Sombra justo debajo de la barra                           | 5 %        | 1 %      | Mucho más ligera **\[M\]**        |

Lo importante es el tercero y el cuarto renglón juntos: **no es un desenfoque más grande, es una mezcla**. El dibujo conserva algo de su borde fino y pierde la mitad de su contraste. Eso se consigue sumando dos desenfoques, uno corto y uno muy ancho, a partes casi iguales **\[E\]**. Para Scout es una buena noticia: ya calcula un desenfoque corto y puede sacar el ancho de una copia pequeña del fondo.

### 2. Borde oscuro y brillo más nítido

- «To establish more depth and separation, we also introduced a darkened edge along with brighter specular highlights» **\[A, 102, 22:50\]**.
- El borde oscuro mide 2 a 3 px en un cuadro donde la barra mide 215 px de alto, es decir, cerca de 0.7 pt **\[E\]**. Baja de 236 a 176, un 25 % **\[M\]**.
- Pegada por dentro va la línea de luz. Abajo llega a 255 sobre 246 **\[M\]**.
- En ese cuadro el brillo no me salió más alto que el anterior: lo que cambió es que es más angosto y que el borde oscuro lo separa del fondo **\[M\]**.

### 3. Un control para elegir cuánto se tiñe

- «A new slider in settings… anywhere from ultra clear to fully tinted» **\[A, 102, 22:57; 101, 7:42\]**.

> **Imagen de terceros no incluida.** El deslizador en sus tres posiciones. El punto medio es el valor de fábrica.

Lo que se mueve no es solo la opacidad. Hacia la derecha el cristal se aclara, lo de atrás pierde forma y el texto gana contraste, pero **la lente y el borde se quedan iguales** en las tres posiciones **\[M, a simple vista\]**. El punto medio trae una marca azul: Apple deja claro cuál es el valor recomendado.

### 4. Orden alrededor del cristal

- Las barras de herramientas son uniformes y las barras laterales llegan al borde de la ventana **\[A, 101, 8:09 y 8:24\]**.
- Los iconos laterales recuperan el color de acento, y eso ayuda a ver cuál ventana está activa **\[A, 101, 8:41\]**.
- Todas las ventanas comparten la misma esquina, más cerrada que antes **\[A, 101, 8:48\]**.
- Al perder el foco, los iconos y el texto bajan a la mitad de opacidad **\[A, 269\]**.
- El borde de desplazamiento se resuelve solo a uno definido, no difuso **\[A, 289\]**.
- Los menús ya no llevan iconos por defecto. Se piden cuando ayudan **\[A, 269 y guía de Menús, junio de 2026\]**.
- La opción de conservar el diseño viejo desaparece con Xcode 27 **\[A, 102\]**.

### 5. Cristal que responde, solo en controles

- «New in macOS 27, there is an effect that can be added to glass», que da «a sense that the control is responding to interaction» y «subtly bounces when clicked… A little goes a long way!» **\[A, 289, desde 15:04\]**.
- Es para controles o para contenedores de cristal con controles dentro, no para paneles de lectura **\[A\]**.

## Spotlight y Siri AI, cuadro por cuadro

Aquí Apple casi no dice nada: lo enseña. Los tiempos los saqué comparando capturas separadas por unas décimas, así que tienen un margen de más o menos 0.2 segundos.

### La barra

> **Imagen de terceros no incluida.** La barra de Spotlight en la Mac, 101, 42:40. WWDC26, sesión 101, minuto 42:40.

- Negro completo arriba y casi transparente abajo. En la columna más clara va de 2 arriba a 136 abajo, sobre un fondo de 160 **\[M\]**.
- Una sola línea brillante, abajo, de 1 px: 219 sobre 136 **\[M\]**. Arriba no hay línea.
- El cursor es blanco con un halo de color: azul verdoso por un lado y cálido por el otro **\[M\]**.
- Texto de ayuda gris, no blanco.

### Cómo se abre

> **Imagen de terceros no incluida.** La barra del iPhone al abrirse, 101, 39:41. WWDC26, sesión 101, minuto 39:41.

1.  Sale de una cápsula negra pequeña, con el texto borroso y tenue.
2.  En unos 0.35 s ya tiene su ancho completo y el texto está nítido.
3.  Se pasa un 3 % y vuelve: 397 px, luego 385, luego 378 **\[M\]**.
4.  Queda quieta entre 0.4 y 0.7 s después de empezar **\[M\]**.
5.  El cursor respira con un ciclo cercano a 1 segundo **\[M\]**.

En Scout esta entrada se tiene que recortar. La guía de aparición explica por qué: se abre con el teclado muchas veces al día.

### De la barra a la conversación

> **Imagen de terceros no incluida.** Mac, desde 101, 43:33. La barra se encoge, espera y crece hasta la ventana. WWDC26, sesión 101, minuto 43:36.

- Mientras escribes, Spotlight reconoce que es para Siri: «As I typed, Spotlight recognized this is a query for Siri» **\[A, 43:31\]**. Lo dice con texto gris al final de tu frase, «— Ask Siri», y ofrece otra salida en una cápsula aparte, «Show Results» **\[M\]**.
- Al dar Intro, la barra **se encoge** hasta una cápsula pequeña con una luz blanca suave. Tarda unos 0.3 s **\[M\]**.
- La luz se vuelve un anillo de puntos y aparece el aviso «Working». Luego cambia a «Searching»: el texto viejo se apaga, la cápsula se ajusta desde el centro y el nuevo se enciende, en 0.35 a 0.7 s **\[M\]**.
- Con la respuesta lista, la misma cápsula **crece** hasta la ventana en unos 0.3 s, se pasa un 3 % y se asienta **\[M\]**.
- La ventana llega primero con tu pregunta y el campo de texto, y lo de atrás muy desenfocado. La respuesta entra renglón por renglón, con el último tramo todavía tenue. Completa en unos 1.3 s **\[M\]**.

Nunca hay dos superficies a la vez: la barra es la cápsula y la cápsula es la ventana.

### La banda de luz de Siri

> **Imagen de terceros no incluida.** La forma de Siri al hablar, 101, 40:00. WWDC26, sesión 101, minuto 40:00.

Es la pieza más útil para tus efectos. La luz no está en el borde ni en el centro: vive **justo en la frontera donde el negro se vuelve transparente**. El núcleo es blanco (210 a 220), arriba tiene una orilla azul y abajo una cálida, y engorda con la voz **\[M\]**.

> **Imagen de terceros no incluida.** El resplandor al escuchar, 101, 40:31. WWDC26, sesión 101, minuto 40:31.

En pantalla completa la misma luz sube desde el borde de abajo: blanca azulada a la izquierda, naranja al centro y roja a la derecha **\[M\]**. A la derecha se ve el campo de texto en reposo, con los botones teñidos solo por lo que tienen detrás.

### Menús

> **Imagen de terceros no incluida.** Menú contextual en la Mac, 101, 42:52. WWDC26, sesión 101, minuto 42:52.

El menú toma el tono de lo que cubre, aquí verde, y lo aclara hasta que el texto oscuro se lee. Solo una fila es distinta: la de Siri va primero, con icono y sobre un relleno más oscuro. Lo demás es texto, con una palomita donde hace falta.

## Cuándo tiñe Apple

Es la base de la guía de tintes. Todo sale de la guía de Color y de la de Botones, versiones de diciembre de 2025, vigentes hoy:

- El cristal no tiene color propio: toma el de lo que hay detrás **\[A\]**.
- El color se reserva para dar énfasis: un estado o la acción principal **\[A\]**.
- Se colorea **el fondo** del control, no el símbolo ni el texto **\[A\]**.
- No se tiñen varios controles a la vez **\[A\]**. En una vista van uno o, como mucho, dos botones prominentes **\[A\]**.
- Sobre contenido colorido, los controles van en un solo tono **\[A\]**.
- Un botón que destruye algo nunca es el principal: lleva el texto en rojo, no el fondo **\[A\]**.

## Lo que Apple no documenta

Lo busqué en las guías de diseño, en las notas de versión y en las sesiones de 2026. No aparece:

- El degradado de negro a transparente, ni su fórmula.
- Que Spotlight y Siri sean oscuros aunque el sistema esté en claro.
- Medidas, radios, desenfoque o fuerza de la lente de esas dos superficies.
- Los tiempos de la barra, de la cápsula o de la ventana.
- Una pieza lista para usar que dé ese aspecto en otra app.

La página de diseño de Siri habla de atajos y frases, no de cómo se ve. Por eso la guía de la meta se apoya en tus cinco capturas y en estos cuadros, y lo dice en cada valor.

## Qué cambia para las guías de Scout

| Guía                           | Partía de 2025                             | Ahora                                                                 |
|--------------------------------|--------------------------------------------|-----------------------------------------------------------------------|
| [Tinte](05-tinte.md)           | Tinte plano, claro u oscuro según el fondo | Negro en degradado para barra, panel y asistente                      |
| [Adaptación](06-adaptacion.md) | Cambia de claro a oscuro                   | Siempre oscuro; solo se ajusta cuánto deja ver                        |
| [Borde](03-borde.md)           | Dos arcos de luz                           | Orilla oscura, luz abajo, y los dos arcos quedan para la pieza activa |
| [Lente](02-lente.md)           | Un desenfoque                              | Dos mezclados, y sube cuando hay texto                                |
| [Sombra](04-sombra.md)         | Crece sobre texto                          | Más ligera en general                                                 |
| [Aparición](09-aparicion.md)   | Sin tiempos de Apple                       | Con los tiempos de arriba, recortados para el uso diario              |
| [Menús](11-menus.md)           | Con iconos                                 | Texto, y un icono solo donde ayuda                                    |

## Fuentes

- WWDC26, sesiones 101, 102, 250, 251, 269, 277, 278, 289, 292 y 322, en developer.apple.com/videos/wwdc2026.
- Human Interface Guidelines: Color y Buttons (16 de diciembre de 2025), Materials, Menus, Siri y Snippets (8 de junio de 2026).
- Análisis de prensa que describe el aspecto, no valores: MacStories, reseña de iOS y iPadOS 27, página 5, que lo llama una esfera oscura flotante de Liquid Glass.
