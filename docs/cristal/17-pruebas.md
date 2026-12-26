# Comprobación

Cómo saber si una pieza quedó bien sin depender del gusto. Cada guía tiene sus pruebas; aquí está el conjunto común y el orden.

## Los siete fondos

Úsalos siempre en el mismo orden, a pantalla completa detrás de Scout:

| \#  | Fondo                            | Qué revela                               |
|-----|----------------------------------|------------------------------------------|
| 1   | Blanco 255                       | borde que no se ve, sombra de más        |
| 2   | Negro 0                          | borde falso, interior que parece agujero |
| 3   | Gris 128                         | arcos de luz, manchas del tinte          |
| 4   | Cuadrícula de 20 px              | curva de la lente, centro que se mueve   |
| 5   | Documento con texto              | legibilidad y sombra                     |
| 6   | Foto con mucho color             | color del borde y del tinte              |
| 7   | Corte blanco y negro en diagonal | adaptación, percentiles                  |

El tercero y el cuarto se pueden hacer con dos imágenes PNG y el visor de fotos.

## Las posiciones

- Barra sola.
- Barra y reproductor.
- Barra y panel con 2 resultados, y con 12.
- Todo a la vez, con el panel de acciones abierto.
- La fusión congelada al 40 y al 60 %.

Siete fondos por cinco posiciones: 35 capturas. Las islas son iguales con Windows en claro y en oscuro, así que el tema solo se prueba en ajustes, diálogos y bandeja.

**Cuidado con cómo las sacas.** Scout se excluye de las capturas normales para no verse a sí mismo, y su función `SaveGlassSnapshot` dibuja con `RenderTargetBitmap`, que en WPF trabaja por software y no admite sombreadores `ps_3_0`. Es probable que la lente no salga ahí. Compruébalo con una captura antes de confiar en el resto; si falta, graba la pantalla con una cámara de captura o quita la exclusión solo para la prueba.

## Medidas y límites

| Pieza             | Medida                                          | Pasa si             |
|-------------------|-------------------------------------------------|---------------------|
| Lente             | movimiento de la cuadrícula en el centro        | 0 px a más de 0.3·H |
| Lente             | movimiento a 4 px de la orilla, barra, fuerza 1 | 18 px ± 2           |
| Borde             | luz de arriba contra la de abajo, en el panel   | la mitad ± 10 %     |
| Borde             | cambio a 12 px hacia dentro                     | 3 niveles o menos   |
| Tinte del panel   | variación de arriba abajo sobre gris            | 2 niveles o menos   |
| Tinte de la barra | centro y orilla de abajo, sobre blanco          | 22 ± 4 y 195 ± 8    |
| Sombra            | texto contra liso                               | 2 veces o más       |
| Color             | botones con relleno de acento por pantalla      | 1 o ninguno         |
| Texto             | contraste en el peor punto                      | 4.5:1               |
| Adaptación        | cambios con un tablero de ajedrez               | uno, al empezar     |
| Relevo            | fusión en reposo contra islas sueltas           | 3 niveles o menos   |
| Apertura          | texto legible                                   | primer cuadro       |
| Interrupción      | salto de posición entre cuadros                 | 2 px o menos        |

`Scout.Material.Checks` y `Scout.Layout.Checks` ya existen en el proyecto. La primera ya compara el sombreador compilado con su texto y revisa el contraste de las paletas; la segunda, el movimiento de las islas. Ahí caben sin pantalla las fórmulas escritas también en C#: la curva de la lente, el perfil del borde, el grosor, el degradado de la barra y los resortes. Lo que depende del sombreador en marcha se mira en capturas.

## Comparar con la referencia

Las imágenes calculadas de estas guías sirven de referencia de forma y tono, no de píxel exacto. Para comparar:

1.  Misma isla: 190 × 74, radio 19.
2.  Mismo fondo, exportado como PNG.
3.  Diferencia media por canal. Hasta 6 niveles está bien; más de 12 es otra fórmula.

## Con los ojos

Los números no ven todo. Cinco preguntas, en 30 segundos:

1.  ¿Se lee antes de notar el cristal?
2.  ¿Hay una sola dirección de luz?
3.  ¿Se ve dónde termina una isla y empieza otra?
4.  ¿Algo se mueve sin que nadie lo toque?
5.  ¿Lo abrirías cien veces hoy sin cansarte?

## El orden

- **Una guía a la vez.** Si cambias lente y tinte juntos, no sabrás cuál arruinó el contraste.
- Guarda las 35 capturas de antes de empezar.
- Después de cada guía, repite solo las de esa pieza, más las cinco del texto.
- Al final de una etapa, las 35 y los tiempos de cuadro.
