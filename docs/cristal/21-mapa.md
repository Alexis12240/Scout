# Mapa de toda la interfaz

Dónde va cada cristal y cada tinte, pantalla por pantalla, partiendo del código de Scout 0.14.0. Cada fila dice qué hay hoy, qué cambiar y con qué guía.

**En una frase:** solo flota y es de cristal lo que está sobre el escritorio; lo que ocupa una ventana completa es sólido, con el mismo orden de colores.

## Cuatro materiales y ninguno más

| Material                   | Qué es                          | Dónde                                                      |
|----------------------------|---------------------------------|------------------------------------------------------------|
| **A. Negro en degradado**  | La [meta](19-meta.md)           | Barra, ventana de widgets                                  |
| **B. Gris 24 al 74 %**     | Cristal parejo para listas      | Resultados, reproductor, menús dentro de Scout             |
| **C. Acrílico de Windows** | Lo pone el sistema, casi gratis | Bandeja, diálogos, ajustes                                 |
| **D. Sólido**              | `SurfaceBrush`                  | Instalador, y todo lo anterior cuando no hay transparencia |

Lente y captura del escritorio solo en A y B, y nunca en más de tres superficies a la vez. Es también la regla que cuida el rendimiento.

## 1. Barra

`MainWindow.xaml`, `BarIsland` **\[C\]**. Prioridad: **primera**.

| Pieza                                     | Hoy                           | Cambio                                                                                           | Guía                             |
|-------------------------------------------|-------------------------------|--------------------------------------------------------------------------------------------------|----------------------------------|
| Superficie                                | Degradado de 89 a 42 %        | Material A                                                                                       | [Meta](19-meta.md)               |
| `LiquidPolishLayer`, `LiquidShineLayer`   | Dos capas de brillo           | Quitarlas; la luz va en la orilla                                                                | [Borde](03-borde.md)             |
| Forma                                     | Esquina de 19                 | Cápsula, 37. Relleno lateral `14,0,18,0`                                                         | [Meta](19-meta.md)               |
| Texto de ayuda                            | `Muted`                       | Blanco al 60 %                                                                                   | [Meta](19-meta.md)               |
| Reproducción, micrófono, ajustes y cerrar | Fondo sólido al pasar encima  | **Se quedan los cuatro,** en su orden. Nivel callado, círculo de 32                              | [Tintes](20-tintes-controles.md) |
| Micrófono dictando                        | Icono                         | Relleno blanco 25 %, punto rojo                                                                  | [Tintes](20-tintes-controles.md) |
| Selector de modo                          | `ComboBox` común              | Botón callado con menú de material B                                                             | [Menús](11-menus.md)             |
| Mascota                                   | A color, 32 px                | **Sin cambios,** con su animación. Es la única mancha de color de la barra, sin anillo de avance | [Meta](19-meta.md)               |
| Halo de actividad (`ActivityHalo`)        | 40 px alrededor de la mascota | **Sin cambios**                                                                                  | [Meta](19-meta.md)               |

## 2. Reproductor

`Glass/NowPlayingBar.xaml` **\[C\]**.

| Pieza      | Hoy                        | Cambio                                     | Guía                             |
|------------|----------------------------|--------------------------------------------|----------------------------------|
| Superficie | Cristal propio, esquina 17 | Material B, cápsula de 32                  | [Composición](14-composicion.md) |
| Controles  | Iconos                     | Blancos, nivel callado. Reproducir en 13 % | [Tintes](20-tintes-controles.md) |
| Avance     | No tiene                   | Si algún día se añade, blanco y no acento  | [Tintes](20-tintes-controles.md) |
| Portada    | A color                    | Es el color de esta pieza                  |                                  |

## 3. Resultados

`ResultsIsland` **\[C\]**. Prioridad: **primera**, junto con la barra.

| Pieza                  | Hoy                                       | Cambio                                                   | Guía                                   |
|------------------------|-------------------------------------------|----------------------------------------------------------|----------------------------------------|
| Superficie             | Degradado de 87 a 74 %                    | Material B, parejo                                       | [Meta](19-meta.md)                     |
| Fila seleccionada      | `SelectionBrush` sólido y borde de acento | `GlassSelected`, sin borde                               | [Tintes](20-tintes-controles.md)       |
| Fila al pasar          | `HoverBrush` sólido                       | `GlassHover`                                             | [Tintes](20-tintes-controles.md)       |
| Botón Abrir del pie    | Callado                                   | **Principal.** Es lo que hace Intro                      | [Tintes](20-tintes-controles.md)       |
| Botón Acciones y tecla | Callado, tecla sólida                     | Neutro, tecla al 10 %                                    | [Tintes](20-tintes-controles.md)       |
| Línea del pie          | `#687080` sólida                          | Blanco al 18 %                                           |                                        |
| Volumen y brillo       | `GlassControlFill`, casi invisible        | Neutro en los porcentajes, acento solo en el tramo lleno | [Toque](12-toque.md)                   |
| Interruptores en filas | Riel gris sólido                          | Riel blanco al 22 %                                      | [Tintes](20-tintes-controles.md)       |
| Orilla de la lista     | Se corta                                  | Se disuelve                                              | [Desplazamiento](13-desplazamiento.md) |
| Aviso flotante         | Icono en acento                           | Icono blanco; color solo si es error                     | [Tintes](20-tintes-controles.md)       |

Vista previa: el documento es contenido y va sobre fondo sólido (`PreviewCanvasBrush`). Los botones que flotan encima son neutros con fondo gris 24 al 74 %, sin lente.

## 4. Widgets

La ventana es nueva; lo que muestra ya existe **\[C\]**. La [meta](19-meta.md) la define completa.

| Pieza              | Hoy                                   | En la ventana                                                   |
|--------------------|---------------------------------------|-----------------------------------------------------------------|
| Superficie         | No hay ventana propia                 | Material A en toda la altura, con tope de contraste, esquina 30 |
| Reproductor        | Tira de 410 × 64                      | Portada de 84, avance en blanco, reproducir en blanco al 16 %   |
| Volumen y brillo   | Dentro de los resultados              | Tarjeta de negro al 27 %; tramo lleno en acento                 |
| Accesos web        | Página dentro del panel de resultados | Botones redondos en blanco al 15 %. La página se abre donde hoy |
| Página web abierta | Opaca                                 | Sigue opaca: el cristal solo va en el marco                     |

**El asistente no cambia.** Sigue contestando en la fila o con un aviso, como hoy.

## 5. Panel de acciones y menús

`ActionPanel.xaml` **\[C\]**.

| Pieza                           | Hoy                                           | Cambio                                                                 | Guía                             |
|---------------------------------|-----------------------------------------------|------------------------------------------------------------------------|----------------------------------|
| Superficie                      | Cristal sobre cristal, esquina 19             | Material B más cerrado, 88 %                                           | [Menús](11-menus.md)             |
| Campo de búsqueda               | `RaisedBrush` sólido con borde                | Negro al 27 %, sin borde; foco con una línea blanca al 35 %            | [Tintes](20-tintes-controles.md) |
| Fila elegida                    | Sólida, con barrita de acento y brillo arriba | `GlassSelected`. Fuera la barrita y el brillo                          | [Tintes](20-tintes-controles.md) |
| Iconos                          | En todas las filas                            | Solo donde ayuden a encontrar algo: Apple dejó de ponerlos por defecto | [Apple 2026](apple-2026.md)      |
| Quitar de favoritos             | Fila igual a las demás                        | Al final, tras una línea. Sin rojo: no borra el archivo                | [Tintes](20-tintes-controles.md) |
| Copiar y Detalles               | Seis filas sueltas                            | Dos filas que abren un submenú                                         | [Menús](11-menus.md)             |
| Acciones rápidas, desde ajustes | La misma lista, larga                         | Índice y Widgets web pasan a submenús                                  | [Menús](11-menus.md)             |

![El panel de acciones sobre los resultados, con el submenú de Copiar abierto.](img/g06-acciones-submenu.jpg)

*El panel de acciones sobre los resultados, con el submenú de Copiar abierto.*

Los menús contextuales comunes (`ContextMenu` en `App.xaml`) y las ayudas al pasar el ratón son `RaisedBrush` sólido **\[C\]**. Déjalos sólidos, con esquina 12 y sin borde gris fuerte.

## 6. Bandeja

`TrayMenu.cs` y `TrayPopup.cs` **\[C\]**.

- **Material C.** Ya lo usa y es lo correcto. No lleva lente.
- El tinte sale de `WindowMaterial.Tint`. Sube a gris 24 en oscuro para que combine con el panel.
- Iconos en blanco al 72 %, y solo en las primeras acciones.
- La primera fila, «Abrir Scout», es la única resaltada en reposo: blanco al 10 %.
- «Salir» no va en rojo. No destruye nada.
- La esquina de la ventana la pone Windows en 8; la de adentro tiene que ser 4 o menos para que no se vean dos curvas.

## 7. Ajustes

`PreferencesWindow.cs` **\[C\]**.

| Pieza                         | Hoy                                                   | Cambio                                                                                                                      |
|-------------------------------|-------------------------------------------------------|-----------------------------------------------------------------------------------------------------------------------------|
| Ventana                       | Acrílico con tinte de 30 a 85 %                       | Material C. Sigue el tema claro u oscuro                                                                                    |
| Lista de secciones            | Botones de texto; la actual lleva `AccentSoft` sólido | Sección actual con blanco al 13 % y un icono en acento. Es la excepción de Apple: las barras laterales recuperaron el color |
| Panel de la derecha           | Gris 170 al 9 %                                       | Se queda                                                                                                                    |
| Grupos de widgets             | `GlassControlFill`                                    | Neutro parejo, sin degradado                                                                                                |
| Listo                         | Principal                                             | Se queda como único principal                                                                                               |
| Buscar actualizaciones, Abrir | Sin relleno                                           | Neutros                                                                                                                     |
| Guardado                      | Etiqueta con borde                                    | Texto al 60 %, sin caja                                                                                                     |
| Almacenamiento, disco en uso  | Sin el anillo con luz                                 | El anillo con luz, en acento                                                                                                |
| Colores de acento             | Seis círculos                                         | Se quedan: ahí el color es el contenido                                                                                     |

Un control que falta: el **nivel de tinte** con vista previa, como el deslizador de Apple. Scout ya tiene `BackdropTint`; conviene que se detenga en tres puntos, Claro, Normal y Teñido, y que marque el recomendado.

## 8. Diálogos y ventanas pequeñas

`ConfirmDialog.cs`, favoritos, carpetas, accesos **\[C\]**.

- Material C, esquina de Windows.
- Confirmar es principal **solo si no destruye nada**. Hoy siempre lo es, también al limpiar archivos.
- El texto del botón dice la acción: «Mandar a la papelera», no «Confirmar».
- La equis usa la letra «×» a 20 px; cámbiala por el mismo trazo que usa el actualizador.

## 9. Actualizador

`UpdaterWindow.xaml` **\[C\]**. Ya tiene brillo, relieve y borde de cristal, pero **es una ventana opaca**: `AllowsTransparency` está apagado, así que imita cristal sin nada detrás.

| Pieza                   | Hoy                                                       | Cambio                                                                    |
|-------------------------|-----------------------------------------------------------|---------------------------------------------------------------------------|
| Ventana                 | Tinte de cristal sobre fondo sólido, tres capas de brillo | Material C de verdad, o D sin brillos. Elige una                          |
| Esquinas                | El marco es de 23 y el recorte de 16                      | La misma en los dos. Hoy no coinciden                                     |
| Fondo                   | Diagonales de `AccentSoft`                                | Quitarlas, o dejarlas solo en el instalador                               |
| Actualizar              | Principal                                                 | Se queda, único                                                           |
| Más tarde               | Sólido con borde                                          | Neutro                                                                    |
| Avance                  | Riel sólido con borde                                     | Anillo con luz mientras descarga; riel neutro sin borde si queda en línea |
| Puntos de las novedades | En acento                                                 | Blanco al 60 %. El acento se queda en el botón y el avance                |
| Cerrar al pasar encima  | Rojo de Windows                                           | Se queda: es la costumbre de Windows                                      |

## 10. Instalador y desinstalador

`src/Scout.Setup` **\[C\]**. Es un programa aparte, con su propia paleta en `VisualComponents.cs`: morado `#793DF0`, fondo en degradado, tres diagonales, brillo y borde de cristal. Tampoco usa cristal real.

**No le pongas lente ni captura.** Corre una vez, a veces en equipos sin tarjeta gráfica al día, y antes de que Scout esté instalado. Lo que sí debe compartir:

| Pieza           | Hoy                                                                      | Cambio                                                             |
|-----------------|--------------------------------------------------------------------------|--------------------------------------------------------------------|
| Fondo           | Morado con diagonales y brillo                                           | Material D: negro arriba que se abre hacia el color elegido, abajo |
| Esquinas        | El XAML dice 23, al abrir pasa a 16, y Windows 11 recorta en 8           | Sin curva propia: la pone Windows                                  |
| Botón principal | Letra blanca, esquina 12. Con cian, coral y ámbar no llega a 3:1         | Mismo nivel 1 que la app: acento elegido, letra oscura, cápsula    |
| Secundarios     | Borde de 1.2 y relleno                                                   | Neutros sin borde                                                  |
| Elegir color    | Borde de acento                                                          | Se queda                                                           |
| Avance          | Riel de 13 px; en la rama nueva ya es el anillo, con una segunda mascota | **El anillo con luz,** con la única mascota adentro                |
| Mascota         | 709 px a color                                                           | 600, y se encoge dentro del anillo al instalar                     |
| Letra           | Títulos de 53                                                            | 46 en la bienvenida, 36 al final, 30 en lo demás                   |

**El diseño completo ya está** en [Instalador y desinstalador](23-instalador.md): cada pantalla, sus estados, medidas, movimiento y orden para hacerlo. Va siempre oscuro y conserva sus dos pantallas antes de instalar, como decidiste.

### Lo que encontré de paso

Sirve para cuando toque decidir el actualizador y los canales:

- Hay **tres definiciones** del botón principal: `Theme.xaml`, `UpdaterWindow.xaml` y `ScoutInstaller.xaml`. Conviene una compartida antes de rediseñar.
- La curva 23 contra 16 está en el actualizador. En el instalador el código la corrige al abrir.
- Existen dos canales, `Stable` y `Preview`, y dos modos, avisar o manual. En ajustes se llaman de otra forma, `All` y `Stable`. Vale la pena una sola palabra para cada cosa.
- El brillo del actualizador (`LiquidRelief`, `CreatePolish`) gasta trabajo para imitar algo que el acrílico da gratis.

## Por dónde empezar

1.  **Barra y resultados.** Es lo que se ve cien veces al día.
2.  **Pinceles `Glass…`** en listas y menús. Arregla de una vez acciones, resultados y volumen.
3.  **Diálogos:** un principal que no destruya nada.
4.  **Ajustes y bandeja.** Pocos cambios.
5.  **Actualizador:** elegir material y quitar brillos.
6.  **Ventana de widgets.** Lo más nuevo; empieza por el reproductor.
7.  **Instalador y desinstalador,** con [su guía](23-instalador.md). Sus dos primeros pasos arreglan cosas que hoy no se leen y pueden ir antes.

## Cómo comprobarlo

- Una captura de cada pantalla, en fila. Se tiene que ver la misma familia: mismo negro, mismo blanco, un acento.
- En ninguna captura hay más de un botón con relleno de acento.
- Con las transparencias de Windows apagadas, A y B pasan a gris 24 sólido y nada pierde contraste.
