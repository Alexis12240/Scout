# Tema y controles compartidos — local 9

Referencia visual elegida: opción 1, paleta integrada de la imagen `exec-6ea55e9a-b1e0-414f-ab85-e8aa1c4bafa2.png`.

`AccentTheme.Apply(ResourceDictionary, BrandColor)` toma los seis colores reales de `BrandArt.Paint`. Publica Accent, AccentInk, AccentSoft, AccentHover, AccentPressed, FocusBrush, SelectionBrush, HoverBrush y BorderBrush. Los controles usan DynamicResource; cambiar la paleta actualiza instancias existentes, incluidos botones, switches, menú y selección, sin recrear la interfaz. `ApplyAppearance` invoca este helper.

Se movieron los estilos de controles compartidos a `Assets/Controls/Theme.xaml`, combinado desde App.xaml. Incluye botones primario/secundario, CheckBox con aspecto de switch, TextBox, ComboBox con popup acotado y partes nativas, Slider horizontal, pestañas y menús. Se definen estados de foco, hover, pulsación y deshabilitado donde el control los admite. El control y sus propiedades nativas conservan teclado y automatización; no se sustituyen por dibujos que deban gestionar manualmente la entrada. No hay animaciones de estado añadidas.

Tras comparar la captura integrada con la referencia, se ajustó el switch a 50×28 DIP (thumb 22), ComboBox a altura mínima 38 y botones primario/secundario a fuente 14. La suite de seis paletas y la suite de layout se repitieron después de estos cambios; ambas aprobaron y el menú largo sigue en 353.6 DIP.

Verificación:

- `dotnet run --project tests/Scout.Theme.Checks -c Release --no-restore`: seis paletas aprobadas. Comprueba identidad con BrandArt, contraste calculado >=4.5 entre AccentInk y fondos normal/hover/pressed, actualización de instancias dentro de un HWND oculto, alternancia del switch, valor y partes de Slider, selección y parte PART_Popup del ComboBox, y estado deshabilitado. Produce seis renders WPF en el directorio bin de la prueba.
- Se revisó el render `theme-ShellViolet.png`: botón primario violeta, secundario delineado, switch con thumb a la derecha, track acentuado y ComboBox/entrada con radios consistentes.
- `dotnet run --project tests/Scout.Layout.Checks -c Release --no-restore`: aprobado. Menú largo 353.6 DIP, menor que el límite 360; agrupación, arrastre, estado y halo conservados.
- Build App Release aprobado, sin errores. Se mostró NU1900 de una consulta previa de vulnerabilidades de NuGet en Scout.Core.

Límites: el render no valida Acrylic ni los píxeles de DWM. Los estados hover/pressed/foco están definidos en plantillas; la prueba verifica sus colores de contraste, no una interacción real con ratón o teclado. El contraste calculado no sustituye validación de contraste sobre una imagen de escritorio variable. El estilo de Slider se diseñó para los sliders horizontales que utiliza Scout.
