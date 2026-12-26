# El video de Apple, minuto a minuto

Fuente: [Meet Liquid Glass, WWDC25, sesión 219](https://developer.apple.com/videos/play/wwdc2025/219/), 19:32.

Las medidas salen de capturas del reproductor a 929 × 523 px, con ampliaciones de hasta 4× en pausa. Precisión: tamaños ±2 %, tonos ±3/255, tiempos ±60 ms salvo que se indique. `H` es siempre el alto del cristal que se mide, para poder pasar los valores a cualquier isla de Scout.

Casi todas las tomas de 0:35 a 5:50 son animaciones de presentación, no capturas de una app. Donde eso importa, lo digo.

## 0:45 La luz vive en el borde y gira

> **Imagen de terceros no incluida.** Cinco momentos del disco: los dos arcos de luz giran. WWDC25, sesión 219, minuto 0:46.

**Se ve.** Un disco transparente. Lo único que lo dibuja son dos arcos brillantes, siempre opuestos, y una línea oscura finísima en el resto del contorno. El centro queda limpio.

**Medido.**

| Minuto | Posición de los arcos (como en un reloj) |
|--------|------------------------------------------|
| 0:46.9 | 9 y 3                                    |
| 0:47.3 | 8 y 2                                    |
| 0:48.0 | 7 y 1                                    |
| 0:49.4 | 6 y 12                                   |
| 0:50.0 | 5 y 11                                   |
| 0:51.0 | 4 y 10                                   |

- Giran unos 150° en unos 4.5 s: cerca de 33° por segundo **\[M\]**.
- El arco no es una raya: cae hacia dentro a lo largo de un 10 % del radio **\[M\]**.
- Cerca del extremo de un arco aparece una mancha pequeña con los colores separados. La dispersión se nota ahí y casi en ningún otro sitio **\[M\]**.
- Entre 0:47.3 y 0:50 hay una cuadrícula detrás. Las líneas se ven rectas en el 80 % central y solo se doblan desde 0.83 del radio hacia fuera **\[M\]**.

**En Scout.** La luz del relieve está fija arriba a la derecha y el brillo sigue al ratón solo en horizontal. Falta el par de arcos opuestos con un único ángulo que los mueva a los dos. Va en la guía de borde y luz.

**Comprobar.** Con fondo gris liso, el borde debe tener dos máximos separados 180° ± 10° y dos zonas casi apagadas entre ellos.

## 0:52 El contenido también se dobla al cambiar de forma

> **Imagen de terceros no incluida.** Disco que pasa a cápsula y a menú, con los iconos doblados. WWDC25, sesión 219, minuto 0:53.

**Se ve.** El disco se encoge a una gota, se estira a cápsula y los iconos aparecen **dentro** del cristal: doblados por el borde, borrosos y más grandes, hasta quedar nítidos.

**Medido.**

- Gota intermedia: 243 × 177 px. Cápsula final: 498 × 190 px **\[M\]**.
- El símbolo «+» mide 108 px mientras se deforma y 86 px en reposo: nace al 125 % **\[M\]**.
- Quedan nítidos unos 0.35 s después de que la forma empieza a ensancharse **\[M\]**.
- De cápsula a disco, el disco se pasa: 358 px de alto antes de quedarse en 333, un 7.5 % de más **\[M\]**.
- El menú nace de 330 × 434 px con esquinas más redondas, baja a 302 × 382 y respira hasta 310 × 390 **\[M\]**.

**El informe no lo decía:** no basta con animar la forma y desvanecer las filas. El contenido pasa por la misma lente que el fondo mientras la forma cambia.

**En Scout.** El menú que se abre ya descubre las filas con un recorte, pero sin doblarlas ni desenfocarlas. La guía de menús explica cómo añadirlo sin tocar la legibilidad final.

## 1:38 Esquinas que comparten centro

**Se ve.** Botones metidos en la esquina de un dispositivo, con contornos finos que repiten la misma curva hacia fuera.

**Medido.** En 1:38 el botón redondo tiene 33 px de radio y márgenes de 34 y 36 px. La esquina de la pantalla mide cerca de 68 px **\[M, ±5 px\]**. Se cumple `radio exterior = radio interior + margen` (33 + 35 = 68).

**En Scout.** Islas de radio 19, 17 y 23 con separación de 8. La regla sirve para lo que va **dentro** de cada isla: con radio 19 y margen 6, un botón interior debe llevar radio 13.

## 1:45 La sombra tiene un punto de luz dentro

> **Imagen de terceros no incluida.** Botón de cristal en perspectiva con luz concentrada en su sombra. WWDC25, sesión 219, minuto 1:45.

**Se ve.** En perspectiva, el botón flota. Debajo no hay una mancha oscura pareja: hay un anillo oscuro con un centro claro, porque el cristal concentra la luz.

**Medido.** En 1:45, sobre una superficie que lejos vale entre 92 y 114, el centro bajo el botón sube a 172–180 **\[M\]**.

**El informe no lo decía.** Visto de frente casi desaparece, así que en Scout es un matiz: la sombra puede ser un poco más débil justo bajo el centro y más fuerte cerca del contorno. Apple lo muestra solo en estas tomas de presentación.

## 2:30 La diferencia con el desenfoque de antes

> **Imagen de terceros no incluida.** Material anterior, cristal y cristal sobre casi negro. WWDC25, sesión 219, minuto 2:30.

**Se ve.** La misma cápsula sobre un horizonte duro. El material anterior convierte la línea en un degradado. El cristal la deja nítida en el centro y la dobla en el borde, tanto que la orilla vuelve a mostrar lo que hay cerca del centro.

**Medido.**

- Material anterior: la transición del 10 al 90 % ocupa unos 88 px en una cápsula de 218 px, 0.40·H. Equivale a un desenfoque gaussiano con sigma 0.16·H **\[M\]**.
- Cristal: ajusté la forma del lente a cinco cuadros. El modelo reproduce entre el 99.4 y el 99.7 % de los píxeles comparados **\[M\]**.

Desplazamiento de la muestra hacia el interior, según la distancia al borde:

| Distancia al borde / H | 0.005 | 0.02 | 0.04 | 0.06 | 0.10 | 0.15 | 0.20  | 0.25  | 0.29 |
|------------------------|-------|------|------|------|------|------|-------|-------|------|
| Desplazamiento / H     | 0.48  | 0.38 | 0.29 | 0.23 | 0.13 | 0.07 | 0.025 | 0.004 | 0    |

Una fórmula corta que lo sigue con error máximo de 0.016·H:

``` hlsl
// d: distancia al borde en px, H: alto de la isla en px, n: normal hacia fuera
float x = saturate(1.0 - d / (0.305 * H));
float offset = 0.495 * H * pow(x, 3.4);   // muestrear en p - n * offset
```

**Lo que cambia para Scout **\[C\]**.** Calculé la curva de su lente con el código actual, a intensidad 90 y para la barra de 74 de alto:

| Distancia al borde (px) | 1   | 2   | 4   | 6   | 8   | 10  | 15  |
|-------------------------|-----|-----|-----|-----|-----|-----|-----|
| Apple, llevado a 74 px  | 31  | 26  | 18  | 13  | 9   | 6   | 2   |
| Scout hoy               | 6.3 | 6.3 | 6.2 | 5.9 | 5.4 | 4.7 | 2.5 |

A partir de unos 12 px hacia dentro, las dos curvas ya se parecen. Lo que falta está solo en los primeros 8 px: ahí Apple mueve la imagen entre 2 y 5 veces más. Esa franja es la que crea una línea de otro color en el borde: la orilla enseña lo que está casi a media altura.

**2:36, sobre casi negro.** El interior es igual al fondo. Lo sostienen dos arcos claros, arriba a la izquierda y abajo a la derecha, y un contorno oscuro en el resto. Es la referencia directa para los bordes del cristal oscuro de Scout sobre negro.

**Comprobar.** Pon la barra sobre un corte de blanco a negro que quede al 40 % de su altura. En el borde superior, sobre lo blanco, debe verse una línea fina oscura. Con el corte al 60 %, la línea clara aparece en el borde inferior.

## 2:44 Los mismos efectos en controles de tamaño normal

> **Imagen de terceros no incluida.** Controles sobre fotografías. WWDC25, sesión 219, minuto 2:45.

**Se ve.** Una cápsula de 456 × 160 px sobre fotos. Dentro hay un desenfoque leve y el fondo se aclara. En el borde de arriba aparece una línea amarilla que viene de la flor, más cerca del centro.

En 2:54, el botón de pausa muestra **un anillo completo del color que tiene en el centro**. Es el mismo doblez, visto en un círculo.

**Para Scout.** Confirma que esa línea de otro color no es exclusiva de las animaciones: también está en los controles. En el reproductor, con la carátula detrás, es donde más se notaría.

## 2:57 Aparecer es encender el lente

> **Imagen de terceros no incluida.** Seis momentos de la aparición. WWDC25, sesión 219, minuto 2:57.

**Se ve.** Nada se desvanece como una imagen plana. Primero hay un anillo casi invisible que apenas dobla el fondo. Luego el lente gana fuerza, el icono entra translúcido y curvado, y todo se contrae hasta su tamaño.

**Medido** a 0.5× y pasado a tiempo real (±50 ms, porque la captura no permite fijar el primer cuadro):

| ms  | Diámetro / final | Ancho de la franja doblada / final | Ancho del icono / final | Icono                           |
|-----|------------------|------------------------------------|-------------------------|---------------------------------|
| 0   | sin rastro       | 0                                  | sin rastro              |                                 |
| 112 | 1.14             | 0.33                               | sin rastro              | solo un anillo tenue            |
| 206 | 1.12             | 0.49                               | cerca de 1.7            | mancha translúcida              |
| 292 | 1.11             | 0.62                               | 1.67                    | curvado, se refleja en el borde |
| 382 | 1.07             | 0.73                               | 1.27                    | lados aún curvos                |
| 467 | 1.03             | 0.89                               | 1.07                    | nítido                          |
| 563 | 1.00             | 1.00                               | 1.00                    | en reposo                       |

**El informe no lo decía.** El cristal entra **más grande** que su tamaño final y se contrae, y el icono exagera ese movimiento: 1.67 cuando el disco va en 1.11.

**En Scout.** Las islas aparecen con opacidad y el cristal hace un cruce de 0.05 s fuera y 0.12 s dentro. La guía de aparición da las curvas para animar potencia, ancho de la franja y escala.

## 3:39 El toque enciende el cristal por dentro

> **Imagen de terceros no incluida.** Toque, presión y arrastre. WWDC25, sesión 219, minuto 3:40.

**Medido.**

| Toma                            | Reposo       | Con el dedo              | Cambio                         |
|---------------------------------|--------------|--------------------------|--------------------------------|
| Botón de frente, 3:40           | 115 px       | 134 px                   | +16 %                          |
| Botón en perspectiva, 3:42–3:48 | 213 px       | 275 → 297 → 280 → 276 px | +39 % de pico, +30 % sostenido |
| Botón arrastrado, 3:52          | círculo      | 262 × 232 px             | 13 % más ancho que alto        |
| Menú arrastrado, 4:01           | 255 × 318 px | 290 × 308 px             | +14 % de ancho, −3 % de alto   |

- La luz nace bajo el dedo, llena el interior y también ilumina la sombra **\[M\]**.
- Con la luz al máximo, el icono pierde nitidez y contraste **\[M\]**.
- La cápsula de herramientas se desplaza unos 70 px cuando el dedo recorre unos 280: sigue al 25 % **\[M\]**.
- El contenido del menú se estira con el cristal; no se queda quieto dentro **\[M\]**.

**En Scout.** El botón crece 2 o 5 % en 120 ms y dibuja un resplandor en la capa de arriba. Falta que la forma siga al puntero y que la luz llegue a la sombra y a las piezas vecinas.

## 4:10 Los controles se levantan solo al tocarlos

> **Imagen de terceros no incluida.** Interruptor, deslizador y destello de fusión. WWDC25, sesión 219, minuto 4:10.

**Se ve.** En reposo, la perilla es blanca y opaca. Al tocarla se vuelve un lente transparente y más grande que flota sobre la pista.

**Medido.**

- Perilla: 130 × 84 px en reposo y 195 × 126 px levantada, 1.5 veces en cada lado **\[M\]**.
- Hay un punto medio con la perilla semiopaca y el verde borroso detrás **\[M\]**.
- En el deslizador, el valor se ve recto en el centro del lente y se dobla en el borde **\[M\]**.
- La sombra de una pieza transparente es un contorno oscuro con el interior claro, no un relleno **\[M\]**.

**El motivo, en palabras de Apple **\[A 4:10–4:31\]**:** el reposo queda tranquilo y, al actuar, el lente deja ver el valor que hay debajo.

## 4:43 El cristal se queda y cambia lo de dentro

**Se ve.** Al pasar de una pantalla a otra, los botones conservan su lugar. El icono que se repite («+») no se mueve ni se desenfoca. Los que cambian entran borrosos y se enfocan.

En 5:01, cuando dos piezas se funden, un destello blanco llena la masa común y los símbolos vuelven a enfocarse mientras el cuello se adelgaza.

**En Scout.** Es la regla para la barra cuando cambia de modo: mantener quieto lo que persiste y pasar por desenfoque solo lo que cambia. El destello de fusión tampoco existe hoy.

El menú de 5:05 a 5:23 ya está medido cuadro por cuadro en el informe anterior, sección 2.

## 6:21 Las capas, separadas

> **Imagen de terceros no incluida.** Contenido, lente, tinte, brillo y símbolo. WWDC25, sesión 219, minuto 6:27.

Es la toma más útil del video: Apple separa el botón en sus capas. De atrás hacia delante:

| Capa          | Qué se ve                                                                                   | Medido                                      |
|---------------|---------------------------------------------------------------------------------------------|---------------------------------------------|
| 1\. Contenido | La página, sin tocar                                                                        |                                             |
| 2\. Lente     | Una copia **opaca** del contenido, con una banda ancha en el borde que repite lo del centro | sin tinte ni brillo                         |
| 3\. Tinte     | Un disco plano, sin degradado ni borde                                                      | blanco 252 al 59 % sobre fondo gris 142–216 |
| 4\. Brillo    | Un anillo solo, vacío por dentro                                                            | 1 a 1.7 px de grosor en un disco de 133 px  |
| 5\. Símbolo   | Casi negro, sólido                                                                          |                                             |

- Dentro del anillo, el fondo es igual que fuera: la capa de brillo no aclara el interior **\[M, diferencia de 0 a 3/255\]**.
- El anillo llega a blanco arriba a la derecha y abajo a la izquierda. Se apaga abajo a la derecha **\[M\]**.
- Al juntarse, en 6:32, el anillo toma el color de lo que hay detrás: amarillo sobre amarillo y cian sobre azul **\[M\]**. Suma luz al fondo; no pinta blanco encima.
- La sombra no aparece en esta separación. Se ve al volver a la página, desde 6:32.

**Lo que no se puede ver.** El orden interno de los cálculos ni las fórmulas de mezcla de Apple. El orden de las capas sí se ve; la mezcla la deduzco del resultado.

## 6:35 Texto y foto pasando por debajo

> **Imagen de terceros no incluida.** Papel liso, texto y foto detrás del botón. WWDC25, sesión 219, minuto 6:35.

**Se ve.** Al entrar una línea de texto, las letras se curvan en el borde y se vuelven muy tenues dentro. La sombra gana fuerza. Con una foto oscura detrás, el botón sigue claro y deja ver una mancha del color de la foto.

**Dice Apple **\[A 6:35–6:55\]**:** la sombra sube sobre texto, y el tinte y el rango de tonos se mueven para mantener legible lo de arriba. Los elementos pequeños pasan de claro a oscuro por su cuenta.

> **Imagen de terceros no incluida.** Los mismos botones sobre oscuro y sobre claro. WWDC25, sesión 219, minuto 6:55.

**Se ve en 6:55 y 6:58.** Sobre la foto oscura, los botones casi no llevan tinte y el fondo se distingue nítido, con los bordes doblados. Tres segundos después, con el papel claro debajo, el mismo botón es blanco lechoso y el icono es negro.

En 6:55 se confirma la curva del lente en un control real: una segunda medida, menos exacta, coincide de 0.1·H hacia dentro (0.155 contra 0.134) y da un borde aún más fuerte, 0.64·H. El modelo acierta ahí el 97.8 % de los píxeles.

## 7:02 Más grande es más grueso

**Dice Apple **\[A 7:02–7:27\]**:** al crecer, el cristal simula un material más grueso: sombra más profunda, lente más marcado y luz más difusa.

> **Imagen de terceros no incluida.** Menú grande y botón sobre la misma flor. WWDC25, sesión 219, minuto 7:22.

**Se ve en 7:19.** El menú sobre la flor deja pasar los colores como manchas suaves, sin detalle, mientras que el botón de al lado conserva una mancha con borde claro. El tinte del menú toma el color de cada zona: rosa arriba y amarillo abajo.

Las medidas de tinte por tamaño están en el informe anterior: 48 % en el botón y 56 % en el menú.

## 8:09 La luz de color se derrama

> **Imagen de terceros no incluida.** La portada de un disco tiñe el panel lateral y su sombra. WWDC25, sesión 219, minuto 8:15.

**Se ve.** Un panel lateral de cristal junto a una portada de colores. El turquesa y el rojo de la portada entran en el panel por su lado, pierden fuerza hacia dentro y también colorean la sombra entre los dos.

**Medido** a la altura del turquesa, en un panel de 208 px de ancho con tono base 234:

| Distancia hacia dentro desde el borde   | 2 px | 20 px | 30 px | 50 px | 90 px |
|-----------------------------------------|------|-------|-------|-------|-------|
| Canal rojo (baja cuando entra turquesa) | 185  | 203   | 209   | 220   | 226   |

- Cae a la mitad a unos 30 px, el 14 % del ancho del panel **\[M\]**.
- Fuera del panel, la sombra es más turquesa justo junto al borde (179, 237, 232) que junto a la portada (207, 223, 222) **\[M\]**. No es la sombra de la portada: es la luz que sale del cristal.
- El rojo se nota menos: baja el verde de 230 a 218 dentro del panel **\[M\]**.

**Dice Apple **\[A 8:09–8:28\]**:** la luz del contenido vivo cercano cae sobre la superficie, se refleja, se dispersa y pasa a la sombra.

**El informe no lo decía.** Scout no tiene nada parecido: su sombra es negra y la capa de tinte no mira a los lados. Es un candidato claro para el reproductor, con la carátula como fuente de color.

## 8:29 Selección dentro de una barra

En 8:40, la pestaña elegida es una lente dentro de la barra y sobresale: 86 px de alto contra 80 de la barra, un 7 % más **\[M\]**. El texto elegido cambia de color y los demás quedan grises. En reposo, en 8:46, la fila elegida del panel es un relleno gris plano, no otro cristal.

## 8:52 Cómo desaparece la lista bajo el cristal

> **Imagen de terceros no incluida.** Borde suave: el contenido se aclara o se oscurece. WWDC25, sesión 219, minuto 9:26.

**Se ve.** El contenido no choca con los botones. Se disuelve hacia arriba con dos efectos juntos: se desenfoca y se mezcla con un velo del color del fondo. Con contenido claro el velo es claro; con contenido oscuro, en 9:36, es un oscurecimiento suave y el cristal pasa a oscuro.

**Medido** en 9:26, desde el borde superior de la pantalla. El borde inferior de los botones está a 99 px:

| Altura (px)                  | 6    | 30   | 53   | 88   | 100  | 111  | 123  | 135 |
|------------------------------|------|------|------|------|------|------|------|-----|
| Opacidad aproximada del velo | 0.90 | 0.79 | 0.74 | 0.46 | 0.30 | 0.20 | 0.11 | 0   |

- El efecto termina a 1.36 veces la altura donde acaban los botones **\[M\]**.
- El detalle fino desaparece hasta el borde inferior de los botones y se recupera entre 1.1 y 1.3 veces esa altura **\[M\]**.
- Los valores mezclan velo y desenfoque, porque con esta toma no se pueden separar. Tómalos como ±0.08.

> **Imagen de terceros no incluida.** Borde duro sobre una lista con encabezado. WWDC25, sesión 219, minuto 9:52.

**El borde duro, 9:41.** Cuando hay un encabezado de columnas, el efecto es parejo en toda la barra y termina en una línea fina: 222 sobre 237, un 6 % más oscura **\[M\]**. Las filas se cortan ahí, sin degradado.

**En Scout.** Las listas de Ajustes y del actualizador ya tienen una máscara que las desvanece en los extremos (banda 0.045); la de resultados no la usa. Le falta el desenfoque que crece hacia el borde y el velo del color del fondo. La guía 13 decide cuál usar.

## 11:04 El borde sobre negro

> **Imagen de terceros no incluida.** Cristal negro sobre negro y reloj de la pantalla de bloqueo. WWDC25, sesión 219, minuto 11:13.

**Se ve.** Es la referencia más clara para el tema oscuro. El cristal es casi del mismo negro que el fondo y se distingue solo por la luz del contorno.

**Medido** en 11:13, en una pieza de 224 px de alto:

| Zona                                         | Tono (0 a 255)                                   |
|----------------------------------------------|--------------------------------------------------|
| Fondo                                        | 10                                               |
| Interior                                     | 16                                               |
| Línea de abajo a la izquierda, la más fuerte | 90                                               |
| Línea de arriba                              | 68, sin resplandor                               |
| Izquierda                                    | 47                                               |
| Derecha                                      | 26                                               |
| Resplandor hacia dentro, abajo               | 57, 36, 22 y 19 a los 2, 8, 14 y 20 px del borde |

- La línea ocupa 1 o 2 px; el resplandor entra un 9 % del alto, y solo en el lado iluminado **\[M\]**.
- El lado opuesto lleva línea sin resplandor. Esa diferencia es lo que da volumen.

En 11:25 y 11:29, el reloj de la pantalla de bloqueo pasa de gris plano a cristal cuando se enciende la luz: primero hay relleno, luego borde y refracción. Apple dice que esas luces recorren la silueta al bloquear y desbloquear **\[A 11:19–11:37\]**.

## 11:39 Las capas otra vez, con cuadrícula

> **Imagen de terceros no incluida.** Las capas de una cápsula sobre una cuadrícula. WWDC25, sesión 219, minuto 12:07.

**Se ve.** La misma separación de 6:27, ahora con una cápsula y una cuadrícula que muestra el doblez. Se repite en 11:42, 12:07, 16:10 y 18:15.

- **Contenido:** la cuadrícula recta, con un velo claro que sube desde abajo. Ese velo está en el contenido, no en el cristal.
- **Sombra:** se ve sobre el contenido, debajo de la cápsula. Es ancha y muy suave.
- **Lente:** las líneas verticales siguen casi rectas en el centro y se curvan cerca de los extremos. Las horizontales se vuelven óvalos completos arriba y abajo: cada una aparece dos veces, porque la orilla vuelve a mostrar lo que hay más adentro.
- **Tinte:** una cápsula blanca plana.
- **Brillo:** dos tramos de línea, uno arriba a la izquierda y otro abajo a la derecha. Se apagan entre ellos.
- **Símbolos:** delante de todo.

**Por qué importa.** Confirma con otra forma lo de 6:27 y añade la sombra, que en la primera toma no se veía. El orden completo está en la guía de capas.

## 11:47 La sombra mira lo que hay detrás

> **Imagen de terceros no incluida.** Sombra sobre liso y sobre texto. WWDC25, sesión 219, minuto 11:47.

**Medido** debajo de una cápsula de 160 a 170 px, con el fondo en 219:

|                           | Punto más oscuro | Cuánto oscurece |
|---------------------------|------------------|-----------------|
| Fondo liso, 11:47 y 12:03 | 212              | 3 %             |
| Con texto detrás, 11:53   | 192              | 12 %            |

El informe anterior midió 4 y 20 % en otros momentos de la misma escena. La diferencia viene de cuánto texto hay debajo en cada cuadro. Lo firme es la relación: con texto, la sombra es entre 4 y 5 veces más fuerte.

El interior también cambia: 235 sobre liso y 200 donde pasa una letra desenfocada **\[M\]**.

## 12:05 El toque ilumina también a los vecinos

> **Imagen de terceros no incluida.** Botón sobre una foto en dos momentos. WWDC25, sesión 219, minuto 12:14.

**Dice Apple **\[A 12:05–12:22\]**:** la luz nace bajo el dedo, recorre la pieza y llega al cristal cercano. En esta pasada no capté un cuadro con dos piezas iluminadas a la vez. La respuesta de una sola pieza está medida en 3:39 y en el informe, sección 4.

## 12:36 Ventana sin foco

Los botones pierden contraste y el cristal se retira. Está medido en el informe: el icono pasa a 184 sobre 228.

## 13:04 Qué debe ser de cristal y qué no

> **Imagen de terceros no incluida.** Lista de cristal, lista en el contenido y cristal sobre cristal. WWDC25, sesión 219, minuto 13:16.

**Dice Apple:**

- El cristal es para la capa de navegación que flota sobre el contenido **\[A 13:04\]**.
- Una lista se queda en el contenido. Si se vuelve cristal, compite con los controles **\[A 13:13\]**.
- Nunca cristal sobre cristal **\[A 13:24\]**. Encima del cristal van rellenos, transparencia y texto con color adaptado, como una capa fina **\[A 13:34\]**.

**En Scout.** El panel de resultados es la navegación, así que puede ser cristal. Las filas, la selección y los botones de dentro no deben tener lente propia en reposo. Una lente temporal al tocar, como en 4:10, sí es válida.

## 13:48 Las dos variantes

> **Imagen de terceros no incluida.** Regular en cuatro fondos, Clear sobre video y la capa que atenúa. WWDC25, sesión 219, minuto 14:11.

|                    | Regular                      | Clear                           |
|--------------------|------------------------------|---------------------------------|
| Se adapta al fondo | sí                           | no                              |
| Uso                | cualquier tamaño y contenido | solo sobre fotos o video        |
| Necesita           | nada                         | una capa que oscurezca el fondo |

- Clear pide tres condiciones a la vez: contenido visual rico, que oscurecerlo no lo dañe, y símbolos gruesos y brillantes encima **\[A 14:46–15:08\]**.
- No se mezclan en la misma pantalla **\[A 13:48\]**.
- En 14:32 se ve la capa que atenúa, separada: es una lámina oscura pareja entre el video y los controles.
- En piezas pequeñas basta con atenuar justo debajo de ellas **\[A 14:37\]**.

**En Scout.** El fondo es el escritorio, y puede ser cualquier cosa. Regular es la única opción segura para la barra y el panel.

## 15:14 Lo pequeño voltea, lo grande se adapta

> **Imagen de terceros no incluida.** Pieza pequeña y panel cruzando de claro a negro. WWDC25, sesión 219, minuto 15:14.

**Medido.**

| Pieza             | Fondo claro (213) | A medio cambio | Fondo negro (0 a 3) |
|-------------------|-------------------|----------------|---------------------|
| Cápsula de 103 px | 230, borde 246    | 201, borde 218 | 22, borde 34        |
| Panel de 430 px   | 230               | mitad y mitad  | 121                 |

- Sobre negro puro, la cápsula pequeña **no es transparente**: suma 22 de luz. El informe anterior la daba como «sin tinte» porque midió sobre un fondo menos oscuro. Corrige ese dato con este.
- El panel conserva las dos zonas a la vez: claro arriba y gris 121 abajo. No voltea; cada parte responde a lo que tiene detrás.
- El informe midió 137 y 58 en otros momentos del mismo panel. Con este son tres lecturas distintas, así que el panel también se ajusta con el tiempo y no solo con el fondo.
- Dentro del panel, el corte del fondo se difumina en 17 px del 10 al 90 %: sigma de unos 6.6 px, el 1.5 % del alto **\[M\]**.
- En la cápsula, el borde va siempre entre 12 y 17 puntos por encima del interior, en claro y en negro **\[M\]**.

## 15:57 Color sobre el cristal

> **Imagen de terceros no incluida.** Seis ejemplos de tinte de color. WWDC25, sesión 219, minuto 16:15.

**Se ve en 16:15.** El color entra en la capa de tinte. La lente, el borde y los símbolos siguen siendo capas aparte, y la sombra se vuelve rosa.

**Medido.** El mismo color cambia de brillo según lo que hay detrás:

| Botón        | Sobre lo claro              | Sobre lo oscuro               |
|--------------|-----------------------------|-------------------------------|
| Azul «Reply» | 18, 126, 245                | 18, 103, 205 sobre las letras |
| Verde «Buy»  | 51, 151, 19 sobre rojo vivo | 39, 114, 19 sobre negro       |
| Rojo         | 245, 27, 52                 | 173, 0, 13                    |

- El tono casi no se mueve; cambia la luz. Entre lo más claro y lo más oscuro hay de un 16 a un 30 % menos **\[M\]**.
- El texto no es blanco puro: sobre verde es 229, 254, 199. Toma un poco del color **\[M\]**.
- El relleno plano de 17:05 vale lo mismo en toda la pieza (224, 16, 201). Por eso parece pegado encima **\[M\]**.
- El azul de «Accept» y «Plant Seed» deja un halo azul en el cristal de alrededor: 171, 193, 213 donde el gris vecino ronda 200 **\[M\]**.

**Dice Apple **\[A 16:08–17:49\]**:** se genera una gama de tonos a partir del color elegido y se asigna según el brillo de lo que hay detrás. El color se reserva para la acción principal; si todo tiene color, nada destaca.

## 17:41 Cómo entra un botón de color

> **Imagen de terceros no incluida.** El botón rojo aparece y se ensancha. WWDC25, sesión 219, minuto 17:41.

**Se ve.** Primero hay una cápsula rosa pálida sin texto. En 0.24 s ya es roja y el texto se lee borroso. Luego se ensancha y el texto se enfoca.

**Medido:** 310 px, 302 px y, en reposo, 440 px de ancho. En los dos primeros cuadros, el borde superior tiene un bulto a la derecha: la forma aún está unida a otra pieza.

## 17:50 En reposo, sin cruces

En 17:56, el botón «Bag» cruza el límite entre blanco y amarillo, y Apple marca la zona con un contorno. En 18:02, con el fondo parejo, se ve limpio. La regla es que, en reposo, el cristal no quede partido por un corte del contenido **\[A 17:50–18:05\]**.

**En Scout** no se controla el escritorio. Lo que sí se puede es que el panel de resultados no quede a medias sobre la barra en ningún estado de reposo.

## 18:06 Accesibilidad

> **Imagen de terceros no incluida.** Capas normales, contraste alto y los tres modos. WWDC25, sesión 219, minuto 18:15.

**Se ve.** Las capas separadas muestran qué cambia en cada modo:

| Modo                       | Lente                        | Tinte                                      | Borde                         |
|----------------------------|------------------------------|--------------------------------------------|-------------------------------|
| Normal, 18:15              | visible, dobla la cuadrícula | translúcido                                | dos tramos de luz             |
| Contraste alto, 18:21      | **desaparece**               | blanco casi opaco                          | línea negra completa y pareja |
| Menos transparencia, 18:28 | no se distingue              | rosa parejo, toma el color medio del fondo | línea clara fina              |

**El informe no lo decía.** En contraste alto no se suma un borde al cristal: se quita la lente y se cambia el brillo por una línea negra.

**Menos movimiento **\[A 18:22\]**:** baja la intensidad de algunos efectos y quita la elasticidad. El video lo dice, pero no lo muestra. En la guía 15 lo que propongo para ese modo es estimación.

## Lo que este video no permite saber

- Las fórmulas internas de Apple. La curva del lente y las mezclas son ajustes míos sobre la imagen.
- Los resortes exactos. Solo hay posiciones cada 50 a 200 ms.
- Cuánto exageran las animaciones de presentación. Donde existe una toma de interfaz real, usa esa.
- El modo de menos movimiento y la luz pasando de una pieza a otra, que se mencionan pero no quedaron medidos.
