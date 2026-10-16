# Dirección de diseño y observaciones de Alexis

15 de octubre de 2026. Feedback de ocho capturas de la candidata 4. Solicitud: anotar; no implementar cambios en este turno.

## Dirección del producto

Scout debe combinar las referencias de Raycast, Spotlight de macOS y DigUp en una experiencia propia y coherente: acceso rápido por teclado, barra compacta, acciones contextuales claras, búsqueda local y semántica, y visualización de contenido dentro de Scout.

Las animaciones forman parte de la experiencia, incluida la salida. Considerar aparición, ocultación/salida, apertura/cierre de menús y transiciones entre resultados, páginas y visores; conservar respuesta inmediata y respetar movimiento reducido. No dar por cumplido este criterio con una animación únicamente de entrada.

Las vistas previas y visualizaciones deben resolverse dentro de Scout, evitando que el flujo principal obligue a abrir otros programas. Mantener navegación de regreso y contexto de búsqueda.

## Observaciones por captura

| Captura | Evidencia y pendiente |
| --- | --- |
| 01 Acciones | Con consulta vacía, el encabezado dice ChatGPT y ofrece Editar/Quitar favorito y otras acciones de ese resultado. El usuario señala la ambigüedad. El código permite usar Results.SelectedItem aunque la lista no sea visible en compacto: posible selección conservada, no prueba de una integración con ChatGPT. Definir acciones generales con contexto Scout y presentar acciones de un resultado solo cuando ese contexto sea visible y claro. |
| 02 Estado | La organización por bloques está visible. Conservar ese avance y unificar densidad, botones, foco y superficies con las demás páginas. Hay mucho espacio libre vertical en ese tamaño; revisar adaptación al contenido sin quitar acceso a detalles. Esta sesión muestra CUDA / RTX 3060, a diferencia de la captura CPU anterior; no atribuir una causa definitiva a aquel cambio de dispositivo. |
| 03 Máximo | La acción aparece bajo Scout y muestra Seleccionado. Alinear su lenguaje de estado y estilo con el resto de acciones y menús. |
| 04 Favoritos | Frecuentes muestra apps y un PDF, con acciones de fijar/ocultar. Conservar funcionalidad y unificar filas, espaciado, selección y acciones con el buscador; revisar la gran distancia entre lista y botones. No confundir esta evidencia con una verificación de persistencia tras reinicio. |
| 05 Apariencia | Cristal marcado, oscurecimiento 30 %. Pestañas, checkboxes, deslizador, desplegables y botones requieren una guía común con el buscador y los menús. No asumir que el efecto se ve correcto solo por estar marcado. |
| 06 Confirmación de salida | Sigue siendo una ventana modal separada, con fondo sólido y controles distintos. Alexis solicita transparencia también aquí. Diseñar una confirmación coherente, preferiblemente integrada en Scout, con cancelar/confirmar y teclado conservados; validar sobre fondos claros/oscuros. El problema de transparencia permanece abierto. |
| 07 Barra de tareas | Mascota coral en la ventana, pero icono azul en la barra de tareas. Propagar el color elegido a todas las superficies. Investigar iconos del ejecutable, identidad de relanzamiento y anclado/accesos además de la caché; la causa no está demostrada por la captura. |
| 08 Bandeja | El icono coral sí aparece en la bandeja. La actualización parcial confirma inconsistencia entre superficies; no registrar el color como resuelto globalmente. |

## Criterios para la siguiente revisión visual

- Un mismo sistema de tipografía, espaciado, radios, bordes, selección, foco, iconos y acciones para buscador, menús, estado, favoritos, ajustes y confirmaciones.
- Cristal y legibilidad coherentes al iniciar, mostrar/ocultar, perder/recuperar foco y abrir/cerrar confirmaciones. Las capturas no prueban persistencia durante todo ese ciclo.
- Color de identidad coherente en cabecera, ventanas/confirmaciones, bandeja, barra de tareas y accesos, incluida reapertura desde anclados.
- El contexto del menú debe ser explícito; una selección oculta no debe hacer parecer que las acciones generales pertenecen a ChatGPT u otra app.
- Animaciones de entrada y salida, y transiciones internas, sin bloquear teclado ni alterar el contexto de búsqueda.
- Mantener vistas internas y los avances funcionales existentes durante la unificación visual.

Copias de las ocho capturas: feedback-2026-10-15/. Son evidencia de los estados aportados por Alexis, no una grabación del comportamiento ni una validación completa de accesibilidad.
