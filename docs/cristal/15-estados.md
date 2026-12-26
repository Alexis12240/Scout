# Estados y accesibilidad

El cristal tiene que saber apagarse. Cada modo cambia unas capas y deja las demás como están.

## La tabla

| Modo                        | Lente | Desenfoque       | Tinte                                   | Borde                      | Sombra      | Movimiento        |
|-----------------------------|-------|------------------|-----------------------------------------|----------------------------|-------------|-------------------|
| Normal                      | 1     | según superficie | el de la meta                           | luz                        | según fondo | completo          |
| Sin foco                    | 0.5   | igual            | igual; iconos y texto a la mitad        | × 0.6                      | × 0.6       |                   |
| Menos transparencia         | 0     | 0                | negro sólido la barra, gris 24 el panel | línea fina, blanco al 18 % | 8 % fija    | completo          |
| Contraste alto              | 0     | 0                | color sólido del sistema                | 2 px, color del sistema    | 0           | ninguno, como hoy |
| Menos movimiento            | 1     | igual            | igual                                   | luz fija                   | igual       | fundidos          |
| Batería o escritorio remoto | 0     | 0                | negro sólido la barra, gris 24 el panel | línea fina                 | corta       | completo          |

De Apple salen los cambios de lente, tinte y borde en contraste alto y menos transparencia **\[M 18:15\]**. Los números de «sin foco» y de «menos movimiento» son estimación **\[E\]**.

> **Imagen de terceros no incluida.** Los modos de Apple. WWDC25, sesión 219, minuto 18:15.

**Lo que más sorprende:** en contraste alto no se añade un borde al cristal. Se quita la lente, el fondo queda casi opaco y la luz pasa a ser una línea negra pareja.

## Cómo está en Scout

- Contraste alto, escritorio remoto, ahorro de batería y ventana oculta suspenden la captura **\[C\]**.
- Con «Efectos de transparencia» apagado en Windows, el cristal pasa a escarcha y no lee nada de atrás **\[C\]**.
- `ScoutMotion.Enabled` respeta «Efectos de animación», contraste alto y el ajuste propio **\[C\]**. Pero es todo o nada: sin animaciones, los cambios son de golpe.
- **Sin foco:** no cambia el aspecto. Normalmente Scout se cierra al perderlo, así que importa solo cuando se deja fijo o durante un arrastre de archivos.

## Menos movimiento no es cero movimiento

Quitar todo desorienta. Apple pide cambiar escala, giro y profundidad por fundidos o cambios de color, y conservar lo que explica algo ([criterios de movimiento reducido](https://developer.apple.com/help/app-store-connect/manage-app-accessibility/reduced-motion-evaluation-criteria)).

| Normal                        | Menos movimiento                       |
|-------------------------------|----------------------------------------|
| Islas que se separan          | fundido de 120 ms en su sitio          |
| Menú desde el botón           | fundido de 80 ms                       |
| Presión con escala            | solo la luz                            |
| Luz que sigue al ratón        | fija                                   |
| Perilla que crece             | cambia de color, sin crecer            |
| Recorrido de la luz al abrir  | no hay                                 |
| Mascota en bucle              | quieta                                 |
| Cambio de tinte               | igual                                  |
| Se abre la ventana de widgets | fundido de 100 ms                      |
| Cursor con halo               | encendido fijo                         |
| Efectos puntuales             | apagados, ver [Efectos](22-efectos.md) |

Cambia `Enabled` de sí o no a tres niveles: completo, reducido y ninguno. «Reducido» es lo que corresponde al ajuste de Windows.

## Contraste

- Texto normal, 4.5:1. Texto grande e iconos, 3:1. Se miden en el peor punto detrás de cada letra, no en el promedio.
- La fila seleccionada no se distingue solo por color: añade el relleno o una marca.
- El foco del teclado siempre visible: anillo de 2 px en acento, separado 2 px, dentro de la isla.

## Cambiar de modo en caliente

- Mezcla en 200 ms, salvo contraste alto, que es inmediato.
- Escucha los avisos de Windows. No leas el ajuste solo al arrancar.
- Vuelve al modo anterior exactamente igual: guarda el estado, no lo recalcules.

## Casos difíciles

- **Contraste alto con islas abiertas.** Sin sombra ni lente, las tres islas se distinguen por la línea.
- **Batería baja a mitad de una animación.** Termina la animación y luego cambia.
- **Captura no disponible,** por ejemplo con contenido protegido detrás: el fondo llega negro. Trátalo como menos transparencia.

## Orden para implementarlo

1.  Tres niveles de movimiento.
2.  La tabla como datos: un registro por modo con los siete valores.
3.  Estado sin foco.
4.  Fondo negro sospechoso.

## Cómo comprobarlo

- Recorre los seis modos con la barra, el panel y un menú abiertos: 18 capturas.
- En cada una, texto principal y secundario a 4.5:1.
- Con menos movimiento, ningún elemento cambia de tamaño ni de sitio durante una animación.
- Navega solo con teclado: el foco se ve siempre.
