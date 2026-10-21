# Candidata 10 — correcciones tras la prueba de uso

## Texto al volver a abrir

La selección del TextBox compartido tenía opacidad 1 y no especificaba color del texto seleccionado. Ahora usa SelectionTextBrush=Ink, opacidad 0.45 y no mantiene resaltado al perder foco. Se conserva el texto de búsqueda y SelectAll al invocar Scout. La prueba de las seis paletas comprueba recursos y píxeles claros del texto tras SelectAll; no reproduce el ciclo de activación del escritorio. Su aceptación final requiere ocultar/reabrir Scout con una consulta escrita.

## PDF

El índice anterior usaba Caption, que incluía sangría con espacios y no permitía ajuste de línea. La plantilla usa Title, margen limitado por profundidad y número de página secundario. El panel permite 180–280 DIP y desactiva desplazamiento horizontal; las miniaturas también lo desactivan. Scout.Pdf.Layout.Checks usa el XAML real a 180 y 250 DIP, títulos largos y navegación/selección. Los renders no rasterizan el PDF del usuario.

## Navegación y búsqueda

Acerca de Scout sustituye la página interna anterior mediante el mismo contenedor, evitando abrir un visor debajo de Ajustes. La búsqueda general incluye las opciones del menú con aliases y disponibilidad según el estado de las tareas. Cambiar color conduce a Identidad. Las consultas de configuración conservan sujetos ajenos para no capturar peticiones sobre otras aplicaciones.

## Acciones

El filtro está arriba, las filas son más legibles y el panel reutiliza la superficie de Scout sin un segundo marco. Detalles y capturas en VALIDACION_ACCIONES_LOCAL_10.md y qa-local-10/. Se conserva el código de teclado y ejecución.

En modo expandido, el menú necesita fondo RaisedBrush para impedir que los resultados se lean entre sus filas. En modo compacto conserva el fondo del shell. El cambio de modo se decide en AttachActionPanel.

## Comprobaciones integradas

- Scout.Checks: 216 comprobaciones aprobadas, incluidas consultas y disponibilidad del catálogo.
- Scout.Navigation.Checks: 12 comprobaciones aprobadas con InternalPages real, cierre del editor y restauración de vista previa.
- Scout.Theme.Checks: seis paletas aprobadas, incluidas propiedades y render de legibilidad del texto después de SelectAll.
- Scout.Pdf.Layout.Checks: índice a 180 y 250 DIP, selección y desplazamiento aprobados.
- Scout.ActionPanel.Checks y Scout.Layout.Checks: panel acotado, filtros, anchos y recursos compartidos aprobados.

La revisión de componentes no demuestra la composición Acrylic ni el foco de Windows. Tampoco valida rendimiento del motor; esta candidata no cambia modelo, precisión ni backend semántico.
