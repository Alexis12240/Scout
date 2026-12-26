# Borde y luz

El borde es una línea de luz de 1 a 2 px. Es casi lo único que dibuja al cristal sobre negro, y lo primero que delata a un cristal falso cuando es parejo.

> **Corregida para la meta de 2026.** Apple añadió una orilla oscura y brillos más fuertes **\[A, 102, 22:50\]**. En Spotlight y Siri la luz viene de arriba: el arco de abajo brilla, el de arriba queda apagado por el negro. **Los dos arcos siguen vivos**; lo que cambia es que la luz es vertical y que debajo de ella hay una línea oscura.

## Lo que hay que lograr

- **Dos arcos opuestos.** Uno del lado de la luz y otro enfrente, a 180° **\[M 0:46 a 0:51\]**. En la barra solo se ve el de abajo; en el panel, los dos: 0.62 abajo y 0.30 arriba **\[M, tus capturas\]**.
- **Una línea oscura en los lados,** de 1 px o menos, con la luz pegada por dentro. En 2026 baja de 236 a 176 **\[M, 102, 22:45\]**.
- **La línea no llena.** Por dentro, el fondo no cambia **\[M 6:27\]**.
- **Toma color.** Aclara lo que tiene debajo **\[M 6:32\]**.
- **Un solo lado con resplandor.** En negro, la parte de abajo a la izquierda tiene línea y luz hacia dentro; la de arriba, solo línea **\[M 11:13\]**.

> **Imagen de terceros no incluida.** Borde de Apple sobre negro. WWDC25, sesión 219, minuto 11:13.

## Cómo está en Scout

Hay tres cosas dibujando el borde a la vez **\[C\]**:

| Pieza                 | Qué hace                                                                                                          |
|-----------------------|-------------------------------------------------------------------------------------------------------------------|
| `LiquidRelief`        | mapa de 4 px en CPU: `exp(−1.65·d)·(0.45 + 0.55·abs(luz))` más una banda, opacidad máxima 0.26, luz (0.55, ∓0.83) |
| Brillo del sombreador | Fresnel y un destello que sigue al ratón en horizontal                                                            |
| `LiquidShineLayer`    | óvalo tenue en el borde inferior, alfa 14 en oscuro y 20 en claro                                                 |

Problemas visibles:

- **El borde nunca baja de 45 %.** El `0.45 +` deja una línea en todo el contorno, y los dos arcos se pierden.
- **La luz cambia de lado.** En la mitad izquierda usa 0.55 y en la derecha −0.55. Así las cuatro esquinas quedan simétricas y no hay una dirección de luz.
- **Pinta blanco encima,** así que no toma el color del fondo.
- **Tarda en seguir al tamaño.** El mapa se rehace 55 ms después de cambiar, y por eso el movimiento usa otro dibujo.

![Borde calculado: Scout hoy y propuesta](img/c06-borde-sobre-negro.jpg)

*Borde calculado: Scout hoy y propuesta*

Cálculo sobre fondo 8, en una isla de 190 × 74:

| Punto           | Scout hoy | Propuesta | Apple, 11:13 |
|-----------------|-----------|-----------|--------------|
| Interior        | 11        | 17        | 16           |
| Línea de arriba | 110       | 78        | 68           |
| Línea de abajo  | 114       | 103       | 90           |
| Lado izquierdo  | 50        | 67        | 47           |

Las columnas de Scout y propuesta son cálculo mío con las fórmulas, no capturas.

## La fórmula

``` hlsl
// n.y positivo hacia abajo; dep en píxeles hacia adentro
float osc = exp(-pow((dep - 0.35) / 0.45, 2)) * saturate(1 - 1.6 * max(-n.y, 0)) * (1 - n.y * n.y);
c *= 1 - 0.8 * osc;                                                  // línea oscura, lados
float abajo  = 0.62 * exp(-pow((dep - 0.7) / 0.45, 2)) * pow(saturate( n.y), 1.4);
float arriba = topGain * exp(-pow((dep - 0.6) / 0.4, 2)) * pow(saturate(-n.y), 2);
float lados  = 0.16 * exp(-pow((dep - 1.3) / 0.5, 2)) * (1 - abs(n.y));
c = 1 - (1 - c) * (1 - saturate((abajo + arriba + lados) * lineGain));
```

| Constante            | Barra y ventana de widgets | Panel y reproductor |
|----------------------|----------------------------|---------------------|
| `topGain`            | 0                          | 0.30                |
| `lineGain` en reposo | 1                          | 1                   |

La primera versión usaba un solo eje inclinado, con 0.34 en oscuro y luz hacia adentro. Sirve todavía para perillas y piezas sueltas, donde el cristal es claro. La tabla de arriba y la imagen son de esa versión.

`dep` va en píxeles físicos: la línea mide lo mismo a cualquier escala. En pantallas al 200 % usa 1.2 y 1.1.

## Dirección de la luz

**Vertical, desde arriba:** `L = (0, −1)`. Es la de Spotlight y Siri en tus capturas y en el keynote de 2026. Scout usa hoy `(0.55, −0.83)`, que era la del video de 2025. No importa tanto cuál sea como que **todas las piezas usen la misma**.

La imagen compara tres ángulos con la fórmula anterior.

![El mismo cristal con tres ángulos de luz](img/c07-angulo-de-la-luz.jpg)

*El mismo cristal con tres ángulos de luz*

**El ratón mueve la luz un poco.** Hoy desplaza el destello en horizontal. Propongo girar `L` completa:

``` csharp
// x: 0 a 1 sobre la isla
double angle = BaseAngle + (x - 0.5) * 24 * Math.PI / 180;   // ±12 grados
```

- En la fórmula nueva, girar la luz es girar `n` antes de usarla.
- Suaviza el ángulo con una constante de 0.12 s. Nada de saltos.
- Todas las islas reciben el mismo ángulo, aunque el ratón esté en una.
- ±12° es estimación **\[E\]**. Con más, el borde llama la atención al escribir.

**Al abrir Scout,** la luz recorre el contorno: el ángulo empieza 70° atrás y llega a su sitio en 0.45 s, con el mismo tiempo que la aparición. Es la versión corta de lo que Apple describe al desbloquear **\[A 11:04\]**. Una vez por apertura, nunca en bucle.

## Estados

| Estado         | `lineGain`  | Otros                                         |
|----------------|-------------|-----------------------------------------------|
| Reposo         | base        |                                               |
| Puntero encima | base × 1.15 |                                               |
| Presionado     | base × 1.5  | sube junto con el resplandor                  |
| Sin foco       | base × 0.6  | la línea oscura se queda                      |
| Contraste alto | 0           | línea sólida de 2 px con el color del sistema |

Los factores son estimación **\[E\]**.

## Casos difíciles

- **Fondo blanco.** Aclarar blanco no se ve. Ahí el borde lo da la sombra, no la luz. No subas `lineGain` para compensar.
- **Fondo negro.** El borde es todo lo que hay. La barra se ve como un trazo de luz abajo y nada más, igual que en Apple. Si parece un agujero, sube `lineGain` a 1.3 solo cuando la media del fondo esté por debajo de 20.
- **Lados rectos.** En una barra larga, todo el lado superior tiene la misma normal y brilla parejo. Apple tiene lo mismo en 11:13. El movimiento lo dan las esquinas.
- **Islas unidas.** Usa la normal del campo unido. Dentro del cuello no debe quedar línea.
- **Línea quebrada.** Si se ve escalonada en las curvas, el fallo es calcular `dep` por separado del recorte. Usa la misma `d` para los dos.

## Orden para implementarlo

1.  Añade la línea oscura y las luces al sombreador y pon `LiquidReliefLayer` en 0 en la misma versión.
2.  Quita el destello `glint` del sombreador.
3.  Gira la luz con el ratón y elimina `LiquidShineLayer`.
4.  Copia a `LiquidFusion`, que hoy usa `(0.45 + 0.55·abs)·0.34` y la luz (−0.55, 0.83): es el mismo eje, cambia solo la forma del arco.
5.  Recorrido de la luz al abrir.

## Cómo comprobarlo

- **Arcos.** Sobre gris 128, en el panel: el máximo está abajo, el segundo arriba, y los lados se leen como línea oscura con un hilo claro por dentro.
- **Interior.** A 12 px de la orilla, encender y apagar el borde no cambia nada en más de 3 niveles.
- **Color.** Sobre amarillo puro, el canal azul de la línea queda por debajo del rojo en al menos 40 niveles.
- **Blanco.** Sobre blanco, la barra se separa por la línea oscura de los lados, no por la sombra.
