# Aparecer y desaparecer

El cristal no se desvanece como una imagen. Enciende su lente: primero dobla la luz, luego tapa, y al final se lee lo que lleva encima.

> **Ampliada con la meta de 2026.** Ya hay tiempos de Apple para Spotlight: la barra tarda entre 0.4 y 0.7 s en quedar quieta y se pasa un 3 % **\[M, 101, 39:41\]**. **Para Scout no cambia la recomendación de abrir en 130 ms:** lo suyo es una demostración; lo tuyo, una herramienta. Lo que sí se toma es cómo crece la conversación.

## Lo que hay que lograr

- Al nacer, el diámetro va de 1.14 a 1.00 y la franja que dobla, de un tercio a completa, en 560 ms **\[M 2:57\]**.
- El icono entra ancho y borroso, y se encoge hasta su forma **\[M 2:57\]**.
- Con color: anillo de cristal, luego tinte, luego texto. Entre 200 y 300 ms **\[M 17:41\]**.
- Al irse, el camino es el inverso: pierde la lente, no solo la opacidad **\[A 2:57\]**.

## La excepción que importa en Scout

Scout es un buscador: se abre con el teclado, muchas veces al día. Ahí todas las fuentes dicen lo contrario que el video.

- Apple pide no añadir movimiento a lo que se repite mucho ([guía de movimiento de Apple](https://developer.apple.com/design/human-interface-guidelines/motion.md)).
- El menú de comandos es el ejemplo clásico de algo que no debe animarse, y Raycast abre sin animación ([Rauno Freiberg](https://rauno.me/craft/interaction-design), [Emil Kowalski](https://emilkowal.ski/ui/you-dont-need-animations)).

**Mi recomendación: dos entradas distintas.**

![Abrir con el teclado y una pieza que nace](img/c09-abrir-y-nacer.jpg)

*Abrir con el teclado y una pieza que nace*

|                   | Abrir Scout                   | Pieza que nace dentro           |
|-------------------|-------------------------------|---------------------------------|
| Cuándo            | atajo de teclado              | reproductor, aviso, botón nuevo |
| Texto y tinte     | completos en el primer cuadro | al final                        |
| Qué se anima      | lente, borde y sombra         | todo, por orden                 |
| Duración          | 130 ms                        | 330 ms                          |
| Se puede escribir | desde el primer cuadro        | no aplica                       |

## Cómo está en Scout

- **Abrir:** `ScoutMotion.Arrive` escala de 0.977 a 1 y sube 4 px en 145 ms, con el contenido siempre visible **\[C\]**. Es buena base: ya deja escribir desde el principio.
- **Islas:** reproductor y panel salen de la barra como líquido **\[C\]**. No necesitan esta entrada.
- **Lo demás:** `Reveal` sube la opacidad en 120 ms y mueve 5 px.

## Abrir Scout

``` csharp
// t: segundos desde que la ventana es visible
double u = 1 - Math.Pow(1 - Math.Clamp(t / 0.130, 0, 1), 3);
lens   = 0.25 + 0.75 * u;
rim    = 0.30 + 0.70 * u;
shadow = 0.40 + 0.60 * u;
scale  = 0.985 + 0.015 * u;      // sin desplazamiento vertical
tint = content = 1;
```

- Empieza a contar **en el primer cuadro presentado**, no al llamar a `Show()`. Hoy `Arrive` se lanza antes, y parte de la animación se pierde.
- Si la primera imagen del escritorio aún no llega, muestra el tinte protegido y sube la lente cuando llegue. Nunca un cuadro sin tinte.
- Si el usuario escribe durante la entrada, salta al final.
- Un ajuste permite quitarla: 0 ms.

## La ventana de widgets

Nace del botón que la abre, con el resorte de rigidez 320 y amortiguación 26.7: se pasa 3 % y queda quieta cerca de los 400 ms **\[M, calculado\]**.

| Paso    | Cuándo                        | Qué pasa                                                      |
|---------|-------------------------------|---------------------------------------------------------------|
| Crecer  | 0 a 260 ms                    | del círculo del botón a la ventana, con la esquina de 16 a 30 |
| Aclarar | 80 a 260 ms                   | el desenfoque de lo de atrás baja de 8 a 4 px                 |
| Llenar  | desde el 60 % del crecimiento | portada y controles juntos, solo opacidad                     |
| Cerrar  | 160 ms                        | sin rebote, de vuelta al botón                                |

Los controles aceptan clic desde que se ven al 50 %. Los datos se leen antes de abrir: nunca aparece vacía.

## Una pieza que nace

| Capa      | Empieza | Termina | De        | A         |
|-----------|---------|---------|-----------|-----------|
| Borde     | 0       | 210 ms  | 0         | 1         |
| Lente     | 0       | 240 ms  | 0         | 1         |
| Escala    | 0       | 330 ms  | 1.10      | 1.00      |
| Tinte     | 70      | 280 ms  | 0         | 1         |
| Sombra    | 70      | 330 ms  | 0         | 1         |
| Contenido | 120     | 300 ms  | 0, difuso | 1, nítido |

Es la medida de Apple comprimida a 330 ms, porque aquí se espera con un ratón en la mano **\[E\]**.

- **El contenido entra difuso:** `BlurEffect` de 6 a 0 px junto con la opacidad, solo para iconos y un título. Para una lista completa, solo opacidad.
- La escala parte de más grande, no de más chica. Es lo contrario de lo habitual y da la sensación de que se condensa.
- Todo usa `1 − (1 − t)³` dentro de su ventana. Sin rebote: esta entrada no viene de un gesto.

## Desaparecer

- **Cerrar Scout:** sin animación o 90 ms de opacidad. El usuario ya eligió y espera ver otra ventana.
- **Pieza que se va:** contenido en 90 ms, luego tinte y lente en 160. Escala de 1 a 1.04. Sombra primero, para que no quede una mancha.
- **Al elegir un resultado:** un destello del acento de 80 ms en la fila confirma la elección, como el menú de macOS. Se ve mientras la ventana se va, no la retrasa.

## Casos difíciles

- **Abrir y cerrar rápido.** La entrada se corta y sale desde el valor actual.
- **Animar la opacidad del grupo.** Con lente, media opacidad deja ver el fondo real y el doblado a la vez, y se ven dos copias. Anima `lens` y tinte dentro del sombreador, con cobertura fija en 1.
- **Primer cuadro frío.** Si el sombreador no está listo, muestra el tinte liso y no animes después: un cambio tardío se ve como un fallo.
- **Menos movimiento.** Todo en un fundido de 80 ms.

## Orden para implementarlo

1.  Propiedad `Lens` de 0 a 1 en el efecto, con la guía de [Lente](02-lente.md).
2.  Entrada corta al abrir, contada desde el primer cuadro.
3.  Entrada larga para avisos y botones.
4.  Destello al elegir.

## Cómo comprobarlo

- Graba a 144 cuadros la apertura: en el primer cuadro visible se lee el texto con 4.5:1.
- Escribe una letra en el mismo instante que el atajo: aparece, y la entrada termina de golpe.
- En ningún cuadro se ven dos copias del fondo.
