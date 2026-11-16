# Candidata 11 — escala y separación de iconos

Las columnas de cabecera reservaban 32 DIP para botones de 32 DIP más sus márgenes. Se amplían a 36 DIP y se elimina el padding particular de ajustes/cierre. El estilo compartido IconButton conserva un objetivo de 32×32 y centra un marco de 20×20 con coordenadas 24×24, evitando escalar cada icono a partir de sus propios límites geométricos.

Las barras de cabecera y navegación comparten esta medida. No se alteran las geometrías de los paquetes Lucide/Tabler ni las acciones de los botones.

Build y publicación Release aprobados. Suite Scout.Layout.Checks aprobada; el render de qa-local-11/header-toolbar.png utiliza el XAML de ambas barras y geometrías Lucide reales. Se revisó centrado, proporciones y separación. El render es de componentes, no una captura de la ventana real con DWM.
