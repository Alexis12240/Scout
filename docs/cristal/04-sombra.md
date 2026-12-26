# Sombra y luz de color

La sombra dice a qué altura flota el cristal y qué tan ocupado está el fondo. No es adorno: es la segunda herramienta de legibilidad después del tinte.

> **Ajustada para la meta de 2026.** La sombra bajó mucho: en la comparación de Apple pasa de 5 a 1 % justo debajo de la barra **\[M, 102, 22:45\]**, y en tus capturas ronda 4 % bajo la barra y 8 % junto al panel. La orilla oscura hace ahora ese trabajo.

## Lo que hay que lograr

- **Depende del fondo.** Sobre liso oscurece 3 %. Con texto detrás, 12 % en la toma de 11:53 y hasta 20 % en otro momento de la misma escena **\[M\]**.
- **Va hacia abajo y es ancha.** El máximo cae a 0.28·H bajo el borde y desaparece a 0.75·H **\[M, informe\]**.
- **Un menú proyecta más** que un botón: 15 % contra 1 a 2 % sobre el mismo fondo **\[M, informe\]**.
- **Lleva color** cuando el cristal está teñido o tiene algo vivo al lado **\[M 8:15, 16:15\]**.

> **Imagen de terceros no incluida.** Sombra sobre liso y sobre texto. WWDC25, sesión 219, minuto 11:47.

## Cómo está en Scout

`Glass/ContactShadow.cs` **\[C\]**: ocho rectángulos redondeados que crecen de 1 en 1 px, bajados 2 px, con alfa de `(2 + (7 − i)·0.85) · Strength`, recortados fuera del cristal. `LiquidLegibility` pone `Strength = 0.55 + 0.9 · busy`.

- **Ya reacciona al fondo.** Eso está resuelto; no lo rehagas.
- **Es una sombra de contacto.** Termina a 8 px y queda casi pareja por los cuatro lados. En una barra de 74, la de Apple llegaría a 55 px.
- El margen de la ventana es de 10 px (`Stage`). **Ahí no cabe una sombra ancha.**

## La fórmula

``` hlsl
// d2: distancia con signo a la isla, bajada 0.16*H y un 2 % más estrecha
float s = 1.0 / (1.0 + exp(d2 / (0.11 * H)));
float alpha = s * (0.05 + 0.13 * busy) * (1 - cov);
```

`H` es el alto óptico, con tope de 84.

|              | Liso | Texto |
|--------------|------|-------|
| Barra        | 4 %  | 9 %   |
| Panel y menú | 8 %  | 12 %  |

Lo de liso sale de tus capturas **\[M\]**; lo de texto es la mitad de lo que medí en 2025 **\[E\]**. Con los números nuevos, la constante de la fórmula queda en `0.04 + 0.05 * busy`.

## El espacio alrededor

Hay que elegir:

1.  **Dejar la sombra corta** y subir su fuerza sobre texto. No cambia la ventana. Es lo que recomiendo primero.
2.  **Agrandar el margen** a 48 px abajo y 28 a los lados. Da la sombra completa, pero la ventana transparente crece, y los clics en zonas transparentes ya son un problema conocido. No lo hagas sin resolver eso antes.

Con la sombra de 2026 la opción 1 es suficiente: mantén 8 px, baja 3 en vez de 2, con `alfa = 0.06 + 0.06·busy` en el primer píxel, cayendo a cero en el octavo.

## Luz del contenido vecino

> **Imagen de terceros no incluida.** Turquesa y rojo entrando al panel. WWDC25, sesión 219, minuto 8:15.

El color entra por el lado, cae a la mitad en el 14 % del ancho y casi desaparece al 45 % **\[M\]**. También tiñe la sombra, con más fuerza junto al cristal.

**Dónde usarlo en Scout:** en el reproductor, con la carátula como única fuente. No lo hagas con todo el escritorio: habría que leer mucha más imagen y cambiaría todo el tiempo.

``` hlsl
// coverColor: color medio y saturado de la carátula; x: distancia en px desde la carátula
float k = 0.30 * exp(-x / (0.20 * width));
c = lerp(c, coverColor, k * (1 - tintNeeded));   // cede cuando el texto necesita tinte
```

- Color medio de la carátula reducida a 8 × 8, sin contar los píxeles grises. Se calcula una vez por canción.
- Al cambiar de canción, mezcla en 0.4 s.
- La sombra del reproductor usa ese color al 35 % mezclado con negro.
- Tope: el texto sigue a 4.5:1.

## El punto de luz dentro de la sombra

En perspectiva, Apple dibuja un centro claro bajo el botón **\[M 1:45\]**. Desde arriba no se ve en ninguna toma de interfaz. **No lo implementes en reposo.** Tiene sentido solo al presionar: la luz del toque llega a la sombra y la aclara hasta un 40 % bajo el puntero **\[E\]**.

## Casos difíciles

- **Islas juntas.** Una sola sombra con la forma unida. Dos sombras se suman en el hueco de 8 px y lo ensucian. `LiquidFusion` ya lo hace bien; en reposo son tres separadas.
- **Fondo negro.** La sombra no se ve. El borde hace el trabajo.
- **Ventana de otra aplicación detrás.** `busy` se mide debajo del cristal, no debajo de la sombra. Está bien así: lo que importa es si el texto compite.
- **Parpadeo.** Los cambios de fuerza ya pasan por zonas muertas en `LiquidLegibility`. Usa la misma señal, no otra.

## Orden para implementarlo

1.  Una sola sombra para las islas en reposo.
2.  Ajuste de fuerza y caída con la opción 1.
3.  Color de la carátula en el reproductor.
4.  Luz del toque en la sombra.

## Cómo comprobarlo

- Sobre gris 219 liso, el punto más oscuro bajo la barra baja entre 3 y 5 %.
- Sobre un documento, entre 7 y 10 %, y al menos el doble que la anterior.
- En el hueco entre islas, el tono es el mismo que bajo una sola isla, ±3 niveles.
- Con una carátula roja, el panel lleva color en la mitad cercana y casi nada en el otro extremo.
