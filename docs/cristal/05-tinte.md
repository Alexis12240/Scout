# Tinte y color

El tinte va entre la lente y el brillo. Decide si se lee lo de encima y cuánto se ve lo de atrás.

> **Corregida para la meta de 2026.** La primera versión pedía un tinte plano, claro u oscuro según el fondo. Eso era el cristal de 2025. Para la barra, el panel y la ventana de widgets ahora manda la [meta](19-meta.md): negro en degradado o gris oscuro parejo. Los tintes de los botones tienen [su propia guía](20-tintes-controles.md).

## Lo que hay que lograr

- **Extremo donde toca.** Negro completo detrás del texto y casi nada donde solo hay cristal **\[M, tus capturas\]**.
- **Parejo en las listas.** Si el texto ocupa toda la altura, el tinte no puede tener degradado **\[M, tus capturas\]**.
- **Con color, solo cambia la luz.** El tono elegido se mantiene y el fondo lo mueve un poco **\[M 15:57 a 17:49\]**.

En 2025 Apple usaba un disco plano que tapaba 48 % en un botón y 56 % en un menú **\[M 6:27, informe\]**. Todavía sirve para piezas pequeñas y sueltas, no para estas tres superficies.

## Cómo está en Scout

`LiquidBrushes` en `Glass/LiquidVisuals.cs` **\[C\]**. Opacidad con el ajuste de fábrica, `BackdropTint = 60`:

|              | Arriba | 48 o 63 % | 86 o 96 % | Abajo |
|--------------|--------|-----------|-----------|-------|
| Barra oscura | 89 %   | 76 %      | 53 %      | 42 %  |
| Barra clara  | 87 %   | 83 %      | 78 %      | 73 %  |
| Panel oscuro | 87 %   | 84 %      | 78 %      | 74 %  |
| Panel claro  | 87 %   | 84 %      | 80 %      | 76 %  |

Sobre fondos lisos, la adaptación quita hasta un 22 % de esos valores. Aun así, la barra clara queda entre 57 y 68 %, y el degradado hace que arriba parezca plástico y abajo cristal.

**El degradado oscuro de la barra iba en la dirección correcta.** Le falta extremo: llegar a 100 % arriba y bajar a 22 % abajo.

## Valores propuestos

| Pieza                                     | Tinte                                       |
|-------------------------------------------|---------------------------------------------|
| Barra                                     | negro, de 100 % arriba a 22 % abajo         |
| Panel, reproductor y resultados           | gris 24 al 74 %, parejo                     |
| Panel de acciones, encima de otro cristal | gris 24 al 88 %, parejo                     |
| Ventana de widgets                        | negro, de 100 a 29 %, con tope de contraste |

- Valen igual con Windows en claro y en oscuro. Las paradas y la fórmula están en la [meta](19-meta.md).
- `GlassContrast` ya no elige el tinte de la barra: con negro detrás del texto siempre sobra contraste. Sigue mandando en el panel y pone el tope de la ventana de widgets.
- El ajuste `BackdropTint` mueve solo la parte clara. En el punto recomendado da estos valores. Hacia transparente, el panel baja hasta 60 % y la orilla de la barra hasta 12. Hacia teñido, el panel sube a 92 y la barra a 60 **\[E\]**.

Estas dos tablas explican por qué conviene lo oscuro. Primero, cuánto pide el texto principal, casi blanco (244) en oscuro y casi negro (24) en claro \[cálculo mío, sin la compresión de luces\]:

| Fondo detrás | Oscuro: opacidad mínima con gris 22 | Claro: opacidad mínima con gris 229 |
|--------------|-------------------------------------|-------------------------------------|
| 0            | 0 %                                 | 56 %                                |
| 64           | 0 %                                 | 39 %                                |
| 128          | 16 %                                | 0 %                                 |
| 192          | 48 %                                | 0 %                                 |
| 255          | 62 %                                | 0 %                                 |

**El texto secundario es el que cierra el cristal.** Scout protege con `Muted`, que tiene menos contraste, y pide mucho más \[cálculo mío\]:

| Fondo detrás | Claro, `#555F6F` de hoy | Claro, `#38404E` | Oscuro, `#B4B7C2` de hoy | Oscuro, `#D6D9E1` |
|--------------|-------------------------|------------------|--------------------------|-------------------|
| 0            | 95 %                    | 75 %             | 0 %                      | 0 %               |
| 64           | 92 %                    | 65 %             | 0 %                      | 0 %               |
| 128          | 87 %                    | 42 %             | 52 %                     | 31 %              |
| 192          | 64 %                    | 0 %              | 71 %                     | 57 %              |
| 255          | 0 %                     | 0 %              | 79 %                     | 69 %              |

Un cristal claro sobre un escritorio medio queda en 87 %: ya no es cristal. Un cristal oscuro cumple con mucho menos. **Usa un color aparte para el texto secundario de las islas,** `MutedOnGlass`, en blanco al 72 %, y deja `Muted` igual en las ventanas sólidas.

## La mezcla

``` hlsl
c *= T;                                 // barra y ventana de widgets: negro con degradado
c = lerp(c, 24.0 / 255.0, 0.74);        // panel: gris parejo
```

Va en sRGB, igual que lo hace WPF y que como medí los tonos. Si pasas la mezcla a luz lineal, los porcentajes de esta guía dejan de valer.

## Color de acento

![Botón azul calculado sobre tres fondos](img/c08-boton-de-color.jpg)

*Botón azul calculado sobre tres fondos*

``` hlsl
float l = dot(c, float3(0.2126, 0.7152, 0.0722));   // luz del fondo ya refractado
c = accent * (0.92 + 0.08 * l);                      // el tono lo pone el acento
```

- Sustituye al tinte neutro; no se suma.
- El borde y la lente siguen igual por encima y por debajo.
- El rango de luz es corto a propósito. Con el 0.70 de la primera versión, el violeta de Scout dejaba la letra en 3.0:1.
- La letra va oscura en los seis acentos de Scout. La tabla está en la [guía de tintes](20-tintes-controles.md).
- Derrama un halo del 15 al 20 % en el cristal de alrededor **\[M 15:57\]**. Es opcional.

**Dónde usarlo.** Solo en la acción principal, como mucho una por pantalla **\[A 16:08 a 17:49\]**. En Scout, el botón de confirmar un aviso o la acción por defecto del menú. Nunca la barra ni el panel completos.

**Lo que no hay que hacer.** Un relleno plano de color, como en 17:05: la pieza pierde todo rastro de cristal.

## Casos difíciles

- **Fondo con mitad clara y mitad oscura.** Un tinte único tiene que servir para la peor mitad. Por eso `GlassContrast` usa los percentiles 5 y 95, y no el promedio.
- **Fondo de color vivo.** El tinte gris apaga el color. Es lo esperado; no subas la saturación.
- **Tinte muy bajo con texto detrás.** El contraste puede cumplir y aun así costar leer, porque las letras compiten. Ahí ayudan el desenfoque y la sombra, no más tinte.
- **Fondo blanco detrás de la ventana de widgets.** Es donde Apple falla: en la ventana de Siri el texto baja a 2:1 al fondo. El tope de la meta lo evita.

## Orden para implementarlo

1.  Crea `MutedOnGlass` y pásalo a `SetLegibilityBaselines`, que hoy busca `Muted`.
2.  Cambia las paradas oscuras de la barra por las nueve de la meta, y las del panel por un gris parejo.
3.  Usa esas mismas con tema claro. Las dos listas claras quedan sin uso.
4.  Apaga `LiquidPolishLayer`.
5.  Acento con luz del fondo en un botón. Si convence, llévalo al resto.

## Cómo comprobarlo

- Sobre blanco, el centro de la barra da 22 ±4 y el panel 84 ±4, parejo de arriba abajo.
- Sobre blanco, negro, texto y foto, el texto principal y el secundario cumplen 4.5:1.
- El acento sobre blanco y sobre negro conserva el matiz con ±6° y cambia de luz entre 20 y 35 %.
- La vista previa de ajustes y la barra real dan el mismo tono, ±2 niveles.
