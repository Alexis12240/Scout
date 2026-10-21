# Panel de acciones — local 10

La captura de local 9 muestra un marco adicional alrededor del panel, título y filas pequeños, y una entrada inferior con un segundo borde de foco. El panel usa ahora la superficie existente de Scout, sin añadir una tarjeta opaca ni otro contorno exterior.

- Encabezado de 14 DIP con contexto conservado y pista Esc.
- Filtro de 36 DIP situado sobre las acciones, con icono de búsqueda y un solo borde de foco que usa FocusBrush. El TextBox interior no añade otro contorno.
- Filas de 36 DIP, texto 13, iconos 16, grupos Muted y atajos AccentSoft/BorderBrush.
- Estado vacío propio con explicación; el título mantiene el contexto del panel.
- Se conservan los manejadores de clic, selección, búsqueda, Escape/Ctrl+K, flechas y Enter. La única modificación de lógica es conservar Heading en el estado vacío.

Verificación:

- Build Release de Scout.App aprobado, cero errores y advertencias.
- Suite Scout.Layout.Checks aprobada: largo 350 DIP <=360, filtro de una acción 158.2, vacío 157; desplazamiento acotado y pruebas de arrastre, estado, halo y conservación de resultados sin regresiones.
- Nueva Scout.ActionPanel.Checks aprobada: componente XAML real con fuente Inter y recursos compartidos, anchos 340/732, paletas Amber/ShellViolet, lista larga y vacía, filtro superior y ausencia de doble borde. No utiliza índices, atajos globales ni la instancia real de Scout.

Renders revisados en `docs/qa-local-10/actions-Amber-732.png`, `actions-ShellViolet-340.png` y `actions-empty-Amber-340.png`. Las etiquetas largas se recortan dentro de su columna sin invadir el atajo. Los renders usan acciones representativas y geometrías de recursos reales.

No se valida mediante este render Acrylic, el foco de escritorio ni la ejecución real de las acciones. La interacción de teclado conserva su código anterior; la prueba nueva comprueba layout, recursos y estados, no entrada física de teclado.

Corrección de integración: cuando el panel se superpone a resultados o una página expandida, `UseOverlaySurface(true)` asigna RaisedBrush como recurso dinámico al Border raíz. El modo compacto conserva fondo transparente y no duplica el shell. La prueba aislada alterna los dos tratamientos del Border y comprueba píxeles sobre un fondo magenta de contraste, incluidos actualización del recurso y regreso a compacto. No prueba por sí sola que el host elija el modo correcto; esa decisión corresponde a AttachActionPanel.
