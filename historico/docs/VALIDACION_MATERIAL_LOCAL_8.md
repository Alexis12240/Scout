# Materiales de bandeja y confirmación — candidata 8

La captura de la candidata 7 mantiene una banda superior de otro color en la bandeja y una confirmación con título nativo opaco. La prueba previa de rectángulos solo demostraba que el área cliente ocupaba la ventana: no detectaba quién pintaba esa banda.

Se encontró que DialogTheme imponía DWMWA_CAPTION_COLOR=0x262120 incluso a la ventana de bandeja sin marco. Se restablece la política de color del título en DialogTheme y WindowMaterial; la comprobación reproduce primero ese valor y verifica que ya no persiste después de aplicar el material. Microsoft documenta el valor de restablecimiento de DWMWA_CAPTION_COLOR en [DWMWINDOWATTRIBUTE](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute).

MaterialWindow concentra la ventana de cliente completo usada por bandeja y confirmación: sin caption nativo, destino de composición transparente y un único Border con el tinte del usuario. El fondo de Window permanece transparente; el texto y los botones conservan su opacidad. Se reaplica el material al activar y ante cambios de tema, configuración o composición. La preferencia de fondo sólido conserva una superficie opaca.

ConfirmDialog usa encabezado propio con el icono actual, botón de cancelar accesible, arrastre del encabezado y los controles de Scout. Cancelar/Escape y la selección inicial de Cancelar se conservan. TrayPopup conserva su protección de cierre reentrante.

Verificación realizada:

- `dotnet build src/Scout.App/Scout.App.csproj -c Release --no-restore`: aprobado, cero advertencias/errores.
- `dotnet run --project tests/Scout.Hook.Checks -c Release --no-restore`: aprobados ciclos de hooks, Acrylic, área cliente y cierre reentrante. Se mostró NU1900 de una consulta de vulnerabilidades previa; no impidió la ejecución.
- `dotnet run --project tests/Scout.Material.Checks -c Release --no-restore`: aprobado para bandeja y confirmación. Verifica ausencia de WS_CAPTION, elimina el color opaco anterior, comprueba Window.Background transparente y alfa 76 uniforme en puntos interiores de las filas 10 y 50 de un RenderTargetBitmap WPF. Comprueba desactivar/reactivar el cristal.

La prueba WPF no captura los píxeles finales de DWM ni sustituye la revisión visual de la candidata en la laptop. Queda comprobar franja, diálogo activo/inactivo, monitores/DPI y apertura/cierre repetidos. No se abrió Scout ni se accedió a las bases de datos durante este frente.
