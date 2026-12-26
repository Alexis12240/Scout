# Lente

La lente dobla el fondo en la orilla y lo deja quieto en el centro. Es lo que separa a este cristal de un simple desenfoque.

> **Ajustada para la meta de 2026.** La curva es la misma: la volví a medir en tus capturas y coincide. Cambian tres valores: la barra usa la fuerza completa, el tope del alto óptico baja a 84 y el desenfoque depende de si hay texto escrito. La compresión de luces ya no hace falta.

## Lo que hay que lograr

- El centro no se mueve. A partir de 0.29·H desde la orilla, el desplazamiento es cero **\[M 2:30\]**.
- En la orilla, la imagen que se ve viene de casi media altura más adentro: 0.48·H **\[M 2:30\]** y 0.64·H en un control real **\[M 6:58\]**.
- El detalle fino se pierde en el centro y se conserva en la orilla **\[M 11:53\]**.
- Los colores se separan solo un poco, y solo cerca del extremo de un arco de luz **\[M 0:46\]**.

`H` es el alto de la isla.

## Cómo está en Scout

`Glass/LiquidGlassEffect.cs`, sombreador `ps_3_0` precompilado en `LiquidGlass.ps` **\[C\]**:

- Bisel de ancho `max(1, min(h·0.36, w·0.056))`. En la barra son 26.6 px; en el panel, 39.2.
- Perfil quíntico `k = t³(10 − 15t + 6t²)`, pendiente `k · 0.72 · power · 1.17`, y refracción de Snell con índice 1.5.
- Desplazamiento máximo de `bisel · 0.85 · 1.17` por la tangente: 6.3 px en la barra a intensidad 90.
- Desenfoque de 4 muestras a 1.35 px, mezclado al 14 %.
- Compresión de luces: resta hasta un 26 % a lo más claro para proteger el texto.

![Curva de Apple y curva de Scout](img/c03-curva-de-la-lente.png)

*Curva de Apple y curva de Scout*

**La diferencia está en la forma de la curva.** La de Scout es plana cerca de la orilla, porque el perfil quíntico tiene pendiente cero en los dos extremos. La de Apple crece cada vez más rápido hasta el filo. Subir la intensidad no lo arregla: a 100 el máximo pasa de 6.3 a 6.9 px.

| Distancia a la orilla (px) | 1   | 2   | 4   | 6   | 8   | 10  | 15  |
|----------------------------|-----|-----|-----|-----|-----|-----|-----|
| Apple a 74 de alto         | 31  | 26  | 18  | 13  | 9   | 6   | 2   |
| Scout                      | 6.3 | 6.3 | 6.2 | 5.9 | 5.4 | 4.7 | 2.5 |

## La fórmula

``` hlsl
// dep: distancia hacia dentro desde la orilla, px. n: normal hacia fuera. H: alto óptico
float q = saturate(1.0 - dep / (0.305 * H));
float offset = 0.495 * H * lens * pow(q, 3.4);
float2 at = p - n * offset;
```

Sigue la medida con un error máximo de 0.016·H, menos de 1.2 px en la barra.

Si el coste importa, `q·q·q` en lugar de `pow` con `0.490` y `0.280` sube el error a 0.019·H y quita la potencia.

**`lens` es la fuerza, de 0 a 1.** Es lo que se anima al aparecer. Conéctala al ajuste `LiquidGlassIntensity` con `lens = min(1, intensidad / 90)`: 1 con el valor de fábrica.

![La misma isla con fuerza 0, 0.5 y 1](img/c04-fuerza-de-la-lente.jpg)

*La misma isla con fuerza 0, 0.5 y 1*

**Fuerza 1 en las tres superficies** **\[M, tus capturas\]**. La primera versión pedía 0.6 en la barra porque las letras repetidas de la orilla competían con el texto. Con el negro detrás del texto, esas letras solo se ven en la franja de abajo, donde no molestan. Si con un documento detrás todavía distraen, sube el desenfoque a 2 px antes que bajar la fuerza.

## Alto óptico: un tope para el panel

``` csharp
double opticalHeight = Math.Min(height, 84.0); // DIP
```

Sin tope, un panel de 420 movería 208 px en la orilla. Con 84, mueve 42 y la franja doblada mide 26. La imagen usa 96, el tope de la primera versión.

![Panel con tope y Scout hoy](img/c05-panel-con-tope.jpg)

*Panel con tope y Scout hoy*

Cambia el tope con suavidad mientras el panel crece. Si salta, se ve un tirón en la orilla.

## La normal

Usa la distancia con signo del rectángulo redondeado, la misma que ya recorta la isla:

``` hlsl
float sdRoundRect(float2 p, float2 hs, float r) {
    float2 q = abs(p) - hs + r;
    return length(max(q, 0)) + min(max(q.x, q.y), 0) - r;
}
float2 sdNormal(float2 p, float2 hs, float r) {
    float2 q = abs(p) - hs + r;
    float2 n = (q.x > 0 && q.y > 0) ? normalize(q) : (q.x > q.y ? float2(1, 0) : float2(0, 1));
    return n * sign(p);
}
```

- Scout calcula hoy la normal con una superelipse de exponente 4. Con esa, la esquina gira más despacio y no coincide con el recorte circular. Con la curva nueva esa diferencia sí se vería.
- **La diagonal.** Donde `q.x = q.y` la normal salta de horizontal a vertical. Con radio 19 y franja de 23 px, el salto cae dentro de la franja, cerca de donde el desplazamiento ya es casi cero. Si se nota una línea a 45°, mezcla las dos normales en 2 px o usa una franja no mayor que el radio en las esquinas.

En `LiquidFusion` la normal sale de la diferencia del campo unido. Ahí no hace falta cambiarla: solo la fórmula del desplazamiento.

## Desenfoque

| Superficie                 | Sigma  | Prueba                                         |
|----------------------------|--------|------------------------------------------------|
| Barra vacía                | 0.6 px | **\[M\]** 1.6 px a triple escala en tu captura |
| Barra con texto            | 2 px   | **\[M\]** 6.2 px a triple escala               |
| Panel y ventana de widgets | 4 px   | **\[M\]** 11 a 12 px a triple escala           |

- El paso de 0.6 a 2 dura 180 ms y solo ocurre al escribir la primera letra o borrar la última.
- **Dos desenfoques mezclados.** En 2026 Apple baja el contraste de lo de atrás sin borrar sus bordes **\[M, 102, 22:45\]**. Si el panel se siente turbio, mezcla mitad de sigma 2 y mitad de sigma 8 en vez de un solo 4 **\[E\]**.
- Cuatro muestras no alcanzan para sigma 4: dejan ver copias. Usa 12 en disco o una copia del fondo a mitad de tamaño ya desenfocada, que además ayuda a la guía de adaptación.

## Dispersión

``` hlsl
float disp = 1.1 * q * q * (0.25 + 0.75 * pow(abs(dot(n, lightDirRotado)), 6));
// rojo en at + n*disp, verde en at, azul en at - n*disp
```

Hoy Scout la aplica pareja en todo el contorno, con tope de 1.1 px. Concentrarla en un punto, cerca del final del arco, la vuelve un detalle y no un borde de colores **\[M 0:46\]**. Con texto detrás, la versión pareja tiñe cada letra de la orilla.

## Compresión de luces

La línea `rgb *= 1.0 - saturate(luma - 0.58) * 0.62` oscurece el fondo claro antes del tinte. Con el degradado de la meta sobra: el negro ya protege el texto, y abajo queremos ver el fondo tal cual. **Quítala.** `GlassContrast.ThroughLens` repite esa cuenta, así que tienen que cambiar juntas.

## Casos difíciles

- **Borde de la pantalla.** El doblez va hacia dentro, así que no necesita leer fuera de la isla. El margen de captura solo lo usa el arrastre.
- **Isla que crece.** El alto óptico se calcula con el alto actual, no con el final.
- **Isla más baja que 40 px.** La franja ocupa casi todo. Limita `lens` a 0.5 por debajo de 40 de alto.
- **Potencia menor que 15.** Scout ya cambia a `BlurEffect` sin sombreador. Se queda igual.
- **Escala de Windows distinta de 100 %.** `dep`, `H` y sigma tienen que estar en píxeles físicos. Está sin probar en el proyecto.

## Orden para implementarlo

1.  Cambia solo el desplazamiento por la fórmula nueva con `lens = 1`. Recompila `LiquidGlass.ps`; la prueba M-02 compara el binario con el texto.
2.  Añade el alto óptico como constante.
3.  Quita la compresión de luces, junto con `ThroughLens`.
4.  Dispersión concentrada.
5.  Desenfoque por superficie, al final, porque es lo que más muestras gasta.
6.  Copia la misma fórmula a `LiquidFusion`.

## Cómo comprobarlo

- **Centro quieto.** Con una cuadrícula detrás, las líneas a más de 0.3·H de la orilla no se mueven: diferencia de 0 px.
- **Orilla.** Fondo blanco arriba y negro abajo, con el corte al 42 % de la altura. En el panel aparece una línea oscura en el borde superior: es lo de abajo, doblado. En la barra no se ve, porque arriba es negro.
- **Curva.** Con una rampa de grises detrás, el tono en cada punto dice de dónde vino la muestra. Compara con la tabla; tolerancia de 1.5 px.
- **Letras.** Sobre un documento, el texto propio de la barra sigue a 4.5:1.
