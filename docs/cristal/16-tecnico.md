# Anexo técnico

Solo lo necesario para que lo anterior se vea fluido: cuánto tiempo hay, dónde se gasta y por qué el arrastre pierde cuadros.

## El presupuesto

A 144 Hz hay 6.9 ms por cuadro. Reparto recomendado **\[E\]**:

| Trabajo                         | Límite |
|---------------------------------|--------|
| Lógica y resortes en C#         | 0.5 ms |
| Diseño y árbol visual de WPF    | 1.5 ms |
| Copia del escritorio, si cambió | 1.0 ms |
| Desenfoque del panel            | 0.8 ms |
| Sombreador de las tres islas    | 1.0 ms |
| Margen                          | 2.1 ms |

Nada de esto está medido en tu equipo. Mide antes de optimizar.

## Dónde ahorrar sin que se note

1.  **Desenfoca a mitad de tamaño.** El artículo de Intel mide unas seis veces menos costo con casi la misma imagen, y avisa que por debajo de un filtro de 7 × 7 no compensa ([comparación de desenfoques](https://intel.com/content/www/us/en/developer/articles/technical/an-investigation-of-fast-real-time-gpu-based-image-blur-algorithms.html)). El de la barra es menor: hazlo a tamaño real.
2.  **Dibuja solo cuando cambia algo.** Sin movimiento detrás ni animación, cero cuadros.
3.  **Sombra con fórmula,** no con `DropShadowEffect`. Hay una aproximación buena para rectángulos redondeados ([Raph Levien](https://raphlinus.github.io/graphics/2020/04/21/blurred-rounded-rects.html)). Con el campo de distancia ya calculado, la de [Sombra](04-sombra.md) cuesta aún menos.
4.  **Junta en una pasada** lente, tinte, luz y borde.
5.  **Si falta tiempo,** baja primero las muestras de desenfoque, luego la dispersión, luego la lente. El tinte y el contraste, nunca.

## El arrastre

**Lo que pasa.** Al arrastrar, Scout baja de 144 a unos 100 cuadros con la barra sola, y a 72 con el panel abierto. Son datos del propio proyecto.

**Una causa probable, leída en el código de WPF 10** **\[W\]**. Cada vez que la ventana se mueve de verdad:

1.  Con el aviso de que va a moverse, WPF apaga el dibujo de esa ventana y espera a que se cumpla.
2.  Con el aviso de que ya se movió, lo vuelve a encender, pero eso cuenta desde el siguiente cuadro enviado.
3.  Mientras está apagado, el cuadro pendiente no se presenta, y WPF espera al siguiente refresco.

Como Scout mueve la ventana justo después de enviar un cuadro, se perdería cerca de uno de cada dos. **72 es exactamente la mitad de 144.** Explicaría además por qué afinar el temporizador no ayudó: el cuadro no llega tarde, se descarta.

**Es una deducción de la lectura, no una medida.** Hay que confirmarla primero.

**Cómo confirmarlo.** Graba una traza de Windows con el proveedor `Microsoft-Windows-WPF` durante un arrastre. Busca los avisos de presentación con resultado `NOPRESENT`. Si aparece cerca de uno por movimiento, es esto.

**Si se confirma, tres salidas:**

| Opción                                    | Qué hace                                                  | Riesgo                                                                           |
|-------------------------------------------|-----------------------------------------------------------|----------------------------------------------------------------------------------|
| Mover después de presentar                | un movimiento por cuadro ya mostrado                      | la ventana va un cuadro detrás del ratón                                         |
| Interceptar el aviso de movimiento        | evita que WPF apague el dibujo si solo cambia la posición | se pierde la sincronía entre contenido y ventana; hay que probar que no tiemble  |
| Ventana fija y grande durante el arrastre | la ventana no se mueve; se mueven las islas dentro        | gasta más memoria y los clics en lo transparente siguen bloqueados mientras dura |

Prueba en ese orden. La tercera es la más segura para que el cristal y su fondo vayan juntos.

**Mientras tanto,** durante el arrastre congela el tinte del panel, la luz del ratón y los efectos puntuales. Son cambios que nadie mira mientras mueve la ventana.

## Dos cosas que se ven y no son de rendimiento

- **Clics en los huecos.** Entre islas no pasan a la ventana de atrás. Afecta más si se agranda el margen para la sombra.
- **Varios monitores y escalas.** Sin probar en el proyecto. La lente, el borde y la sombra dependen de píxeles físicos: es donde primero se notará.

## Cómo comprobarlo

- Tiempos de cuadro en percentil 95, no promedio, en: reposo con video detrás, apertura del panel, escritura rápida, desplazamiento y arrastre.
- En reposo sin cambios detrás: 0 cuadros en 10 s.
- Antes y después de cada guía, los mismos cinco números.
