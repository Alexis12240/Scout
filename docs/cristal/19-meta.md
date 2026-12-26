# La meta: Spotlight y Siri AI

Esta guía manda sobre las demás. Describe a dónde tiene que llegar Scout: el aspecto que Apple usa en 2026 para Spotlight y Siri, pasado a las medidas de Scout.

**En una frase:** negro arriba para leer, cristal casi limpio abajo para ver, y una sola línea de luz en la orilla inferior.

![La barra en cápsula con la mascota y sus cuatro iconos, los resultados y la ventana de widgets. Calculada con las medidas de Scout; no es una captura.](img/g02-meta-completa.jpg)

*La barra en cápsula con la mascota y sus cuatro iconos, los resultados y la ventana de widgets. Calculada con las medidas de Scout; no es una captura.*

## Lo que ya decidiste

- **La barra es una cápsula.** Radio de 37 en 74 de alto.
- **La mascota se queda** en la barra, con su animación, sin cambios.
- **El halo de la mascota también se queda** como está hoy. El anillo de avance nuevo va solo en el instalador, el actualizador y Almacenamiento.
- **Se quedan los cuatro iconos:** reproducción, micrófono, ajustes y cerrar.
- **La barra y los resultados son siempre oscuros,** también con Windows en modo claro.
- **Al responder, la luz recorre la orilla** y baja a la fila de la respuesta. Al escribir y al buscar, como las viste.
- **El asistente se queda como está hoy.** La ventana que le había propuesto pasa a ser la de los widgets.

## Qué cambia frente a hoy

![La barra de hoy y la nueva: vacía, al escribir, al buscar y sobre una ventana blanca.](img/g01-barra-hoy-meta.jpg)

*La barra de hoy y la nueva: vacía, al escribir, al buscar y sobre una ventana blanca.*

Scout ya tiene un degradado oscuro de arriba a abajo. La dirección era buena; le falta extremo:

| Opacidad del negro en la barra   | Arriba | A la mitad | Al 80 % | Abajo |
|----------------------------------|--------|------------|---------|-------|
| Scout hoy, tema oscuro **\[C\]** | 89 %   | 75 %       | 57 %    | 42 %  |
| La meta **\[M\]**                | 100 %  | 91 %       | 57 %    | 22 %  |

Con 89 % arriba el fondo todavía se cuela detrás del texto, y con 42 % abajo el cristal no alcanza a verse limpio. En la meta las dos cosas se separan: **donde hay texto no hay fondo, y donde hay fondo no hay texto**.

## Las tres superficies

|                           | Barra                                 | Panel de resultados               | Ventana de widgets                 |
|---------------------------|---------------------------------------|-----------------------------------|------------------------------------|
| Para qué                  | Escribir                              | Leer una lista                    | Mirar y tocar controles            |
| Tinte                     | Negro en degradado, los últimos 52 px | Gris 24 parejo al 74 %            | Negro en degradado, toda la altura |
| Desenfoque de lo de atrás | 0.6 px vacía, 2 px con texto          | 4 px                              | 4 px                               |
| Lente                     | Completa, alto óptico 74              | Completa, tope de 84              | Completa, tope de 84               |
| Orilla                    | Oscura a los lados, luz abajo         | Igual, más una línea tenue arriba | Oscura a los lados, luz abajo      |
| Esquina                   | Cápsula, 37                           | 23                                | 30                                 |
| Sombra                    | 4 %, muy difusa                       | 8 %                               | 8 %                                |

El desenfoque y la lente salen de tus capturas **\[M\]**. El gris del panel es un poco más cerrado que el de Apple a propósito: el suyo ronda 36 al 66 %, y con eso el texto secundario baja a 3.5:1 sobre blanco. Con 24 al 74 % queda en 4.9:1 **\[M\]**.

## La barra

### Qué lleva y dónde

Son las piezas y las columnas que Scout ya tiene **\[C\]**. En una cápsula caben sin quitar ninguna:

| Pieza                          | Centro, medido desde su lado | Cuándo aparece hoy **\[C\]**                                   |
|--------------------------------|------------------------------|----------------------------------------------------------------|
| Mascota, 32 px                 | 37 desde la izquierda        | Siempre                                                        |
| Texto                          | empieza en 66                | Siempre; en una página interna deja su lugar al título         |
| Reproducción, las siete barras | 150 desde la derecha         | Siempre, menos en páginas internas. Se mueve cuando suena algo |
| Micrófono                      | 112                          | Igual. Al dictar se vuelve el icono de detener                 |
| Ajustes                        | 75                           | Igual                                                          |
| Cerrar                         | 37                           | Siempre, también en páginas internas                           |

**Un solo cambio de espacio:** el relleno lateral pasa de `16,0` a `14,0,18,0`. Con eso la mascota y el botón de cerrar quedan justo en el centro de cada punta redonda, a 37 px. El círculo que sale al pasar el ratón sigue la misma curva que la cápsula. No hace falta mover nada más.

**El halo no cambia.** El halo de actividad de 40 px que Scout ya tiene alrededor de la mascota (`ActivityHalo`) **\[C\]** se queda como está, y cabe en la punta sin tocarlo. El anillo de avance nuevo no va ahí.

### La mascota

No cambia: sigue mirando lo que escribes, se vuelve tres puntos al buscar y reacciona al encontrar o fallar. Sus cuentas sobre el degradado nuevo, con una ventana blanca detrás **\[M\]**:

| Acento  | En su centro | En su punta de abajo | Ojos sobre el cuerpo |
|---------|--------------|----------------------|----------------------|
| Azul    | 5.7:1        | 2.7:1                | 5.6:1                |
| Violeta | 4.9:1        | 2.3:1                | 4.8:1                |
| Cian    | 9.6:1        | 4.5:1                | 9.4:1                |
| Morado  | 6.3:1        | 3.0:1                | 6.1:1                |
| Ámbar   | 10:1         | 4.7:1                | 9.8:1                |
| Coral   | 7.0:1        | 3.3:1                | 6.9:1                |

Un dibujo necesita 3:1. Solo la última punta, los 2 o 3 px de abajo, queda corta en azul y violeta cuando detrás todo es blanco; la figura se reconoce igual. Los iconos de la derecha, en blanco al 85 %, dan 7.6:1 o más **\[M\]**.

Al abrir algo, la mascota se mueve 4 px a la izquierda. En la cápsula sigue dentro, con 17 px libres hasta la orilla.

### El degradado

Lo medí en tu captura del iPhone, columna por columna. Es cuánto pasa del fondo, de 0 a 1:

| Altura relativa | 0.30 | 0.41 | 0.49 | 0.61 | 0.73 | 0.86 | 0.98 |
|-----------------|------|------|------|------|------|------|------|
| Medido          | 0.01 | 0.04 | 0.08 | 0.17 | 0.31 | 0.48 | 0.72 |
| Fórmula         | 0.00 | 0.03 | 0.08 | 0.19 | 0.34 | 0.53 | 0.74 |

La fórmula, con `yb` como distancia a la orilla de abajo en píxeles independientes:

``` hlsl
// L = largo del degradado: 0.70 del alto en la barra, con tope de 90
float u    = saturate(1 - yb / L);
float lado = 0.35 * exp(-xs / 30) * smoothstep(0.12, 0.35, 1 - yb / alto);
float T    = 0.78 * pow(saturate(u + lado * (1 - u)), 1.75);
c *= T;                       // tinte negro: multiplicar basta
```

- `xs` es la distancia al lado más cercano. Ese término hace que los extremos sean más claros que el centro, porque en Apple el degradado sigue el contorno y no una regla horizontal **\[M\]**.
- El largo es casi fijo: 69 pt en la barra de 99 y 90 pt en la respuesta de 204 **\[M\]**. **Al crecer la superficie, crece la zona negra, no la clara.**
- Multiplicar por `T` da lo mismo que poner una capa negra con opacidad `1 - T`. Por eso cabe en lo que Scout ya tiene.

### Para probarlo sin tocar el sombreador

Cambia las paradas de `CreateTint` en `Glass/LiquidVisuals.cs`. Solo pierdes el aclarado de los lados:

``` csharp
// (alfa, posición), color negro
(255, 0.00), (255, 0.30), (248, 0.40), (233, 0.50), (210, 0.60),
(180, 0.70), (145, 0.80), (103, 0.90), (56, 1.00)
```

Hazlo primero. Son diez minutos y enseña el 80 % del cambio **\[E\]**.

### Qué puede ir encima

Con lo peor detrás, que es una ventana blanca:

| Altura en la barra de 74 | Fondo resultante | Texto blanco | Texto al 62 % |
|--------------------------|------------------|--------------|---------------|
| Centro, 37               | 22               | 18:1         | 7.5:1         |
| 48                       | 59               | 11:1         | 5.4:1         |
| 55                       | 92               | 6.7:1        | 3.7:1         |
| 59                       | 110              | 5.1:1        | 3.0:1         |

**Regla:** el texto principal termina arriba de los 59 px y el secundario arriba de los 50. Con letra de 20 centrada, los dos caben de sobra. Los iconos de la derecha y la mascota también.

El texto de ayuda va en blanco al 55 o 60 %, no en un gris del tema. Apple lo pone más tenue, cerca de 48 %; no lo copies tan bajo.

### Cuando hay texto

El desenfoque del fondo sube de 0.6 a 2 px al escribir la primera letra y baja al borrar la última **\[M\]**. Así la barra vacía luce el escritorio y la barra en uso lo calma. Anímalo en 180 ms, sin rebote. No lo recalcules con cada tecla.

### El cursor

Blanco, de 2 px, con un halo de color a cada lado: frío a la izquierda y cálido a la derecha **\[M\]**. Respira con un ciclo de 1 segundo. En WPF son tres rectángulos: uno blanco y dos difusos de 6 px al 45 % detrás.

## El panel de resultados

- El tinte es parejo porque la lista ocupa toda la altura. **Aquí un degradado sería un error:** las últimas filas quedarían sobre fondo claro.
- La separación con la barra es de 12 px; hoy Scout usa 8. Con 12 se leen como dos piezas de la misma familia.
- Encabezados de grupo en blanco al 72 %, líneas divisorias en blanco al 18 %.
- La fila seleccionada lleva blanco al 16 % con esquina 13. **No lleva color.** Su texto secundario sube a 92 % para no bajar de 4.5:1.
- El color aparece una vez: en la acción principal, abajo a la derecha. La [guía de tintes](20-tintes-controles.md) dice por qué.

## El asistente

Se queda como está. Hoy reconoce órdenes escritas y habladas, las enseña como una fila y contesta en esa misma fila o con un aviso corto **\[C\]**. No lleva ventana ni conversación. Lo único nuevo es cómo avisa que respondió: la luz de la orilla, en [Efectos puntuales](22-efectos.md).

## La ventana de widgets

La ventana de 400 de ancho que imitaba a Siri ahora es para widgets. El material es el mismo; cambia lo que lleva dentro.

### De qué parte

| Lo que Scout ya tiene **\[C\]**                                                                         | Dónde vive hoy                          | En la ventana                             |
|---------------------------------------------------------------------------------------------------------|-----------------------------------------|-------------------------------------------|
| Reproductor: portada, título, artista, posición, anterior y siguiente                                   | Tira de 410 × 64 bajo la barra          | Arriba, con la portada grande y el avance |
| Volumen y brillo, con sus cuatro porcentajes                                                            | Dentro de los resultados                | Una tarjeta con dos deslizadores          |
| Seis accesos web: WhatsApp Web, Apple Music, Spotify, Google Calendar, Outlook Calendar y YouTube Music | Se abren dentro del panel de resultados | Una fila de botones redondos              |

**Lo que no existe todavía:** una ventana propia para widgets. Los accesos web son páginas completas y opacas, dibujadas por el navegador integrado, así que **el cristal no puede verse a través de ellas**. Solo puede ir en el marco y en la barra de arriba. Por eso en esta ventana son botones que abren la página, no la página misma.

En ajustes se llaman «Accesos web» y en el panel de acciones «Widgets web». Conviene un solo nombre: yo usaría «Accesos web» para las páginas y «Widgets» para lo que dibuja Scout.

### El material

Ventana de 400 de ancho, esquina 30, separada 12 px de lo demás. Su degradado ocupa toda la altura:

``` hlsl
float u = 1 - yb / alto;
float T = saturate(0.74 * (1 - pow(1 - u, 1.5)) - 0.03);
T = min(T, 110.0 / max(luzFondo95, 110.0));   // tope para que el texto se lea
```

``` csharp
// lo mismo como paradas de pincel, sin el tope
(255, 0.00), (235, 0.10), (209, 0.20), (173, 0.35), (141, 0.50), (113, 0.65), (91, 0.80), (74, 1.00)
```

**El tope es nuestro, no de Apple.** En su ventana, abajo de la mitad, el texto blanco sobre fondo blanco queda cerca de 2:1 **\[M\]**. Con el tope, el texto principal no baja de 5:1.

### Qué va adentro, de arriba abajo

1.  **Botones redondos** de 34 px: cerrar a la izquierda, abrir en grande a la derecha. Blanco al 13 %.
2.  **Reproductor.** Portada de 84 px con esquina 14, título de 16, artista de 13.5 al 78 %. Avance en blanco, no en acento. Reproducir en un círculo de blanco al 16 %.
3.  **Volumen y brillo,** en una tarjeta de negro al 27 % con esquina 18. El tramo lleno va en acento: es el único color de la ventana junto con la portada.
4.  **Accesos web,** en una tarjeta de negro al 36 %: círculos de 44 px en blanco al 15 %, con su nombre debajo.

**Regla para el texto secundario:** abajo de los 200 px va siempre dentro de una tarjeta. Suelto sobre el cristal baja a 3.8:1 sobre blanco; en tarjeta sube a 5.7:1 **\[M\]**.

### Cuándo aparece y cuándo no

- Solo muestra lo que tiene algo que decir. Sin música no hay reproductor, y la ventana se hace más corta.
- Si todo está vacío, no se abre.
- La tira del reproductor bajo la barra se queda. La ventana es la versión grande y nunca se ven las dos a la vez.
- Los accesos web siguen siendo voluntarios y se descargan a los 180 s sin uso, como hoy **\[C\]**.

## La orilla

``` hlsl
float d = -sd;                                             // distancia hacia adentro
float osc = exp(-pow((d - 0.35) / 0.45, 2)) * saturate(1 - 1.6 * max(-n.y, 0)) * (1 - n.y * n.y);
c *= 1 - 0.8 * osc;                                        // línea oscura a los lados
float luz = 0.62 * exp(-pow((d - 0.7) / 0.45, 2)) * pow(saturate(n.y), 1.4)
          + 0.16 * exp(-pow((d - 1.3) / 0.5, 2)) * (1 - abs(n.y));
c = 1 - (1 - c) * (1 - luz);                               // luz abajo, y un hilo a los lados
```

`n.y` es positivo hacia abajo. Arriba no va nada: el negro llega hasta el borde. En el panel se suma una línea de 0.30 arriba, porque ahí no hay negro que lo separe.

## Movimiento

Los tiempos de Apple están en [lo que dice Apple en 2026](apple-2026.md). Para Scout:

| Momento                       | Apple                           | Scout                                                                        |
|-------------------------------|---------------------------------|------------------------------------------------------------------------------|
| Abrir la barra                | 0.4 a 0.7 s, se pasa 3 %        | Hasta 120 ms, sin pasarse. Se abre demasiadas veces al día                   |
| Aparecen los resultados       | No lo pude medir                | 120 a 160 ms, solo opacidad y lente                                          |
| Se abre la ventana de widgets | La de Siri, 0.3 s y se pasa 3 % | Resorte: rigidez 320, amortiguación 26.7, masa 1. Nace del botón que la abre |
| Se cierra                     | Más rápida que al abrir         | 160 ms, sin rebote                                                           |

Ese resorte alcanza su punto más alto a los 0.26 s y se pasa 3 % **\[M, calculado\]**. Con menos movimiento activado, todo es un cambio de opacidad de 100 ms.

## Lo que no hay que copiar

- La apertura larga. Es bonita en un keynote y estorba en el uso diario.
- El texto blanco sobre la zona clara de la ventana.
- El gris tan tenue del texto de ayuda.
- La lupa enorme de los iconos: en el teléfono el fondo es una cuadrícula de iconos y luce; sobre un documento con texto distrae. Con texto denso detrás, sube el desenfoque a 2 px aunque la barra esté vacía.

## Qué implica que sea siempre oscura

- La barra, los resultados, el reproductor, el panel de acciones y la ventana de widgets dejan de seguir el tema de Windows. Los ajustes y los diálogos sí lo siguen.
- **Desaparece la variante clara de esas islas.** Era la que peor contraste daba, y con ella se va la mitad de las comprobaciones.
- Los textos de esas piezas ya no salen de `Ink` y `Muted`, que cambian con el tema: usan blanco al 98, 78 o 60 %. Es el único punto donde es fácil equivocarse, porque un texto oscuro sobre negro no se ve.
- Contraste alto de Windows sigue mandando sobre todo.

## Orden para implementarlo

1.  Paradas nuevas en el degradado oscuro y texto de ayuda en blanco al 60 %. Compara con la imagen de arriba.
2.  Panel con el gris 24 al 74 % y la fila seleccionada en blanco al 16 %.
3.  Orilla nueva, en el sombreador. Quita `LiquidPolishLayer` y `LiquidShineLayer` de las islas.
4.  Pasa el degradado al sombreador, con el aclarado de los lados.
5.  Desenfoque que sube al escribir.
6.  Cápsula, relleno `14,0,18,0` y separación de 12.
7.  Luz al escribir, al buscar y al responder.
8.  Ventana de widgets, empezando por el reproductor.

## Cómo comprobarlo

- Sobre blanco puro, el centro de la barra da 22 ±4 de luz y la orilla de abajo, sin contar la línea, 190 a 200.
- Sobre negro, la barra se distingue por su línea de abajo y nada más.
- Texto principal y secundario cumplen 4.5:1 con una ventana blanca detrás, en las tres superficies.
- La mascota y el botón de cerrar están a 37 px de su punta. La distancia a la orilla es igual en toda la curva.
- Cambia Windows a modo claro: la barra y los resultados no cambian.
- Escribir y borrar una letra diez veces seguidas no hace parpadear el fondo.
