# Otras fuentes

Lo que aportan otras sesiones de Apple, Windows, Material y quienes han construido este efecto. De cada una: qué dice, dónde, y qué cambia en Scout.

## Lo que más cambia

1.  **Abrir Scout casi no debe animarse.** Tres fuentes coinciden: lo que se usa cien veces al día con el teclado se siente lento con cualquier entrada.
2.  **Con ratón, el cristal reacciona menos** que con el dedo. Las medidas del video son de un dedo.
3.  **Los tiempos de Scout están en rango.** Coinciden con los de Windows y Material.
4.  **El borde al desplazar tiene dos estilos** y no se mezclan.

## Apple

### [Conoce el nuevo sistema de diseño, sesión 356](https://developer.apple.com/videos/play/wwdc2025/356/)

| Dónde | Qué dice                                                                                                     | En Scout                                                        |
|-------|--------------------------------------------------------------------------------------------------------------|-----------------------------------------------------------------|
| 2:06  | Tres formas: radio fijo, cápsula y concéntrica (radio de fuera menos margen)                                 | Radios 11, 9 y 15 para lo de dentro. [Forma](08-forma.md)       |
| 2:06  | En Mac, los controles pequeños y medianos siguen siendo rectángulos redondeados; cápsula solo en los grandes | La barra puede quedarse en 19                                   |
| 6:16  | Lo que se abre nace de su origen                                                                             | Ya se cumple con el panel; falta el botón. [Menús](11-menus.md) |
| 6:16  | Borde suave por omisión; duro para texto y encabezados fijos; uno por vista                                  | [Bordes al desplazar](13-desplazamiento.md)                     |
| 6:16  | No agrupar un icono con un texto                                                                             | [Composición](14-composicion.md)                                |

### [Diseño de interfaces fluidas, WWDC18](https://developer.apple.com/videos/play/wwdc2018/803/)

- Resortes con dos números, amortiguación y respuesta. Empieza al 100 % y baja a 80 % solo si el gesto trae impulso.
- 10 puntos de margen antes de tomar un movimiento como arrastre.
- Decide el destino por proyección, no por cercanía.
- El objeto va pegado al dedo, desde el punto donde se tomó.

**En Scout.** El resorte «líquido» ya usa 80 %. Falta la proyección al soltar la ventana.

### [Animar con resortes, WWDC23](https://developer.apple.com/videos/play/wwdc2023/10158/)

- Rebote 0 por omisión, 0.15 se siente ágil, 0.3 se nota, más de 0.4 es demasiado.
- La duración percibida es estable; el tiempo hasta detenerse, no. No esperes a que se detenga para seguir.

**En Scout.** Permite escribir la tabla con dos números por uso. [Movimiento](10-movimiento.md)

### [Efectos visuales propios, WWDC24](https://developer.apple.com/videos/play/wwdc2024/10151/)

Un sombreador de onda que nace en el toque, en 22:55:

``` hlsl
float t = max(0, time - distance / 1200);
float ripple = 12 * sin(15 * t) * exp(-8 * t);     // px
```

**En Scout.** Tentador y casi siempre excesivo. Un uso razonable: al soltar un archivo sobre la barra, con 3 px en vez de 12, una vez. Nunca en cada clic.

También: el texto entra por letras con desenfoque de un dieciseisavo de su alto. Sirve para el primer saludo, no para resultados.

### [Guía de materiales](https://developer.apple.com/design/human-interface-guidelines/materials.md)

- El cristal no va en el contenido. La excepción son perillas mientras se tocan.
- La variante transparente, solo sobre fotos o video, y con una capa oscura del 35 % si el fondo es claro.

### [Guía de movimiento](https://developer.apple.com/design/human-interface-guidelines/motion.md)

- Evita animar lo que ocurre muy seguido.
- Deja cancelar. Nadie debe esperar una animación.
- El cristal responde con más énfasis al tacto y con más calma al trackpad.
- Evita oscilaciones sostenidas, sobre todo cerca de 0.2 Hz, que es una cada cinco segundos.

**En Scout.** El último punto toca a la mascota y a cualquier brillo que respire en reposo.

### [Adoptar Liquid Glass](https://developer.apple.com/documentation/technologyoverviews/adopting-liquid-glass)

- Quita fondos propios detrás del cristal: estorban.
- Junta los efectos en un contenedor. Rinde más y permite que se unan.
- Las hojas se vuelven más opacas al crecer.

**En Scout.** Es el argumento para una sola pasada en reposo, y para el grosor. [Capas](01-capas.md), [Grosor](07-grosor.md)

### [Laboratorio de diseño, WWDC25](https://developer.apple.com/forums/thread/791070)

- Cristal dentro de cristal se convierte en un relleno vivo.
- Evita grises opacos encima; no se mezclan bien con el fondo.

## Windows

### [Movimiento en Windows 11](https://learn.microsoft.com/windows/apps/design/signature-experiences/motion)

| Uso                        | Curva                     | ms            |
|----------------------------|---------------------------|---------------|
| Entrar                     | (0, 0, 0, 1)              | 167, 250, 333 |
| Moverse de un punto a otro | (0.55, 0.55, 0, 1)        | 167, 250, 333 |
| Salir                      | (0, 0, 0, 1), con fundido | 167           |
| Fundido mínimo             | lineal                    | 83            |

**En Scout.** Úsala en ventanas normales, como Ajustes. Así conviven con el resto del sistema.

### [Materiales en Windows 11](https://learn.microsoft.com/windows/apps/design/signature-experiences/materials)

- Mica para ventanas, acrílico para lo que aparece y se va, humo negro bajo un diálogo que bloquea.

**En Scout.** El menú de la bandeja está bien en acrílico. Un diálogo de confirmación pide oscurecer lo de atrás.

## Material

### [Resortes de Material 3](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)

| Velocidad                | Posición                | Color y opacidad |
|--------------------------|-------------------------|------------------|
| Rápida, piezas pequeñas  | 1400, amortiguación 0.9 | 3800, 1          |
| Normal                   | 700, 0.9                | 1600, 1          |
| Lenta, pantalla completa | 300, 0.9                | 800, 1           |

En duración percibida son 0.17, 0.24 y 0.36 s para posición. Los de Scout: 0.14, 0.24 y 0.40.

**En Scout.** La regla útil es separar forma y color. Hoy `BackEase` solo se usa en escala, así que ya se cumple.

## Movimiento e interacción

### [Detalles invisibles del diseño de interacción, Rauno Freiberg](https://rauno.me/craft/interaction-design)

- Un menú de comandos visto cien veces no necesita entrada. Al quitarle animaciones a su propia herramienta, la sintió más rápida.
- El menú de macOS aparece de golpe, se va con un fundido y la fila elegida parpadea en acento.
- Una acción ligera puede dispararse a mitad del gesto; una que borra espera a que sueltes.

### [No necesitas animaciones, Emil Kowalski](https://emilkowal.ski/ui/you-dont-need-animations)

- Menos de 300 ms. Un desplegable de 180 se siente mejor que uno de 400.
- Nunca animes acciones de teclado.
- La primera ayuda emergente espera; las siguientes salen al instante.

**En Scout.** Es la base de las dos entradas de [Aparecer](09-aparicion.md) y los dos tiempos de [Menús](11-menus.md).

### [Cómo funciona el desplazamiento de iOS](https://medium.com/@esskeetit/how-uiscrollview-works-e418adc47060)

Fórmulas de proyección y de tirar más allá del límite, con constante 0.55. Están en [Movimiento](10-movimiento.md) y [Toque](12-toque.md).

### [Criterios de movimiento reducido](https://developer.apple.com/help/app-store-connect/manage-app-accessibility/reduced-motion-evaluation-criteria)

Qué quitar y con qué reemplazarlo. Está en [Estados](15-estados.md).

## Cristal hecho por otros

### [Liquid Glass en el navegador, kube.io](https://kube.io/blog/liquid-glass-css-svg)

- Refracción de Snell con índice 1.5 sobre un perfil. Compara domo, domo cuadrado, cóncavo y labio.
- Prefiere perfiles convexos: los cóncavos leen fuera de la pieza.
- Luz de borde a −60°, casi la misma que usa Scout.

**En Scout.** Su modelo es el mismo que el actual. La medida del video se aparta de él: crece más rápido hacia el filo. Por eso propongo la curva ajustada y no otra física.

### [Haze, cristal para Compose](https://chrisbanes.github.io/haze/latest/effects/liquid-glass/)

Valores por omisión de una biblioteca en uso: la lente ocupa el 25 % del lado corto, fuerza 0.7, tinte blanco al 12 %, desenfoque 4, dispersión 0.

**En Scout.** El 25 % coincide con lo medido, donde el efecto muere en 0.29. También trae la dispersión apagada: apoya que sea un detalle.

### [Unión suave, Inigo Quilez](https://iquilezles.org/articles/smin)

La versión cúbica, que es la de Scout, no deja marca en la curvatura. Trae además una que devuelve cuánto pertenece cada punto a cada forma: sirve para mezclar tinte y grosor en el cuello sin calcularlo aparte.

### [Sombras de rectángulos redondeados, Raph Levien](https://raphlinus.github.io/graphics/2020/04/21/blurred-rounded-rects.html)

El radio de la sombra crece con el desenfoque: `sqrt(radio² + 1.25 · desenfoque²)`. Con la sombra ancha de Scout, 19 de radio y 8 de desenfoque dan 21.

### [Desenfoques rápidos, Intel](https://intel.com/content/www/us/en/developer/articles/technical/an-investigation-of-fast-real-time-gpu-based-image-blur-algorithms.html)

A mitad de tamaño cuesta unas seis veces menos. Por debajo de 7 × 7 no conviene reducir.

## Donde se contradicen

| Tema                  | Una dice                                               | Otra dice                                       | Para Scout                                              |
|-----------------------|--------------------------------------------------------|-------------------------------------------------|---------------------------------------------------------|
| Entrada al abrir      | el cristal se materializa en medio segundo (video 219) | nada de animación con teclado (Rauno, Emil)     | 130 ms y solo la lente; el texto desde el primer cuadro |
| Rebote                | botones que crecen 30 % (video 219)                    | menos énfasis con trackpad (guía de movimiento) | 5 %, como hoy                                           |
| Duración de un menú   | un segundo hasta quedar quieto (video 219)             | menos de 300 ms (Emil)                          | 180 ms con teclado, 450 con clic                        |
| Salir                 | la misma curva de entrada, 167 ms (Windows)            | resorte al 75 % (Scout)                         | se quedan los resortes; casi no se distinguen           |
| Material de los menús | cristal (Apple)                                        | acrílico (Windows)                              | cristal en los de dentro, acrílico en la bandeja        |
| Física de la lente    | Snell sobre un domo (kube.io)                          | curva más cerrada (medida del video)            | la medida                                               |
| Fuerza de la lente    | 0.48·H en el filo (medida)                             | 0.7 y tinte bajo (Haze)                         | 1, porque el negro ya protege el texto                  |

## Lo que no se pudo leer

- El análisis completo de Nielsen Norman sobre Liquid Glass. Solo citas de otra página.
- De las sesiones de Apple usé la transcripción y los códigos, no las volví a ver cuadro por cuadro como la 219. No traen medidas mías.
