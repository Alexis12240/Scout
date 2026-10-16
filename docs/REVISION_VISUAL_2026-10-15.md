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

## Aclaraciones posteriores de Alexis

- La coherencia de identidad es una regla general para todos los colores, formas y variantes elegibles de Scout. Coral es solamente el ejemplo observado, no el alcance de la corrección.
- La nueva captura del selector confirma el título «Elegir icono de ChatGPT». Es la personalización del resultado seleccionado; Alexis cuestiona que esta acción aparezca como función habitual. Propuesta pendiente de elección: retirar personalización de iconos de apps del menú principal de acciones; mantener identidad de Scout en Ajustes → Identidad. Si se conserva personalización de favoritos, ubicarla explícitamente dentro de su editor y no confundirla con la identidad del producto.
- El indicador actual de indexación (punto sobre línea y variante de pausa con dos barras) no convence visualmente al usuario; no aceptarlo como diseño final por ser compacto.
- Se muestran alternativas de exploración en conversación: línea en el borde inferior, halo alrededor de la mascota, y texto breve junto a Opciones. Son propuestas para comparar estado activo, pausa y reposo, no cambios en Scout. Una vez elegido el diseño, definir su animación y acceso al estado sin interferir con el arrastre de la ventana.
- Alexis propone abrir HTML directamente dentro del visor. El código actual trata .html como texto fuente y Enter abre externamente los archivos que no son PDF. Propuesta: abrir .html/.htm como página renderizada en el visor interno, conservar Volver/consulta/selección y ofrecer «Ver código» y «Abrir externamente» como acciones secundarias. No implementado en este turno. Distinguir la vista de documentos locales de la navegación web y delimitar el acceso a recursos antes de habilitar contenido activo.
- Nuevas capturas 09 a 11 conservadas en feedback-2026-10-15/.

## Decisiones confirmadas

- Alexis elige «Halo en la mascota» (segunda variante mostrada) para la actividad. La propuesta de línea en el borde no es la elegida. El halo no debe impedir arrastrar la ventana; definir estados de procesamiento, pausa y reposo, con movimiento reducido respetado.
- Retirar de esta etapa la carga de archivos para personalizar iconos de aplicaciones y las variantes prediseñadas cuestionadas por Alexis. No exponer «Elegir icono de ChatGPT» como acción habitual. Las futuras variantes de identidad quedan aplazadas. No se han eliminado todavía controles ni preferencias existentes; este turno registra decisiones y explica la integración semántica.
- El cambio a llama.cpp se plantea por etapas: colección representativa de documentos/consultas, adaptador de motor común, perfil/índice Q8 separado y habilitación experimental conservando FP32. La extracción y los textos existentes pueden reutilizarse; los embeddings del nuevo perfil deben generarse y comprobarse. Las consultas deben usar el mismo perfil que sus documentos. No activar ni migrar silenciosamente.

## Parpadeo, velocidad y alcance semántico

- Alexis reporta parpadeo frecuente durante las actualizaciones del índice. Tratarlo como fallo de estabilidad visual, no como la animación solicitada para entrada/salida/transiciones. Pendiente reproducir y medir qué superficie parpadea.
- Inspección de solo lectura: IndexNow publica resultados durante el avance y al terminar; PublishResults sustituye Results.ItemsSource por una nueva ListCollectionView, restaura selección y puede desencadenar Result_Changed/RefreshSelectionPreview. Es un candidato concreto a reconstrucciones visibles de lista y vista previa, no una causa única demostrada de todo el parpadeo. Revisar también cambios de layout y reaplicación del backdrop antes de afirmar resuelto.
- Criterio: actualización incremental de filas/cambios reales, conservación de selección/desplazamiento/vista previa y límites de frecuencia de publicación. No animar la ventana completa ni volver a mostrar el visor en cada actualización del índice.
- Priorizar velocidad sin cambiar cobertura/modelo: reutilización exacta de fragmentos, evitar reextracciones innecesarias, solapar preparación y cálculo y ajustar lotes con medición de latencia/memoria. La cuantización Q8 cambia el cálculo; no prometer calidad idéntica sin validación más amplia. La prueba de ocho documentos/cuatro consultas es preliminar.
- Alcance comprobado del motor actual: solicitudes de texto; vision_config y audio_config deshabilitados. Las vistas/reproducción de imágenes, audio y vídeo no implican indexación semántica de su contenido. PDFs sin texto extraíble no adquieren OCR por esa vista previa.
- Ruta propuesta, aún no implementada: OCR/descripciones para imágenes, transcripción para audio y transcripción más fotogramas/marcas temporales para vídeo, distinguiendo semántica derivada de texto de embeddings multimodales directos. Indexación selectiva y reutilizable para no multiplicar trabajo en cada búsqueda.
