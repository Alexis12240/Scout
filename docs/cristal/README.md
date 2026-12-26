# Motor de cristal de Scout

Guías para llevar la interfaz de Scout al aspecto de Spotlight y Siri AI de 2026: qué hace Apple, qué hace Scout hoy y qué cambiar, con medidas y fórmulas. Copia del 25 de diciembre de 2026.

## Por dónde empezar

1. [La meta](19-meta.md). **Manda sobre las demás guías** si hay contradicción.
2. [Arquitectura del motor](00-arquitectura.md): piezas, orden de trabajo y qué guía abrir para cada tarea.
3. La guía de la pieza que vayas a tocar y, al terminar, [Comprobación](17-pruebas.md).

Son propuestas de diseño, no una descripción de lo ya implementado. El código incluido es orientativo y no está probado. Antes de cambiar algo, contrasta cada dato marcado [C] con el código actual.

## Marcas

| Marca | Significado |
|---|---|
| **[M]** | Medido en capturas o calculado con el código |
| **[A]** | Lo dice Apple, con su minuto o su página |
| **[E]** | Estimación |
| **[C]** | Está en el código de Scout |
| **[W]** | Está en el código fuente de WPF |

## Guías

| Guía | Contenido |
|---|---|
| [La meta: Spotlight y Siri AI](19-meta.md) | Barra en cápsula con tu mascota, resultados y ventana de widgets. |
| [Arquitectura del motor](00-arquitectura.md) | Piezas, orden de trabajo por cuadro y qué guía abrir. |
| [Lo que dice Apple en 2026](apple-2026.md) | Qué anunció, qué se ve en sus videos y qué no documenta, con medidas. |
| [Tintes en botones y controles](20-tintes-controles.md) | Cuándo se tiñe, con qué color y con qué prioridad. |
| [Mapa de toda la interfaz](21-mapa.md) | Dónde va cada cristal y cada tinte, del buscador al instalador. |
| [Efectos puntuales](22-efectos.md) | Pruébalos: la luz al escribir, al buscar y al responder. También el anillo. |
| [Instalador y desinstalador](23-instalador.md) | Cada pantalla, sus estados y el recorrido en movimiento. |
| [Capas](01-capas.md) | Orden, qué aporta cada una, cómo se mezclan y cómo cambian. |
| [Lente](02-lente.md) | Curva de desplazamiento, dispersión y desenfoque. |
| [Borde y luz](03-borde.md) | Orilla oscura, luz abajo y los dos arcos. |
| [Sombra](04-sombra.md) | Fuerza según el fondo, color y punto de luz. |
| [Tinte y color](05-tinte.md) | Negro en degradado, gris parejo y cuánto pide el contraste. |
| [Adaptación al fondo](06-adaptacion.md) | Medir lo de atrás, contraste y desenfoque al escribir. |
| [Tamaño y grosor](07-grosor.md) | Qué cambia entre un botón, una barra y un panel. |
| [Forma, unión y separación](08-forma.md) | Contornos, cuellos y fusión de islas. |
| [Aparecer y desaparecer](09-aparicion.md) | Encender la lente en vez de subir la opacidad. |
| [Movimiento](10-movimiento.md) | Resortes, tiempos y qué usar en cada caso. |
| [Menús](11-menus.md) | Cómo se ven las acciones, los submenús y las acciones rápidas. |
| [Toque y controles](12-toque.md) | Presión, arrastre elástico, interruptor y deslizador. |
| [Bordes al desplazar](13-desplazamiento.md) | Cómo se disuelve la lista bajo el cristal. |
| [Composición](14-composicion.md) | Esquinas, jerarquía, variantes y qué nunca hacer. |
| [Estados y accesibilidad](15-estados.md) | Sin foco, contraste alto, menos transparencia y menos movimiento. |
| [Anexo técnico](16-tecnico.md) | Lo justo de cuadros, coste y arrastre para que se vea bien. |
| [Comprobación](17-pruebas.md) | Una prueba visual por pieza, con su límite. |
| [Otras fuentes](18-fuentes.md) | Transiciones, efectos y UI/UX que le sirven a Scout. |
| [El video de 2025](video-219.md) | Meet Liquid Glass, medido en el orden del video. |

## Imágenes

Esta copia es solo texto. Donde había una imagen queda su descripción; en los fotogramas de Apple también la sesión y el minuto, cuando se conocen. Las medidas y fórmulas están completas en el texto.
