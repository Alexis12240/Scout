# Scout 0.7

## Problemas y cambios

Las capturas mostraban una app recién instalada ausente, búsquedas de configuraciones mezcladas con código, cristal poco visible y una ventana completa incluso antes de escribir.

- Detección de apps: fuentes de Inicio y Escritorio por usuario/equipo y catálogo de aplicaciones del Shell mediante COM en un hilo STA de fondo. Accesos directos preferidos al deduplicar títulos para conservar su destino e icono nativo. Vigilancia independiente del índice de archivos/semántica, debounce, comprobación al abrir y revisión cada minuto mientras está visible. Las actualizaciones no cambian los resultados de una consulta semántica ya mostrada. Diagnóstico con número de apps, última revisión y error de exploración.
- Iconos de AppsFolder mediante IShellItemImageFactory, a 64 px; cada objeto nativo e imagen se libera. Mantiene las rutas de extracción anteriores para accesos y ejecutables.
- Barra compacta opcional, activada por defecto al migrar ajustes que aún no incluyen esa opción. Consulta vacía en Todo: 62 px. Escribir, abrir navegador, vista previa o avisos despliega la vista. ↓/Enter desde la barra vacía muestran sugerencias; no ejecutan una selección oculta. Escape primero limpia/vuelve a la barra y después oculta. Se conserva por separado la altura ampliada al guardar límites. Ctrl K en la barra abre opciones generales.
- Indicador junto a la búsqueda y acceso al diagnóstico. La carga inicial es indeterminada: el backend actual no comunica bytes descargados. El porcentaje corresponde a fragmentos de la tarea semántica.
- Consultas de categoría Windows Settings en español/inglés restringen los resultados al catálogo de configuraciones. Las búsquedas específicas de archivos siguen disponibles.
- Desktop Acrylic documentado de DWM, Windows 11 build 22621+. Ajuste inmediato al guardar, oscurecimiento configurable 0–70% (18% inicial), reevaluación ante cambios de tema/configuración/composición, esquinas redondeadas y fondo sólido con motivo de fallback. No reduce la opacidad de toda la ventana: texto y controles permanecen legibles. Respeta la elección de fondo anterior.

## Validación

71 comprobaciones del núcleo aprobadas; 21 comprobaciones del instalador aprobadas con PowerShell 7.4.6 en Linux. Compilación/publicación WPF win-x64 aprobadas. Recursos XAML/XML comprobados. No se modificó el modelo ni el protocolo Python, por lo que se conserva la validación real de semántica 0.6 como antecedente y no como una nueva medición de esta versión.

## Prueba nativa pendiente

En Windows comprobar detección/ejecución/icono real de DigUp y apps Store, actualización tras instalar/desinstalar, cristal activo/inactivo/alto contraste, apertura compacta/teclado/arrastre/restauración de altura, cambio a navegador y vídeo, y asistente gráfico con Windows PowerShell 5.1. Este entorno Linux no ejecuta WPF ni Shell de Windows y no confirma visualmente el efecto de transparencia.

## Referencias verificadas

- https://github.com/ARahim3/DigUp/releases/tag/v0.7.0-beta.1 (beta Windows/Linux, publicada 14-oct-2026).
- https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type
- https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-ishellitemimagefactory
