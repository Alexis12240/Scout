# Menús

El botón se convierte en el menú. No aparece una caja al lado: la misma pieza de cristal se estira, y al cerrar vuelve a ser botón.

> **Ajustada para la meta de 2026.** El menú de Scout es gris 24 al 88 %, como el panel pero más cerrado. Los iconos dejan de ir en todas las filas: Apple los quitó por defecto en macOS 27 **\[A, 269\]**. Los rellenos de fila están en [Tintes en controles](20-tintes-controles.md).

![El panel de acciones de un archivo, con el submenú de Copiar abierto. Calculada; los textos son los de Scout.](img/g06-acciones-submenu.jpg)

*El panel de acciones de un archivo, con el submenú de Copiar abierto. Calculada; los textos son los de Scout.*

![Las acciones rápidas que salen del icono de ajustes, el control de volumen y el menú de la bandeja.](img/g07-acciones-rapidas.jpg)

*Las acciones rápidas que salen del icono de ajustes, el control de volumen y el menú de la bandeja.*

## Lo que hay que lograr

Línea de tiempo de Apple **\[M, informe\]**:

| ms   | Forma                                            |
|------|--------------------------------------------------|
| 0    | el botón, 0.70 del ancho final por 0.14 del alto |
| 140  | se junta en una gota, 0.40 por 0.13              |
| 275  | pera que crece hacia el menú                     |
| 535  | ancho en su pico, 3.6 % de más                   |
| 650  | alto en su pico, 2.5 % de más                    |
| 1000 | en reposo                                        |

- Las filas nacen borrosas y ya en su sitio, y se aclaran al crecer **\[M 0:52\]**.
- La sombra pasa de 1 a 2 % a 15 % **\[M, informe\]**.
- El menú toma los colores de lo que hay debajo **\[M 7:19\]**.

> **Imagen de terceros no incluida.** El menú naciendo, con las filas borrosas. WWDC25, sesión 219, minuto 0:53.

## Cómo está en Scout

`Glass/LiquidMenuMorph.cs`, usado por `ActionPanel` cuando va encima de los resultados **\[C\]**:

- Ancho con un resorte de 18 rad/s y amortiguación 0.68; alto con 12 y 0.74. Dura 0.62 s.
- Cierra en 0.20 s: primero el alto, luego el ancho.
- Recorta con un rectángulo redondeado y estira un poco al pasarse.
- Las filas están quietas y se destapan.

**Es bueno.** Va a la mitad del tiempo de Apple a propósito. Le faltan cuatro cosas: el botón no se transforma, no hay lente durante el cambio, las filas entran nítidas, y la sombra no crece.

El menú de la bandeja (`TrayMenu`) es una ventana aparte con acrílico de Windows. **Déjalo así:** Windows reserva el acrílico para menús que se cierran solos, y ahí es lo esperado ([Materiales de Windows 11](https://learn.microsoft.com/windows/apps/design/signature-experiences/materials)).

## Cómo debería funcionar

**Teclado o ratón.** Si el panel se abre con un atajo, tiempo corto. Si se abre con un clic en el botón, la transformación completa.

|          | Atajo                             | Clic                             |
|----------|-----------------------------------|----------------------------------|
| Duración | 180 ms                            | 450 ms                           |
| Forma    | alto y ancho a la vez, sin rebote | ancho antes que alto, con rebote |
| Botón    | quieto                            | se funde en el menú              |

**La forma, con clic:**

1.  **0 a 60 ms.** El botón se ilumina y crece 5 %. Es la presión normal.
2.  **60 a 140 ms.** Su fondo pasa a cristal, y su icono se difumina de 0 a 4 px y baja a 0 de opacidad.
3.  **60 a 450 ms.** El rectángulo crece con los dos resortes de hoy. El radio va de la mitad del alto del botón a 19.
4.  **150 a 330 ms.** Las filas pasan de 6 px de desenfoque a 0, y de 0 a 1 de opacidad, todas a la vez.

``` csharp
double radius = Lerp(button.Height / 2, 19, Smooth(tall));
double rowBlur = 6 * (1 - Smooth((t - 0.15) / 0.18));
```

- La posición de las filas no se mueve. El escalonado cansa en un menú que se abre veces.
- **Un solo `BlurEffect` para el conjunto,** nunca uno por fila. Quítalo al llegar a cero.
- Si el botón está bajo el menú final, se oculta hasta cerrar. Si queda fuera, vuelve a aparecer a los 140 ms.

**Cristal sobre cristal.** El panel de acciones flota sobre los resultados, que ya son cristal. Apple pide no encimarlo **\[A 13:24\]**, y aconseja un relleno vivo dentro de otro cristal ([resumen del laboratorio de diseño](https://developer.apple.com/forums/thread/791070)). Dos salidas:

1.  **Fondo más opaco para el panel,** 85 a 90 %, con borde y sombra de cristal. Sin lente sobre texto. Es lo que recomiendo.
2.  **Oscurecer los resultados** un 20 % mientras el panel está abierto, y dejar el panel más transparente.

## Cerrar

- 160 a 200 ms, sin rebote. Alto primero.
- **Al elegir,** la fila parpadea en acento 80 ms y el menú se va con un fundido de 90 ms, sin volver al botón. El usuario ya mira otra cosa.
- **Al cancelar,** regresa al botón.

## Contenido del menú

De la guía de [menús de Apple](https://developer.apple.com/design/human-interface-guidelines/menus.md):

- Lo más usado, arriba. Grupos con separador.
- Iconos solo donde ayuden a encontrar algo de un vistazo, como Vista previa o Copiar. En 2025 la regla era todos o ninguno.
- Un solo nivel de submenú, y de cinco elementos como máximo. Los de Scout están abajo.
- Lo que no se puede usar se ve atenuado; no desaparece.

## Submenús

Hoy Scout no tiene: todo va en una lista con grupos **\[C\]**. Para un archivo son 11 filas, contando «Fijar en favoritos». Con dos submenús quedan **siete**:

| Fila                                                             | Submenú                                                       |
|------------------------------------------------------------------|---------------------------------------------------------------|
| Vista previa, Mostrar ubicación, Abrir con…, Abrir terminal aquí | ninguno: son las que más se usan                              |
| **Copiar**                                                       | Copiar ruta, Copiar archivo, Copiar nombre                    |
| **Detalles**                                                     | Ver información, Propiedades de Windows, Estado de indexación |
| Fijar en favoritos…                                              | ninguno                                                       |

En las acciones rápidas, que salen del icono de ajustes, se agrupan **Índice** y **Widgets web**. Lo demás queda a la vista.

**Los atajos no cambian.** Ctrl Shift C copia la ruta sin abrir nada. Y al escribir en «Buscar acciones…» se buscan todas las filas, también las de los submenús.

**Cómo se ve:**

| Valor             | Cantidad                                                                                   |
|-------------------|--------------------------------------------------------------------------------------------|
| Material          | gris 24 al 88 %, igual que el menú; esquina 17                                             |
| Posición          | encima 10 px del borde derecho del menú, con la primera fila a la altura de la que lo abre |
| Fila que lo abrió | blanco al 10 % mientras está abierto; la elegida lleva 16 %                                |
| Flecha            | blanco al 72 %, de 1.6 px                                                                  |
| Ancho             | 232 px, sin iconos                                                                         |

**Cómo se comporta:**

- Con ratón se abre a los 150 ms de quedarse en la fila. Al ir en diagonal hacia él no se cierra: espera 200 ms antes de cambiar.
- Con teclado, flecha derecha lo abre y flecha izquierda lo cierra. Intro en la fila también lo abre.
- Aparece en 120 ms: crece desde la orilla que toca el menú, de 0.96 a 1, sin rebote. Se va en 80 ms.
- **No refracta.** Está sobre otro cristal. Lleva el mismo gris, línea de luz abajo y sombra al 15 %.
- Si no cabe a la derecha, sale a la izquierda. Si tampoco cabe, sus filas reemplazan a las del menú y arriba queda una flecha para volver.

## Casos difíciles

- **Cerca del borde de la pantalla.** El menú se abre hacia arriba. La semilla es la parte del menú más cercana al botón, y `Nearest` ya lo calcula.
- **Cambia de alto al filtrar.** Usa el resorte de forma sin rebote. La lista no debe balancearse con cada letra.
- **Clic durante la apertura.** Las filas aceptan clic desde que se ven al 50 %.
- **Arrastrar y soltar sobre una fila.** En Windows, presionar en el botón, bajar y soltar elige. Vale la pena si se hace el clic completo.

## Orden para implementarlo

1.  Desenfoque de entrada en las filas.
2.  Tiempo corto con teclado.
3.  Sombra que crece con el alto.
4.  El botón que se funde.
5.  Destello al elegir.
6.  Submenús de Copiar y Detalles; después Índice y Widgets web.

## Cómo comprobarlo

- Captura a 60, 140, 275 y 450 ms y compara proporciones con la tabla, a la mitad de tiempo.
- Cierra a la mitad de la apertura, diez veces: siempre parte de donde estaba.
- Con el teclado, el primer texto legible llega antes de 100 ms.
