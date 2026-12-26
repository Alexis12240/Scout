# Toque y controles

El cristal cede donde lo presionas: se ilumina desde ese punto, crece un poco y vuelve. La luz se derrama a lo que tiene al lado.

## Lo que hay que lograr

- La luz nace bajo el dedo y se extiende por la pieza **\[A 3:39\]**.
- También alcanza a las piezas vecinas **\[A 12:05\]**. No capté un cuadro donde se vea, así que la fuerza de abajo es estimación.
- Un botón pequeño crece 30 % a los 190 ms, baja a −8 % a los 395 y se detiene a los 520 **\[M, informe\]**.
- Un botón ancho crece 20 % y se queda en 11 mientras lo mantienes **\[M, informe\]**.
- La perilla de un interruptor se levanta, crece hasta 1.5 veces y se vuelve cristal **\[M 4:10\]**.

> **Imagen de terceros no incluida.** La luz se extiende desde el toque. WWDC25, sesión 219, minuto 3:40.

## Con ratón es más suave

Esas medidas son de un dedo. La guía de Apple dice que el cristal responde con más énfasis al toque directo y **más contenido con un trackpad** ([guía de movimiento de Apple](https://developer.apple.com/design/human-interface-guidelines/motion.md)). Scout se usa con ratón y teclado, así que el 5 % que ya tiene es más correcto que un 30 %.

## Cómo está en Scout

- **Botones,** `LiquidPress`: crecen 5 % o 2 %, máximo 3 px por lado. Luz radial de 1.6 veces el alto. 120 ms al bajar y 320 al soltar, con un pequeño rebote **\[C\]**.
- **Interruptor y deslizador,** `LiquidThumb`: se levantan, crecen hasta 1.58 o 1.42 veces, se estiran con la velocidad y doblan lo de abajo **\[C\]**. **Coincide con Apple. No lo cambies.**
- **Segmentos,** `LiquidSegments`: el mismo enfoque.

Falta que la luz salga del botón y que la sombra responda.

## La luz del toque

Un punto de luz por isla, dibujado por el sombreador dentro del cristal:

``` hlsl
float d2 = dot(p - touch.xy, p - touch.xy);
float glow = touch.z * exp(-d2 / (2 * r * r));     // r = 0.75 * alto
c = 1 - (1 - c) * (1 - glow);
```

|                        | Claro | Oscuro |
|------------------------|-------|--------|
| `touch.z` al presionar | 0.30  | 0.16   |
| Al pasar por encima    | 0.06  | 0.04   |

- **Entra** en 86 ms, con el resorte de respuesta. **Sale** en 300 ms.
- El centro sigue al puntero mientras está presionado, con 60 ms de retraso suave.
- **Vecinos.** Las otras islas reciben el mismo punto en sus coordenadas, al 35 % **\[E\]**. Como la caída es por distancia, solo se nota en lo que está cerca. Con islas a 8 px, la barra ilumina un poco el borde del reproductor.
- **Borde.** La línea de luz sube 1.5 veces en los 40 px más cercanos al puntero.
- **Sombra.** Bajo el puntero, 40 % menos **\[E\]**.

La luz actual de cada botón (`PressGlow`) se queda para botones fuera de las islas, como en Ajustes.

## Botones

``` csharp
double grow = Math.Min(height <= 48 ? 0.05 : 0.02, 6.0 / size);   // lo de hoy
```

- Baja con el resorte de respuesta, sube con el de forma y rebote 0.2.
- **El clic no espera.** La acción sale al soltar, sin esperar a la animación.
- **Cancelar.** Si el puntero se aleja más de 10 px, el botón vuelve a su sitio y no actúa. Si regresa sin soltar, se vuelve a presionar.
- **Zona de clic** de 32 px como mínimo, aunque el icono sea de 20.
- Encima, solo luz y borde, sin crecer. Un botón que crece al pasar parece inquieto.

## Campo de búsqueda

La barra es una pieza grande y se hace clic en ella para escribir. No debe crecer. Al presionar, solo la luz. Al recibir foco, el borde sube 15 % en 140 ms.

## Tirar más allá del límite

Para listas y deslizadores:

``` csharp
double Rubber(double x, double size, double c = 0.55) => (1 - 1 / (x * c / size + 1)) * size;
```

- `x` es lo que se pasó y `size` el alto de la vista. A 100 px en un panel de 420, cede 49.
- **Con la rueda del ratón, no.** En Windows la lista se detiene en seco y es lo que se espera. Con trackpad, un tope de 12 px y regreso sin rebote en 250 ms.
- En un deslizador, el riel se estira hasta 6 px y se adelgaza un 10 %.

## Casos difíciles

- **Clic muy corto.** La luz llega a su pico antes de irse. Ya se hace.
- **Teclado.** Enter o Espacio iluminan desde el centro. Sin punto de luz no parece que haya pasado nada.
- **Botón que desaparece al presionarlo.** Guarda la luz en la isla, no en el botón. Es otra ventaja de dibujarla ahí.
- **Doble clic.** No reinicies la escala: el segundo toque parte del valor actual.

## Orden para implementarlo

1.  Punto de luz en el sombreador de las islas.
2.  Luz a los vecinos.
3.  Cambio de `LiquidPress` a la tabla de movimiento.
4.  Cancelar a los 10 px.
5.  Trackpad y deslizador.

## Cómo comprobarlo

- Graba el clic: el primer cambio visible llega en 1 o 2 cuadros.
- Presiona el borde inferior de la barra: el borde superior del reproductor se aclara entre 5 y 12 niveles.
- Con el puntero en movimiento, el centro de la luz queda a menos de 12 px.
- Diez clics por segundo: ninguna acción se pierde ni se repite.
