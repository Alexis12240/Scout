# Identidad y controles de Scout

Dirección aprobada: paleta integrada, referencia `exec-6ea55e9a-b1e0-414f-ab85-e8aa1c4bafa2.png`. La captura comparada está en `qa-local-9/comparison-appearance.png`.

## Color compartido

`ScoutSettings.BrandColor` y `BrandArt.Paint` son la fuente del color de identidad. `AccentTheme.Apply` deriva los recursos Accent, AccentInk, AccentSoft, AccentHover, AccentPressed, FocusBrush, SelectionBrush, HoverBrush y BorderBrush. Cada control debe consumirlos mediante DynamicResource para actualizarse sin cerrar la página. No añadir azules o violetas fijos para selección, foco, botones o progreso. Los colores de advertencia/error pueden expresar significado propio.

La identidad se aplica a la mascota, halo, controles, ventanas, bandeja y accesos. Las seis paletas actuales son configurables; no se incorpora carga de archivos de iconos ni variantes de símbolo. AccentInk debe mantener contraste calculado mínimo 4.5:1 sobre el acento normal, hover y pulsado.

## Componentes y comportamiento

Los estilos compartidos viven en `src/Scout.App/Assets/Controls/Theme.xaml`, combinado desde App.xaml. Reutilizar PrimaryButton, SecondaryButton, SettingsToggle y ModernSlider, y los estilos implícitos de entrada, selección, pestañas y menú. Conservar controles WPF nativos, foco visible, teclado, nombres de automatización y estados deshabilitados. Las nuevas páginas deben usar estos componentes en lugar de estilos particulares.

IconButton usa un área pulsable de 32×32 DIP, margen horizontal de 2 DIP y marco de dibujo de 20×20 sobre coordenadas nativas 24×24. Las columnas fijas deben reservar 36 DIP, incluyendo márgenes. No estirar cada Geometry según sus límites ni introducir padding particular en los botones de cabecera: eso altera su escala óptica y separación. El trazo compartido es 1.75 unidades antes de escalar.

Los ajustes presentan filas con icono, título, explicación y control. General, Apariencia, Semántica e Identidad comparten navegación, filtro y pie. Los cambios se guardan inmediatamente; el slider agrupa cambios durante 200 ms. Guardado confirma persistencia; si falla, mostrar el error sin impedir salir. Listo, Volver y Esc finalizan la página. Editar apariencia no debe reinstalar atajos ni reiniciar el motor semántico. Movimiento controla las animaciones respetando también las preferencias del sistema.

Las páginas internas, incluida Acerca de Scout, sustituyen el contenido del mismo contenedor; no deben abrir un visor superpuesto sobre otra página. Sus acciones deben estar disponibles en el buscador general con títulos, aliases y disponibilidad coherentes con el menú. El índice de PDF usa títulos con ajuste de línea y margen de jerarquía limitado, nunca espacios para producir sangría. La selección de las entradas de texto debe conservar letras legibles y no quedar resaltada al perder foco.

Scout funciona como lanzador desde atajo y bandeja, sin botón propio en la barra de tareas. Los cambios de volumen muestran el estado en las filas de audio. Abrir una carpeta o configuración no debe producir avisos genéricos como «Acción enviada».

## Validación

Comparar referencia e implementación juntas antes de aceptar cambios de diseño. Revisar tamaños habituales y estrechos, filtros, errores y navegación. Las pruebas de tema comprueban las seis paletas y la actualización de controles abiertos; las pruebas de preferencias cubren conservación de valores, guardado y accesibilidad. Un render de componente no demuestra transparencia Acrylic, composición DWM ni foco real del escritorio: esos puntos requieren revisión de la aplicación en ejecución.
