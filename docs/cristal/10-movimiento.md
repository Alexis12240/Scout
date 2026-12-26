# Movimiento

Una sola tabla de tiempos para todo Scout. El objetivo es que cada pieza responda al instante, llegue sin titubear y pueda cambiar de idea a la mitad.

## Tres reglas

1.  **Cuanto más se repite, menos se mueve** ([guía de movimiento de Apple](https://developer.apple.com/design/human-interface-guidelines/motion.md)).
2.  **El rebote se gana.** Solo cuando el movimiento viene de un gesto con impulso o cuando algo líquido se separa. Apple empieza sin rebote y lo añade si hay motivo ([Designing Fluid Interfaces](https://developer.apple.com/videos/play/wwdc2018/803/)).
3.  **La forma puede pasarse; el color no.** Material separa los resortes de posición, con un poco de rebote, de los de color y opacidad, sin él ([guía de Material](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)).

## Cómo describir un resorte

Apple usa dos números que se entienden: duración percibida y rebote. Se convierten así, con masa 1:

``` csharp
double w = 2 * Math.PI / duration;
double stiffness = w * w;
double damping = 2 * (1 - bounce) * w;    // rebote de 0 a 1
```

La página del video de Apple da otra fórmula de amortiguación que no cuadra con sus propios valores; hay [un hilo que la corrige](https://developer.apple.com/forums/thread/739811) y coincide con la de arriba, que es la definición física.

## Cómo está en Scout

Hay dos juegos de resortes, y dos de los cuatro no coinciden **\[C\]**:

| Nombre | `LiquidVisuals`     | `ScoutMotion`       |
|--------|---------------------|---------------------|
| Snappy | 0.24 s, rebote 0.10 | igual               |
| Smooth | 0.33 s, rebote 0.10 | 0.34 s, rebote 0.04 |
| Fluid  | 0.40 s, rebote 0.20 | igual               |
| Micro  | 0.19 s, rebote 0.15 | 0.14 s, rebote 0.05 |

Además conviven curvas `CubicEase`, `BackEase` y tiempos sueltos: 90, 100, 120, 145, 150, 300, 320 y 360 ms. Ninguno está mal; juntos hacen que cada parte se sienta de otra aplicación.

## La tabla propuesta

![Los cuatro resortes](img/c10-cuatro-resortes.png)

*Los cuatro resortes*

| Uso           | Duración | Rebote | Llega al 90 % | Para qué                                   |
|---------------|----------|--------|---------------|--------------------------------------------|
| **Respuesta** | 0.14 s   | 0      | 86 ms         | presionar, resaltar, selección con teclado |
| **Forma**     | 0.25 s   | 0.05   | 145 ms        | cambios de tamaño, menús, interruptores    |
| **Líquido**   | 0.40 s   | 0.20   | 190 ms        | islas que se separan, soltar con impulso   |
| **Ambiente**  | 0.50 s   | 0      | 309 ms        | tinte, sombra, desenfoque al escribir      |

- Salen de los que ya hay: Respuesta viene de `Micro`, Forma de `Snappy` y Líquido es `Fluid`. Ambiente es nueva y releva a `Smooth` en color y sombra.
- **Al salir**, la misma curva al 75 % de duración y sin rebote. Scout ya lo hace.
- **Opacidad:** 80 ms al entrar y al salir, lineal. Windows usa 83 ms para lo mismo ([Motion en Windows 11](https://learn.microsoft.com/windows/apps/design/signature-experiences/motion)).
- El destacado con el teclado, al mantener la flecha presionada, no se anima. Un cambio cada 30 ms con una curva de 140 se queda atrás.

**Contra Windows.** Sus tiempos son 83, 167, 250 y 333 ms con una curva que arranca a toda velocidad. Los de arriba caen en el mismo rango. Usa resortes para lo que se puede interrumpir y la curva de Windows en ventanas del sistema que no controlas.

## Interrumpir

Un resorte guarda posición y velocidad. Cambiar de destino es cambiar un número:

``` csharp
// por cuadro, para cada valor
double a = stiffness * (target - x) - damping * v;
v += a * dt;  x += v * dt;             // con pasos de 1/240 s como máximo
```

- `DoubleAnimation` de WPF empieza cada vez con velocidad cero. Si se interrumpe, se nota un frenazo. Úsala solo donde nadie puede cambiar de idea.
- Nunca reinicies desde el origen. Parte del valor de ahora.
- El líquido de las islas ya resuelve esto de otra forma: mezcla dos películas en 120 ms. Es válido.

## Soltar con impulso

Al soltar un arrastre, decide el destino con la proyección, no con el punto donde se soltó:

``` csharp
double projected = x + v / 1000.0 * d / (1 - d);   // v en px por segundo, d = 0.998
```

Usa `d = 0.99` para que caiga cerca, que es lo adecuado en una ventana de escritorio. La forma con la constante exacta está en [How UIScrollView works](https://medium.com/@esskeetit/how-uiscrollview-works-e418adc47060).

## Continuidad

- **Mismo camino de ida y vuelta.** Si el menú sale del botón, regresa al botón.
- **Un origen visible.** Los resultados salen de la barra, no del aire.
- **Varias propiedades, varios finales.** El ancho llega antes que el alto y el texto al último. Que terminen a la vez se ve mecánico.
- **Listas.** Al escribir, los resultados cambian en su sitio, sin animar cada fila. El escalonado de 18 ms solo va la primera vez que se abre el panel; Scout ya lo quita al escribir rápido.

## Casos difíciles

- **Cuadros perdidos.** Limita `dt` a 45 ms, como `IslandFrameClock`. Con más, el resorte salta y se pasa.
- **144 Hz.** Integra con el tiempo real, nunca con «un cuadro».
- **Dos animaciones sobre la misma propiedad.** Gana la última y la otra queda viva. Una propiedad, un dueño.
- **Menos movimiento.** Tabla aparte en [Estados](15-estados.md).

## Orden para implementarlo

1.  Un solo archivo con los cuatro usos. Los dos juegos actuales apuntan a él.
2.  Cambia `Smooth` y `Micro` donde no coinciden, y míralo.
3.  Pasa `LiquidPress` y `Reveal` a la tabla.
4.  Proyección al soltar la ventana.

## Cómo comprobarlo

- Una búsqueda en el código de `FromMilliseconds(` fuera del archivo de movimiento devuelve solo esperas, no animaciones.
- Interrumpe cada animación a la mitad: la velocidad no salta, medida en el registro cuadro a cuadro.
- La misma animación a 60 y 144 Hz termina con menos de 10 ms de diferencia.
