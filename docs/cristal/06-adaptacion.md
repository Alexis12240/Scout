# Adaptación al fondo

El cristal mira lo que tiene detrás y se ajusta para que lo de encima se lea. Cambia tres cosas: cuánto tinte, cuánto desenfoque y cuánta sombra.

> **Corregida para la meta de 2026.** Spotlight y Siri ya no voltean entre claro y oscuro: son oscuros siempre. Con la [meta](19-meta.md), voltear deja de hacer falta en Scout y el trabajo se reduce. Lo que sigue sobre voltear queda como referencia, por si algún día quieres islas claras.

## Lo que hay que lograr

- **Más tinte solo cuando hace falta,** y de vuelta a transparente al pasar **\[M 11:53\]**.
- **La barra no se adapta en color.** El negro detrás del texto resuelve cualquier fondo **\[M, tus capturas\]**.
- **El desenfoque sí cambia:** de 0.6 a 2 px al escribir **\[M, tus capturas\]**.
- **En 2025, las piezas pequeñas volteaban.** De contenido oscuro a claro cuando el fondo ronda 45 de 255 **\[M, informe\]**. Una cápsula pasa de 230 sobre claro a 22 sobre negro **\[M 15:14\]**.
- **En 2025, los paneles grandes no volteaban** **\[A 15:16 a 15:35\]**. Sobre negro, un panel claro baja de 230 a 121 y sigue claro **\[M 15:14\]**.
- **Cada pieza decide sola,** según lo que tiene justo detrás **\[E\]**.
- **El cambio dura cerca de medio segundo:** el cristal en 200 ms y el icono en 450 **\[M, informe\]**.

## Cómo está en Scout

Está bien resuelto y no hay que rehacerlo **\[C\]**:

- `LiquidBackdropCapture.SampleBackdrop` lee 24 × 6 puntos por isla cada 48 ms.
- `GlassContrast` saca los percentiles 5 y 95 y mide qué tan ocupado está el fondo.
- `LiquidLegibility` ajusta tinte y sombra por isla: 60 ms para proteger, 300 ms para soltar, zonas muertas de 6 niveles y de 0.12.

Lo que falta:

1.  **El tope de la ventana de widgets.** `T = min(T, 110 / luzFondo95)`, con el percentil 95 que ya calcula `GlassContrast`.
2.  **Color del texto secundario.** Blanco al 72 % sobre las islas. Está en [Tinte](05-tinte.md).
3.  **La actualización no es de 48 ms parejos.** Solo se mira cuando el escritorio cambia o la isla se mueve. Es correcto, pero conviene saberlo al medir.

## El orden de las decisiones

    muestra del fondo
      → suavizado y zona muerta
      → barra:     nada que decidir sobre el tinte
      → panel:     opacidad = max(74 %, la que pide el contraste)
      → ventana de widgets: tope de T según el percentil 95
      → desenfoque: sube a 2 px si hay texto escrito o si el fondo está ocupado
      → sombra = según lo ocupado

## Voltear, solo si algún día hay islas claras

Todo este apartado es del cristal de 2025. Con islas siempre oscuras, sáltatelo.

``` csharp
// luma: media de la muestra ya suavizada, 0 a 255
if (!darkGlass && luma < 55 && Now - lastFlip > 600) Flip(true);
if (darkGlass && luma > 95 && Now - lastFlip > 600) Flip(false);
```

- **55 y 95** dejan 40 niveles en medio para que no vaya y venga. El 45 de Apple cae cerca del límite bajo.
- **600 ms de espera** entre cambios. Con un video detrás, evita el parpadeo.
- Usa la **media** para voltear y los **percentiles** para la opacidad. Con percentiles, un solo icono blanco voltearía la barra.

**Quién manda:**

| Ajuste de tema      | Barra y reproductor    | Panel y menús    |
|---------------------|------------------------|------------------|
| Automático          | voltean según el fondo | siguen a Windows |
| Claro u oscuro fijo | no voltean             | fijos            |

Si el usuario eligió un tema, se respeta. Que «automático» incluya voltear es una decisión de diseño: propongo un interruptor propio, encendido.

**Cómo se anima:**

- Tinte: 200 ms, interpolación de color y opacidad.
- Texto e iconos: 450 ms, mezclando el color. No cruces dos copias, porque a mitad de camino el texto se ve doble.
- En el centro del cambio el contraste baja. Para limitarlo, el tinte llega antes que el texto y la opacidad sube 10 puntos entre 0 y 200 ms.

**Dónde tocar.** `Ink`, `Muted` y compañía son recursos globales. Para que una isla tenga los suyos, pon un `ResourceDictionary` en `BarIsland.Resources` y en el reproductor con esas mismas llaves. `DynamicResource` toma el más cercano. `ThemePalette` ya sabe animar esos colores.

La fusión acepta un tinte por isla (`SetTints`), así que una barra oscura y un panel claro pueden unirse. En el cuello, el color pasa de uno a otro en 7 px.

## Suavizado

| Señal              | Subir protección | Soltar | Zona muerta |
|--------------------|------------------|--------|-------------|
| Nivel del fondo    | 60 ms            | 300 ms | 6 niveles   |
| Ocupado            | 60 ms            | 300 ms | 0.12        |
| Media para voltear | 120 ms           | 120 ms | 55 a 95     |

Los dos primeros son los de hoy. **60 ms es muy rápido para algo tan grande como el tinte:** se nota como un parpadeo cuando pasa una ventana. Prueba 120 ms; el texto queda menos de una décima por debajo del contraste **\[E\]**.

## Fondos difíciles

> **Imagen de terceros no incluida.** Barra y panel de Apple sobre negro. WWDC25, sesión 219, minuto 15:14.

- **Mitad claro y mitad oscuro.** En el panel, decide por el percentil 95 y no por el promedio. La mitad clara manda.
- **Video.** El tinte del panel sigue su ritmo; el desenfoque de la barra no cambia con cada escena, solo si el fondo lleva 0.5 s ocupado.
- **Scout abre sobre otra cosa.** La primera muestra se aplica sin animar. Ya es así para el tinte; el desenfoque debe hacer lo mismo.
- **Arrastre.** Congela el tinte y ajústalo al soltar. Moverse sobre varias ventanas lo haría cambiar tres veces en un segundo.
- **Al unirse islas.** Congela el tinte y el desenfoque mientras dure `IslandsInMotion`.
- **Color vivo.** Un rojo puro tiene luminancia baja y se ve claro. Usa luminancia lineal para el contraste, como hoy.

## Orden para implementarlo

1.  Texto secundario propio del cristal.
2.  Panel: base de 74 % y que `GlassContrast` solo suba desde ahí.
3.  Desenfoque de la barra según haya texto o fondo ocupado, con cambio de 180 ms.
4.  Tope de la ventana de widgets, cuando exista.
5.  Ajuste con escritorios reales.

## Cómo comprobarlo

- Una ventana gris que pasa de 0 a 255 en 10 s: la barra no cambia de color, el panel sube de luz sin saltos y todo el texto cumple 4.5:1.
- Un tablero de ajedrez blanco y negro: el desenfoque de la barra sube a 2 px y se queda ahí.
- Un cursor parpadeando detrás: ni el tinte ni la sombra cambian.
- Panel sobre negro: se distingue del fondo por su orilla, no por su relleno.
