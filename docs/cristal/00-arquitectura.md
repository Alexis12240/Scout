# Arquitectura del motor

El mapa: qué piezas tiene el cristal de Scout, qué hace cada una en un cuadro, quién depende de quién y por dónde empezar.

## En una frase

Scout mira el escritorio, decide cómo proteger el texto, y dibuja unas islas de cristal cuya forma, luz y grosor salen de **una sola descripción por cuadro**.

## A dónde vamos

La meta es el aspecto de Spotlight y Siri AI de 2026: negro arriba para leer, cristal limpio abajo, una línea de luz en la orilla. Está en [La meta](19-meta.md) y **manda sobre las demás guías**. La barra es una cápsula, siempre oscura, con la mascota y los cuatro iconos que ya tiene. El video de 2025 explica cómo funciona el material; las capturas de 2026 dicen cómo se tiene que ver.

![La meta con las medidas de Scout, calculada](img/g02-meta-completa.jpg)

*La meta con las medidas de Scout, calculada*

## Lo que hay y lo que falta

| Pieza                              | Estado en Scout                | Trabajo                                             |
|------------------------------------|--------------------------------|-----------------------------------------------------|
| Captura del escritorio en vivo     | hecho                          | ninguno                                             |
| Medir el fondo y proteger el texto | hecho                          | falta el tope para la ventana de widgets            |
| Forma y fusión de islas            | hecho                          | ajustar para que coincida con el reposo             |
| Lente                              | hecho, con otra curva          | cambiar la fórmula                                  |
| Tinte                              | hecho, con un degradado tímido | llevarlo al extremo en la barra, parejo en el panel |
| Borde                              | hecho, parejo                  | línea oscura y luz abajo                            |
| Rellenos de botones y filas        | sólidos                        | cinco pinceles translúcidos                         |
| Sombra                             | corta, ya reacciona al fondo   | ajustar, luego color                                |
| Menú desde el panel                | hecho                          | difuminar filas, fundir el botón                    |
| Perillas y segmentos               | hecho, coincide con Apple      | ninguno                                             |
| Tabla de movimiento                | dos juegos que no coinciden    | unir                                                |
| Luz del toque en la isla           | falta                          | nueva                                               |
| Tres niveles de movimiento         | falta                          | nueva                                               |
| Ventana de widgets                 | falta; sus piezas ya existen   | nueva                                               |

**No es un motor nuevo.** Dos tercios existen. Lo que falta es que todas las piezas lean los mismos datos.

## El problema de fondo

Hoy el cristal se dibuja de dos maneras. En reposo, cada isla apila seis capas de WPF. En movimiento, `LiquidFusion` dibuja las tres en una pasada con sus propias fórmulas. Un cruce de 50 y 120 ms tapa la diferencia.

Cada mejora hay que hacerla dos veces, y si una se queda atrás, se nota al terminar cada animación. **Por eso el primer paso es compartir las fórmulas.**

## Los datos de un cuadro

Todo sale de aquí. Las islas y la fusión leen lo mismo:

``` csharp
readonly record struct GlassFrame(
    IslandGlass Bar, IslandGlass Player, IslandGlass Panel,
    Vector Light,           // dirección, igual para todas
    Point Touch, double TouchPower,
    GlassMode Mode);        // normal, sin foco, contraste alto...

readonly record struct IslandGlass(
    IslandPose Pose,        // forma: ya existe
    TintKind Kind,          // negro en degradado, o gris parejo
    double TintAlpha, double ClearCap,   // opacidad del gris, tope de lo claro
    double Busy,            // sombra
    double Thickness,       // desenfoque, sombra y resplandor
    double Blur,            // 0.6, 2 o 4 px
    double Lens);           // 0 a 1, para aparecer
```

Es una propuesta de forma, no código probado. Lo importante: **nadie más decide colores, fuerzas ni tiempos.**

## El orden de un cuadro

    1. Escritorio     ¿cambió la imagen de atrás?        hilo de captura
    2. Medir          percentiles, media, ocupado        cada 48 ms como máximo
    3. Decidir        opacidad, desenfoque, sombra       con sus tiempos
    4. Mover          resortes, formas, toque, luz       con el tiempo real
    5. Armar          un GlassFrame
    6. Dibujar        sombra → lente → tinte → luz → borde
    7. Contenido      texto y filas encima

- **1 y 2 no esperan a 6.** Si la captura llega tarde, se dibuja con la anterior.
- **3 va antes de 4**, para que una isla nazca ya con su opacidad final.
- **Si nada cambió en 1, 3 y 4, no se dibuja.** En reposo el costo es cero.
- Durante el arrastre, 3 se congela y 4 solo mueve.

Dónde vive hoy cada paso **\[C\]**:

| Paso | Archivo                                                                                    |
|------|--------------------------------------------------------------------------------------------|
| 1    | `DesktopFrameStream.cs`, `LiquidBackdropCapture.cs`                                        |
| 2    | `SampleBackdrop` y `GlassContrast.cs`                                                      |
| 3    | `LiquidLegibility.cs`, `MainWindow.Legibility.cs`                                          |
| 4    | `LiquidIslandMotion.cs`, `MainWindow.Windowing.cs`, `LiquidMenuMorph.cs`, `LiquidPress.cs` |
| 5    | repartido entre `MainWindow.Windowing.cs` y `ApplyBackdrop`                                |
| 6    | `LiquidGlassEffect.cs`, `LiquidFusionEffect.cs`, `ContactShadow.cs`, `LiquidVisuals.cs`    |
| 7    | `MainWindow.xaml`                                                                          |

## Quién depende de quién

    apple-2026, video y 18 fuentes ─→ 19 meta ─→ todas

    01 capas ─┬→ 02 lente ─┬→ 07 grosor ─→ 08 forma y fusión
              ├→ 03 borde ─┤                     │
              ├→ 04 sombra ┤                     ├→ 09 aparecer
              └→ 05 tinte ─┴→ 06 adaptación      ├→ 11 menús
                                                 └→ 12 toque
    10 movimiento ─→ 09, 11, 12, 13, 22 efectos
    20 tintes en controles ─→ 21 mapa de la interfaz
    15 estados y 17 comprobación ─→ se aplican a cada paso

## Por dónde empezar

Cada etapa deja Scout mejor que antes y se puede publicar sola.

| Etapa                            | Qué se hace                                                                                                  | Guías                                                                              | Se nota en                                                   |
|----------------------------------|--------------------------------------------------------------------------------------------------------------|------------------------------------------------------------------------------------|--------------------------------------------------------------|
| **1. El parecido**               | nueve paradas negras en la barra, gris 24 en el panel, pinceles `Glass…`, quitar pulido y destello           | [19](19-meta.md), [05](05-tinte.md), [20](20-tintes-controles.md)                  | ya se reconoce como Spotlight                                |
| **2. La orilla**                 | curva de la lente, línea oscura y luz abajo                                                                  | [02](02-lente.md), [03](03-borde.md)                                               | se ve a cristal                                              |
| **3. Una sola fórmula**          | reposo y fusión comparten texto HLSL; el degradado pasa al sombreador con los lados claros; cápsula y sombra | [01](01-capas.md), [04](04-sombra.md), [07](07-grosor.md), [08](08-forma.md)       | sin salto al terminar de moverse                             |
| **4. Respuesta**                 | desenfoque al escribir, tabla de movimiento, luz del toque, menús                                            | [06](06-adaptacion.md), [09](09-aparicion.md) a [13](13-desplazamiento.md)         | se siente vivo                                               |
| **5. Los efectos y los widgets** | luz al escribir, al buscar y al responder, anillo de avance, ventana de widgets                              | [22](22-efectos.md), [19](19-meta.md)                                              | Scout avisa lo que hace y tiene su propia ventana de widgets |
| **6. El resto de la casa**       | ajustes, bandeja, diálogos, actualizador, instalador                                                         | [21](21-mapa.md), [22](22-efectos.md), [23](23-instalador.md), [15](15-estados.md) | todo parece de la misma familia                              |

**La etapa 1 es la que más cambia por menos trabajo.** Son pinceles, no sombreadores.

El arrastre va por separado. No depende de la estética: está en el [Anexo técnico](16-tecnico.md).

## Qué guía abrir

| Si vas a…                              | Abre                                                                                             |
|----------------------------------------|--------------------------------------------------------------------------------------------------|
| Saber cómo se tiene que ver            | [La meta](19-meta.md)                                                                            |
| Rediseñar una pantalla                 | [El mapa](21-mapa.md) y [Tintes en controles](20-tintes-controles.md)                            |
| Añadir un efecto                       | [Efectos puntuales](22-efectos.md)                                                               |
| Tocar el instalador o el desinstalador | [Instalador y desinstalador](23-instalador.md)                                                   |
| Tocar el sombreador                    | [01](01-capas.md), [02](02-lente.md), [03](03-borde.md)                                          |
| Cambiar un color o una opacidad        | [05](05-tinte.md), [06](06-adaptacion.md)                                                        |
| Arreglar algo que no se lee            | [06](06-adaptacion.md), luego [05](05-tinte.md)                                                  |
| Animar cualquier cosa                  | [10](10-movimiento.md)                                                                           |
| Hacer un control nuevo                 | [14](14-composicion.md), [12](12-toque.md)                                                       |
| Tocar un menú                          | [11](11-menus.md)                                                                                |
| Cambiar la lista de resultados         | [13](13-desplazamiento.md), [14](14-composicion.md)                                              |
| Revisar antes de publicar              | [15](15-estados.md), [17](17-pruebas.md)                                                         |
| Saber de dónde sale un número          | [Apple en 2026](apple-2026.md), [El video de 2025](video-219.md), [Otras fuentes](18-fuentes.md) |

## Cómo leer las marcas

- ****\[M\]**** lo medí en la imagen, o lo calculé.
- ****\[A\]**** lo dice Apple, con el minuto.
- ****\[C\]**** está en el código de Scout, versión 0.14.0.
- ****\[W\]**** está en el código de WPF.
- ****\[E\]**** estimación mía. Pruébala antes de darla por buena.

Ningún código de estas guías se compiló en Scout. Las imágenes calculadas salen de una copia numérica de las fórmulas, no de la aplicación.
