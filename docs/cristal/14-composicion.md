# Composición

Qué va de cristal, qué no, y cómo se acomoda. Un cristal perfecto mal repartido se ve peor que uno sencillo.

> **Ajustada para la meta de 2026.** Las reglas de reparto siguen igual. Cambian los rellenos, el hueco entre islas y la forma de la barra, que ya es cápsula. El detalle por pantalla está en el [mapa](21-mapa.md).

## Qué lleva cristal

| Pieza                               | Material                       | Por qué                                                                                                              |
|-------------------------------------|--------------------------------|----------------------------------------------------------------------------------------------------------------------|
| Barra y ventana de widgets          | negro en degradado             | flotan y casi no tienen texto abajo                                                                                  |
| Reproductor y panel                 | gris 24 parejo                 | flotan y se leen completos                                                                                           |
| Panel de acciones                   | cristal casi opaco, sin lente  | va encima de otro cristal                                                                                            |
| Filas, selección, botones de dentro | relleno translúcido            | nunca cristal sobre cristal **\[A 13:24\]**                                                                          |
| Perilla e interruptor               | cristal solo mientras se tocan | excepción de Apple, [guía de materiales](https://developer.apple.com/design/human-interface-guidelines/materials.md) |
| Ajustes y otras ventanas            | fondo sólido o Mica            | son contenido, no controles                                                                                          |
| Menú de la bandeja                  | acrílico de Windows            | el sistema lo hace igual en todos                                                                                    |

Windows reserva el acrílico para lo que aparece y se va, y Mica para ventanas ([Materiales de Windows 11](https://learn.microsoft.com/windows/apps/design/signature-experiences/materials)).

## Rellenos dentro del cristal

Un gris opaco encima del cristal lo ensucia. Usa blanco con poca opacidad, para que tome el color de debajo:

| Uso                 | Blanco |
|---------------------|--------|
| Fila con el puntero | 8 %    |
| Fila seleccionada   | 16 %   |
| Botón neutro        | 13 %   |
| Separador           | 18 %   |

Salen de tus capturas, donde Apple aclara 33 niveles en los botones redondos y cerca de 25 % en las divisiones **\[M\]**. La tabla completa está en [Tintes en controles](20-tintes-controles.md). En la barra de Apple, la pestaña seleccionada es un relleno, 6 px más alta que las otras y sin lente **\[M 8:46\]**.

## Jerarquía

- **Un solo acento por pantalla** **\[A 16:08 a 17:49\]**. En el panel, la fila seleccionada ya es la acción por defecto: por eso va en blanco, y el acento queda para el botón Abrir del pie.
- Agrupa por función. No juntes un icono y un texto en la misma cápsula: parecen un solo botón ([sesión 356](https://developer.apple.com/videos/play/wwdc2025/356/)).
- Si la barra se llena, manda lo secundario al menú de acciones. No la hagas más alta.
- Separa con espacio antes que con líneas.

## Medidas

|                                 | Hoy              | Recomendado                                       |
|---------------------------------|------------------|---------------------------------------------------|
| Hueco entre islas               | 8                | 12 **\[M, tus capturas\]**                        |
| Relleno lateral de la barra     | 16 y 16          | 14 y 18: mascota y cerrar al centro de cada punta |
| Radio barra, reproductor, panel | 19, 17, 23       | 37, 32, 23                                        |
| Radio de lo de dentro           | 10 en su mayoría | radio de fuera menos margen: 11, 9, 15            |
| Zona de clic                    | varía            | 32 como mínimo                                    |

**Un radio de 19 en 74 de alto no es cápsula.** Apple usa cápsulas para controles y rectángulos para ventanas densas de escritorio. En 2026 Spotlight es cápsula con un panel de esquina normal debajo, así que la mezcla que antes me hacía dudar es justo la suya. **Decidido: la barra es cápsula.**

**El reproductor mide 410 y la barra más.** Centrado, se lee como dependiente de la barra. Bien.

## Texto sobre cristal

- Título en 600 y secundario en 500. En letra fina, el fondo se cuela entre los trazos.
- Nada por debajo de 12 px sobre las islas.
- Dos niveles de color, no cuatro. El secundario, con el tono de [Tinte](05-tinte.md).
- Iconos rellenos o con trazo de 1.75 px. Los de 1 px desaparecen.

## Lo que nunca hay que hacer

- Lente detrás de una lista larga de texto.
- Cristal con brillo parejo en todo el contorno.
- Dos sombras que se suman entre islas.
- Un color de acento en toda la barra.
- Movimiento constante sin que nadie toque nada.
- Subir el efecto para que se note. Si se nota antes que el texto, está mal.

La crítica más repetida a la versión de Apple es justo esa: inquieta, menos legible y siempre pidiendo atención ([resumen del análisis de Nielsen Norman](https://anderegg.ca/2025/10/12/nielsen-norman-group-on-ios-26-usability)). No pude abrir el análisis original, solo esas citas.

## Cómo comprobarlo

- Entrecierra los ojos frente a una captura: lo primero que se ve es el texto que escribes y la fila elegida.
- Cuenta los acentos en pantalla: uno.
- Pon la misma captura en gris. La jerarquía se mantiene.
