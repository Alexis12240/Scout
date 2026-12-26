# Capas

Esta guía dice en qué orden va cada capa del cristal, qué aporta, cómo se mezcla y cuándo cambia. Es la primera que conviene leer: las demás detallan una capa cada una.

> **Corregida para la meta de 2026.** El orden de las capas sigue igual. Cambian dos: el tinte ya no es plano en la barra ni en la ventana de widgets, y la orilla tiene una línea oscura además de la luz. Las dos imágenes de esta guía son de la primera versión, con el cristal de 2025; la de la [meta](19-meta.md) es la que hay que perseguir.

![Una isla construida capa por capa](img/c01-capas-que-se-suman.jpg)

*Una isla construida capa por capa*

La imagen está calculada con las fórmulas de esta guía, con una isla de 190 × 74 y radio 19. No es una captura de Scout ni de Apple.

## El orden, de atrás hacia delante

| \#  | Capa             | Qué aporta                  | Cómo se mezcla                                    | Prueba                       |
|-----|------------------|-----------------------------|---------------------------------------------------|------------------------------|
| 0   | Contenido        | El escritorio, sin tocar    |                                                   | **\[M 6:27\]**               |
| 1   | Sombra           | Separa la isla del fondo    | oscurece lo que hay fuera de la isla              | **\[M 12:07\]**              |
| 2   | Lente            | Dobla el fondo en la orilla | **sustituye** al fondo, es opaca                  | **\[M 6:27\]**               |
| 3   | Desenfoque       | Quita detalle en el centro  | dentro de la capa 2                               | **\[M 15:32\]**              |
| 4   | Tinte            | Da legibilidad              | multiplica: `c·T` en negro, o `c·(1−a) + gris·a`  | **\[M, tus capturas\]**      |
| 5   | Resplandor       | Respuesta al toque          | aclara: `1 − (1−c)·(1−k)`                         | **\[M 3:46\]**               |
| 6   | Orilla           | Dibuja el contorno          | primero oscurece, luego aclara: `1 − (1−c)·(1−k)` | **\[M 6:32; A 102, 22:50\]** |
| 7   | Contenido propio | Texto, iconos y filas       | normal, siempre nítido en reposo                  | **\[M 6:27\]**               |

La posición del resplandor entre el tinte y el brillo es deducción mía **\[E\]**: en 3:46 el borde sigue viéndose por encima de la luz, y el icono queda borroso dentro de ella.

## Las cuatro reglas que hacen que se vea a cristal

1.  **La lente sustituye, no se suma.** Donde hay isla no queda nada del fondo original. Si se transparenta, aparece doble imagen en la orilla.
2.  **El tinte sigue al texto.** Negro completo donde se lee, casi nada donde no, parejo si el texto llena la pieza **\[M, tus capturas\]**. En 2025 era un disco plano **\[M 6:27\]**; ahora eso queda para piezas pequeñas.
3.  **El brillo no llena.** Dentro del anillo, el fondo vale lo mismo que fuera, con diferencia de 0 a 3 niveles **\[M\]**. Todo lo que aclare el interior pertenece al resplandor.
4.  **El brillo toma el color de lo que tiene debajo.** Sobre amarillo se ve amarillo, no blanco **\[M 6:32\]**. Por eso la mezcla aclara el color existente en vez de pintar blanco encima.

## Cómo está hoy en Scout

Orden real de la barra en `MainWindow.xaml` **\[C\]**:

| Orden | Elemento                                   | Equivale a                          | Diferencia con Apple                                                         |
|-------|--------------------------------------------|-------------------------------------|------------------------------------------------------------------------------|
| 1     | `BarShadow` (`ContactShadow`)              | sombra                              | 2 px hacia abajo y 8 de alcance; no toma color                               |
| 2     | `LiquidBackdropLens` + `LiquidGlassEffect` | lente y un desenfoque de 4 muestras | mueve la orilla 6 px donde Apple movería 30                                  |
| 3     | `BarTint`                                  | tinte                               | es un **degradado** vertical, de 89 a 42 % en oscuro y de 87 a 73 % en claro |
| 4     | `LiquidReliefLayer`                        | borde                               | mapa de píxeles fijo, pinta blanco encima                                    |
| 5     | `LiquidPolishLayer`                        | no existe en Apple                  | franja clara arriba y oscura al 85 % de la altura                            |
| 6     | `LiquidShineLayer`                         | brillo del ratón                    | óvalo tenue en el borde inferior                                             |
| 7     | `Surface`                                  | contenido                           | igual                                                                        |

Los porcentajes de tinte son los del ajuste de fábrica (60) antes de la adaptación. La rama adaptable baja hasta un 22 % de ese valor sobre fondos lisos **\[C\]**.

El orden ya es correcto. Lo que cambia el aspecto son cuatro cosas: un degradado con más extremo, un panel parejo, quitar la franja de `LiquidPolishLayer` y más fuerza de la lente en la orilla.

![Scout calculado con su código actual, a la izquierda; con esta pila, a la derecha](img/c02-hoy-y-propuesta.jpg)

*Scout calculado con su código actual, a la izquierda; con esta pila, a la derecha*

Las dos columnas están calculadas, no capturadas. La izquierda aplica el sombreador, los tintes, el pulido y el borde del código a intensidad 90 y relieve 72. Sirve para comparar formas y tonos, no para juzgar un píxel suelto.

## Cómo debería quedar

Dos caminos. Recomiendo el primero.

**A. Una sola pasada.** Lente, desenfoque, tinte, resplandor y brillo en el mismo sombreador. La sombra sigue aparte, porque vive fuera de la isla.

- La transición de forma ya funciona así: `LiquidFusion.ps` dibuja las tres islas con su sombra y su borde en una pasada. Si el reposo usa las mismas fórmulas, desaparece el salto de aspecto entre reposo y movimiento, que hoy se tapa con un cruce de 0.05 y 0.12 s.
- El brillo puede leer el color de debajo, cosa que una capa de WPF encima no puede.

**B. Capas de WPF como hoy.** Cambia las paradas del tinte por las de la [meta](19-meta.md), apaga `LiquidPolishLayer` y deja el relieve. Es rápido y ya da la mayor parte del parecido, pero los lados no se aclaran y el brillo sigue pintando blanco. **Empieza por aquí.**

Orden dentro del sombreador:

``` hlsl
// entradas: p (px desde el centro), halfSize, corner, H = alto óptico
float  d   = sdRoundRect(p, halfSize, corner);   // < 0 dentro
float2 n   = sdNormal(p, halfSize, corner);      // hacia fuera
float  dep = max(-d, 0.0);
float  cov = saturate(0.5 - d);

// 2 y 3. lente + desenfoque: sustituye al fondo
float  q   = saturate(1.0 - dep / (0.305 * H));
float2 at  = p - n * (0.495 * H * lens * pow(q, 3.4));
float3 c   = lerp(Sharp(at), Blurred(at), saturate(dep / (0.12 * H)));

// 4. tinte: T viene de la guía de la meta
c = degradado ? c * T : lerp(c, gris, 0.74);

// 5. resplandor del toque
c = 1.0 - (1.0 - c) * (1.0 - glow);

// 6. orilla: línea oscura y luz, tal como están en la guía de borde
c *= 1.0 - 0.8 * osc;
c = 1.0 - (1.0 - c) * (1.0 - luz);

return float4(c * cov, cov);                     // premultiplicado, como hoy
```

Este código es la traducción de mi cálculo de referencia. No está compilado como `ps_3_0` ni probado en Scout. Usa `d` en píxeles físicos.

## Valores de partida

| Valor             | Cantidad                                                   | De dónde sale                               |
|-------------------|------------------------------------------------------------|---------------------------------------------|
| Tinte de la barra | negro, 100 a 22 %                                          | **\[M, tus capturas\]**                     |
| Tinte del panel   | gris 24 al 74 %                                            | **\[M\]** más un ajuste de contraste propio |
| Línea oscura      | 0.80 a los lados, 0 arriba y abajo                         | **\[M, tus capturas\]**                     |
| Luz de la orilla  | 0.62 abajo, 0.16 a los lados, 0.30 arriba solo en el panel | **\[M, tus capturas\]**                     |
| Desenfoque        | 0.6 px la barra vacía, 2 con texto, 4 el panel             | **\[M, tus capturas\]**                     |

**El tinte del panel es base, no final.** `GlassContrast` lo sube si el texto no llega a 4.5:1, y eso no se toca.

## Qué cambia con cada cosa

| Capa       | Más tamaño                       | Fondo con texto                  | Fondo oscuro                       | Al tocar                           | Sin foco  |
|------------|----------------------------------|----------------------------------|------------------------------------|------------------------------------|-----------|
| Sombra     | más ancha y honda                | de 4 a 5 veces más fuerte        | casi no se ve                      | recibe luz                         | más débil |
| Lente      | más gruesa, con tope             | igual                            | igual                              | la orilla se ensancha con la pieza | igual     |
| Desenfoque | crece                            | crece un poco                    | igual                              | igual                              | igual     |
| Tinte      | crece la zona negra, no la clara | el panel sube si falta contraste | igual                              | igual                              | sube      |
| Resplandor | no aplica                        | no aplica                        | más visible                        | nace bajo el puntero               | apagado   |
| Brillo     | mismo grosor en px               | igual                            | baja a un 40 %                     | sube                               | baja      |
| Símbolo    | igual                            | igual                            | cambia de color en piezas pequeñas | pierde nitidez un instante         | más gris  |

**Tope de la lente **\[M\]**.** En un panel de 420 de alto, 0.495·H daría 208 px y rompería el fondo entero. Usa como alto óptico `H = min(alto, 84)`. En tus capturas la barra dobla como una pieza de 87 y el panel como una de 78, aunque mida 482.

## Cómo se relaciona con el contenido de atrás

- **Junto a la orilla** el cristal enseña lo que está hacia el centro de la isla. Nunca necesita leer fuera de su propio rectángulo, porque el doblez va hacia dentro.
- **La sombra** sí mira fuera. Por eso el velo que la acompaña debe ir detrás de la isla y recortado, para no oscurecer el interior.
- **El color vecino** entra por el lado y cae a la mitad en un 14 % del ancho **\[M 8:15\]**. Es una capa opcional entre el tinte y el resplandor. Está en la guía de sombra.
- **El escritorio no se puede atenuar** como hace Apple con su propio contenido. En Scout solo hay tinte y sombra para defender la legibilidad.

## Casos difíciles

- **Islas que se tocan.** Las sombras no se suman: calcula una sola con la unión de las formas, como ya hace `LiquidFusion`.
- **Botones dentro de una isla.** No llevan lente, sombra ni borde propios. Solo un relleno plano: en Apple, la selección es un gris parejo **\[M 8:46\]**.
- **Cambio de tema.** Las islas no cambian: son oscuras siempre. Cambian los diálogos y los ajustes, con todo a la vez.
- **Capturas de pantalla y sesión remota.** Sin fondo que leer, salta a la versión esmerilada que ya existe (`CreateFrost`), que no usa lente.
- **Esquina de radio pequeño.** Con radio 19 y alto 74 los lados son rectos. La luz se queda casi pareja a lo largo de cada lado y cambia en las esquinas. Es correcto; no fuerces un degradado.

## Orden para implementarlo

1.  Las paradas nuevas de la barra y el gris del panel, sin quitar la adaptación. Compara con la imagen de la meta.
2.  `LiquidPolishLayer` a cero. Mira si se echa de menos; si no, quítala.
3.  Lente nueva (guía de lente).
4.  Brillo dentro del sombreador (guía de borde) y apagar `LiquidReliefLayer`.
5.  Pasar las mismas fórmulas a `LiquidFusion` y comprobar que no se nota el cambio entre las dos.
6.  Sombra según el fondo (guía de sombra).

Cada paso se puede ver y revertir por separado.

## Cómo comprobarlo

- **Capas sueltas.** Añade un modo de prueba que apague cada capa. Apagar el brillo no debe cambiar el centro en más de 3 niveles.
- **Tinte.** Sobre un gris liso de 128, el panel a más de 12 px de la orilla varía menos de 2 niveles de arriba abajo. La barra va de 0 arriba a unos 100 abajo.
- **Doble imagen.** Sobre texto, ninguna letra debe verse a la vez recta y doblada en el mismo punto.
- **Reposo contra movimiento.** Congela el primer y el último cuadro de una transición y resta las dos imágenes. Diferencia máxima: 4 niveles.
- **Legibilidad.** Texto a 4.5:1 en los cuatro fondos de la imagen: corte, texto, color y negro.
