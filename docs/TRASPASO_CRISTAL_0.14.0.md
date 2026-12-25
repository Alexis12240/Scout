# Traspaso del cristal de Scout 0.14.0

Para quien continúa sin haber visto el trabajo previo. Fecha: 25 de diciembre de 2026. `ESTADO_ACTUAL.md` y `DISENO_SCOUT.md` tienen el detalle; este archivo manda en lo pendiente.

**El motor no está terminado.** Las etapas 1, 2 y 5 de la guía están en el código, sin el visto bueno de Alexis; la 3 y la 4 están a medias; la 6 no se ha empezado.

## Dónde está todo

| Rama | Qué es |
|---|---|
| `feature/scout-0.14.0-clean` | La buena. Cada subida se compila sola en GitHub. Continúa aquí. |
| `feature/scout-0.14.0-backend` | Trabajo del back end, sin integrar. |
| `experimental/arrastre-panel-0.14.0` | **Solo en la laptop**, commit `10d48e3`. Seis modos para medir el arrastre. Sin probar: no la mezcles entera. |
| `claude/project-thread-x4v9hr` | Igual que la buena más pasos temporales de CI que lanzan Scout y sacan fotos. No la mezcles. |

En la laptop, la copia local de `feature/scout-0.14.0-clean` tiene dos commits sin subir: `197fae0` (dibuja las primeras filas una a una) y `b48c0c3` (cifra de arrastre en la documentación). Trae los cambios de GitHub con `git merge` y conserva esos dos después de revisarlos.

La rama local antigua `feature/scout-0.14.0` tiene una ruta personal en su historial: **no se sube nunca**.

## Compilar y probar

```powershell
dotnet build Scout.slnx -c Release                          # todo
dotnet run --project tests/Scout.Material.Checks -c Release # una suite
dotnet run --project tools/Scout.ChecksRunner -c Release    # las portables
.\tools\Get-ScoutPreview.ps1 -Branch feature/scout-0.14.0-clean   # baja la compilada a C:\ScoutBuilds\nube
Scout.exe --data-directory C:\ruta\de\prueba                 # perfil aislado
```

- Compila `Scout.App` antes de `Material`: la suite lee `Scout.dll`.
- No borres `C:\ScoutBuilds\runtime-0.13.36`: las vistas previas enlazan sus modelos.
- Scout se oculta de las capturas. `F8` lo hace visible 30 s, pero en ese rato **la lente no está activa**.
- Los `.ps` son el HLSL de su `.cs` compilado con `D3DCompile`, `ps_3_0`, nivel 3. Si cambias el texto, recompila el `.ps`; `Material` los compara.

## Reglas de Alexis

- Fondo siempre vivo y a resolución completa: nunca una imagen congelada, tampoco al arrastrar o sin foco.
- Barra, reproductor y resultados siempre oscuros, también con Windows en claro.
- La barra es una cápsula y conserva mascota (con su animación y su halo), reproducción, micrófono, ajustes y cerrar.
- El asistente no cambia. Sin anillo de avance alrededor de la mascota.
- Las pruebas no tocan `%LOCALAPPDATA%\Scout`. El repositorio es público: revisa cada subida; nada de datos personales, voz, modelos, registros o capturas.
- Commits a nombre de Alexis, sin coautoría de herramientas.

## La guía frente al código

| Etapa | Estado | Aplicado | Falta |
|---|---|---|---|
| 1. El parecido | Hecha | Gris 24 en barra y paneles: 83 % tras el texto de la barra y cristal limpio abajo, 74 % parejo en el panel. La guía pedía negro puro arriba; Alexis lo rechazó al verlo. Además, rellenos blancos translúcidos, sin pulido ni destello en la barra y las islas | El actualizador conserva la capa de pulido |
| 2. La orilla | Hecha | Curva de la lente, línea oscura a los lados y luz abajo | Revisar en pantalla la línea tenue de arriba (alfa 0,18), añadida para verla sobre negro; la guía pedía ninguna |
| 3. Una sola fórmula | **A medias** | Cápsula, separación de 12, sombra, y misma fórmula en reposo y en fusión | El texto HLSL está **duplicado** en `LiquidGlassEffect.cs` y `LiquidFusionEffect.cs`. El degradado sigue siendo un pincel vertical: **faltan los lados claros** que siguen el contorno. No existe `GlassFrame`, la descripción única por cuadro: los datos siguen repartidos entre `MainWindow.Windowing.cs` y `ApplyBackdrop` |
| 4. Respuesta | **A medias** | Desenfoque de 3 a 5 al escribir (la guía pedía de 0,6 a 2; se leía el texto de atrás), luz al pulsar botones, menú que nace y vuelve a su botón, submenús | Tabla única de movimiento, luz del toque en la isla entera, tres niveles de movimiento, filas del menú que se aclaran desde borrosas, botón que se funde en el menú, sombra del menú que crece, entrada de la lente al abrir, cursor con halo |
| 5. Efectos y widgets | Hecha | Luz al escribir y al responder («La orilla»). La de buscar se quitó: Alexis la vio redundante con la mascota, anillo en actualizador, instalador y Almacenamiento, ventana de widgets (`Mayús+F4`) | Widgets sin probar con música. «La orilla» solo se encendió a mano |
| 6. El resto de la casa | **Sin empezar** | Solo el anillo de avance | Ajustes, bandeja, diálogos, rediseño del instalador y del actualizador |

## Pendientes, en orden

1. **Que Alexis vea en su pantalla lo corregido después de `7eb1ba8`.** Nada de esto se ha visto en la laptop:
   - La barra y el panel son el mismo cristal (`BarGlassStops` y `PanelGlassAlpha` en `LiquidVisuals.cs`). El ajuste `BackdropTint` del perfil, si pasa de 60, y `LiquidLegibility`, con fondos claros, suben el tinte.
   - El desenfoque del panel pasa de 4 a 8 y usa 32 muestras en vez de 16 (`LiquidGlass.ps`, `LiquidFusion.ps`). **Mide que no baje los cuadros.**
   - Al responder, la luz respira mientras una etapa tarda y se apaga a los 8 s sin avance. Antes se quedaba quieta.
   - La fila bajo el ratón (`RowHoverBrush`, 4 %) ya no parece otra fila seleccionada (`SelectionBrush`, 16 %).
   - Menús casi opacos (`MenuGlassAlpha`), línea tenue arriba en la barra, y Escape devuelve el foco al buscador.
2. **Arrastre con el panel abierto:** 74 cuadros/s en una pantalla de 144. Ver abajo.
3. **Etapa 3:** un solo texto HLSL para reposo y fusión, `GlassFrame` y los lados claros del degradado.
4. **Etapa 4:** tabla única de movimiento primero; después la luz del toque y el resto de la fila.
5. **Etapa 6:** ajustes, bandeja, diálogos, instalador y actualizador.
6. Widgets con música real, accesos web y «La orilla» con una respuesta semántica real.
7. Suite `Startup`: falla con «Parameter count mismatch» desde antes del rediseño, porque `CreateAdapter` cambió de parámetros.

## El arrastre

Laptop con RTX 3060 y 144 Hz, 5 pasadas alternadas, medianas:

| | Antes del rediseño | `7eb1ba8` |
|---|---|---|
| Barra sola | 141 cuadros/s | 139 |
| Panel abierto | 75 | 74 |
| Ventana visible al arrancar | 928 ms | 939 ms |
| Cuadro más largo al arrancar | 86 ms | 76 ms |

Además, el fondo del cristal aparece desfasado cerca de la mitad de los refrescos, hasta unos 15 px. Se midió sobre el código anterior y con Scout visible para capturas, lo que podría influir.

**Descartado**
- Esperar el cuadro con un temporizador más preciso: no ayudó y se revirtió.
- Un `NOPRESENT` por cada movimiento: hay de 0 a 2 por arrastre, con 168 a 300 movimientos.
- La refracción: quitarla no cambia nada.
- Mover la ventana un cuadro después: 84 cuadros/s, pero el fondo se desfasa hasta 41 px.

**Ayuda, pero no basta:** evitar que WPF apague el dibujo al mover la ventana sube de 73 a 83. Es parte de la causa, no toda.

**Siguiente paso:** medir los seis modos de la rama experimental (`SCOUT_DRAG_TEST`), unos 30 minutos sin tocar la laptop. Ninguno se ha ejecutado todavía. La compilación está en `C:\ScoutBuilds\prueba-arrastre-7eb1ba8`: `SCOUT_DRAG_TEST=A` (hasta `F`) y `--data-directory` con una carpeta temporal. Para medir, en `tools/evaluation/arrastre` de esa rama: `dotnet build -c Release` en `hook`, `driver` y `vigia`, y `SCOUT_BUILD=<compilación> bash todo.sh` desde Git Bash.

| Modo | Qué hace |
|---|---|
| A | Como hoy |
| B | Solo redibuja, sin mover la ventana |
| C | Solo mueve, sin redibujar |
| D | Como hoy, con el contenido del panel oculto |
| E | Sin el aviso con el que WPF apaga el dibujo |
| F | La ventana ocupa el monitor y solo se mueven las islas |

F es la candidata a arreglar a la vez los cuadros y el desfase. Vuelve al modo de hoy con widgets, web o vista previa nativa abiertos, o al tocar otro monitor. Riesgo: que un navegador pause el video de detrás al creerse tapado.

## Qué se probó de verdad

- **En la laptop, `7eb1ba8`:** cifras de arriba; resplandores al escribir y al buscar; menús y submenús con teclado y ratón; abrir y cerrar widgets, volumen y brillo; lectura sobre blanco, negro, texto y video.
- **En un Windows de la nube, sin tarjeta gráfica:** compilación, arranque y cierre, posición de widgets y submenús, y las suites `Material`, `Layout`, `Theme`, `Navigation`, `LauncherState`, `Preferences`, `Localization`, `ActionPanel`, `Widgets`, `LauncherQol`, `Html` y `Setup.Ui`.
- **Sin probar:** música real, accesos web, respuesta semántica real, motor de voz, varios monitores y otras escalas de pantalla.
