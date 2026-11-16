# Acuerdos y regresiones: continuación local

Referencia: conversación Scout 6acee097-6f60-83e8-ae68-89cd5e900fa7, intercambios recientes recuperados el 15 de octubre de 2026; contrastados con OBJETIVOS_0_11.md, OBJETIVOS_0_11_1.md y el código local. La herramienta de conversación devolvió cinco intercambios y ninguna página anterior; este inventario no pretende reconstruir mensajes más antiguos que no devolvió.

## Confirmado por Alexis en la laptop

- El menú de la candidata local 1 se ve mejor. Esto confirma la mejora visual reportada, no todas las interacciones.
- No puede empezar a mover la ventana. Regresión reportada; aún no aceptada como resuelta.
- Actualización posterior: Alexis confirmó que el movimiento ya funciona tras probar la corrección.

## Candidata local 2

- Cabecera con superficie transparente que recibe clics en sus espacios libres.
- Zona de arrastre explícita alrededor de la mascota, con cursor de movimiento y ayuda. La mascota por sí misma usa IsHitTestVisible=false; su contenedor anterior no tenía fondo y dejaba esa zona sin una superficie de entrada fiable.
- Se conserva Alt + arrastrar y el arrastre desde el estado inferior cuando está visible. Los controles de texto y botones conservan su interacción.
- Si se mueve con Opciones abierto, actualizar el origen de restauración del menú para que cerrarlo no deshaga el movimiento deliberado.
- Prueba fuera de pantalla del XAML real: la superficie de arrastre cubre esquina y centro de la zona de mascota tanto en compacto como expandido. Es hit testing visual; no equivale a arrastre de ratón real ni valida todavía el movimiento entre monitores.

## Lista vigente

| Tema | Acuerdo que se conserva | Estado actual |
| --- | --- | --- |
| Opciones | Abrir con barra vacía, ajustar contenido, limitar altura/desplazar, cerrar por Escape/clic/botón y recuperar compacto | Mejora visual confirmada por Alexis; ciclo completo y movimiento pendientes de prueba con candidata 2 |
| Movimiento | Mover cabecera/Alt y conservar posición; admitir monitores y DPI | Movimiento confirmado por Alexis tras corrección; cambios de monitor/DPI pendientes |
| Favoritos | Fijados y Frecuentes, fijar/ocultar, historial persistente, estado vacío útil y controles válidos | Código heredado de 0.11.1 presente; no aceptar como verificado solo por pruebas Core |
| Vista lateral | Automática solo en archivos; apps/carpetas con información explícita | Código conservado; prueba de interacción pendiente |
| Navegación | Un solo volver, Escape, sin pie ajeno ni consulta anterior editable dentro de páginas | Código conservado; revisión manual pendiente |
| PDF | Pellizco natural, Ctrl+rueda, desplazamiento con dos dedos, anclaje y posición, sin páginas blancas | Compatibilidad de rueda implementada; pellizco del dispositivo y render real pendientes; DirectManipulation no implementado |
| Búsquedas | Prefijos útiles, alias VS Code/IDE diferenciados, menos coincidencias irrelevantes, nombre/ruta/contenido/bibliotecas claros | Pruebas Core aprobadas; evaluar consultas reales y respuesta con semántica ocupada |
| Arranque e índice | Barra antes de carga pesada; apps disponibles pronto; reutilizar contenido/checkpoints; cambios visibles sin esperar embeddings | Código y pruebas de índice conservados; mediciones frío/caliente y primer píxel pendientes |
| Atajos | Windows principal cuando activo; Ctrl+Alt+Espacio alternativo; preservar combinaciones Windows | Etiquetas corregidas en candidata 1; aceptación de funcionamiento real pendiente |
| Diagnóstico | Distinguir pendiente de cero medido y RAM del árbol frente al lanzador | Corregido en candidata 1; revisar informe real con motor activo |
| Semántica | Evaluar Máximo rendimiento con ajuste medido de lotes/VRAM/velocidad y ceder ante consultas | Implementado en candidata 3; calibración CUDA, reducción por VRAM y prueba sintética realizadas. Diferencia pequeña, sin mejora sostenida demostrada. Falta probar documentos reales y latencia de consultas |
| Alcance semántico | Revisar utilidad de checkpoint.json y exclusiones claras de generados, sin ocultar código propio | Pendiente de inspección; no se cambiaron exclusiones |
| Almacenamiento | Desglosar SQLite/WAL y medir tablas/espacio libre antes de compactar | Tamaños exteriores medidos; análisis interno pendiente; no se ejecutó limpieza |
| GPU/backend | Conservar CUDA y perfiles; comparar cuantizado con calidad y rendimiento medidos antes de migrar | Pendiente; backend e índices conservados |
| Apariencia e identidad | Revisar borde blanco, Acrylic, legibilidad, DPI e iconos de tareas/anclados | Pendiente; no declarar resuelto por compilar |

Antes de sustituir la candidata activa: compilar en candidates/local-2 para no escribir sobre el ejecutable abierto; salir de Scout, verificar cierre y respaldar de nuevo si cambiaron datos. La instalación cotidiana 0.11.1 se mantiene intacta.

## Actualización: candidata local 4

Acciones generales incorporadas a los resultados del buscador, indicador compacto y estado organizado con detalles técnicos plegados. Ajustes del ciclo de aplicación del cristal y del marco al cambiar activación; prueba visual pendiente. Preferencia de cristal verificada como guardada.

llama.cpp/Q8 preparado con artefactos oficiales fijados y comparación real aislada: 22,27 frente a 10,68 fragmentos/s en ocho textos sintéticos; 3/4 consultas correctas en ambos motores. No prueba equivalencia ni compatibilidad de vectores; la selección de llama.cpp para datos reales sigue pendiente de ampliar validación. No se migraron índices. Ver VALIDACION_LOCAL_4.md y COMPARACION_MOTORES_LOCAL_4.json.

Candidata 4 abierta tras respaldo verificado. Quedan por aceptar en la ventana las acciones, el estado y el cristal al iniciar/cambiar foco/confirmar Salir. Las tareas de favoritos, PDF, almacenamiento interno y evaluación representativa del backend conservan el estado pendiente anterior.

## Feedback visual posterior: anotar sin implementar

Alexis define Scout como una combinación de Raycast, Spotlight y DigUp: experiencia compacta, acciones por teclado, animaciones también al salir y visualizaciones internas. Registrar como dirección de producto para las siguientes decisiones.

Menús y páginas necesitan unificación visual. El menú de acciones muestra ChatGPT con consulta vacía (posible contexto de selección oculta); la confirmación de salida sigue sólida y distinta; la ventana y bandeja cambian a coral mientras la barra de tareas conserva azul. Transparencia e identidad global continúan sin aceptar. Detalle y ocho capturas en REVISION_VISUAL_2026-10-15.md y feedback-2026-10-15/. En este turno solo se documenta el feedback.

## Candidata local 5

Se implementan la reconciliación incremental de resultados y la publicación completa/coalescida de actualizaciones del índice, con selección y ficha estables. Halo elegido alrededor de la mascota, sin impedir arrastre; punto/barra anterior retirado. Se retiran personalización de iconos de apps y símbolos prediseñados, conservando el color de la mascota. Acciones generales ya no presentan la selección oculta en compacto. Ver VALIDACION_LOCAL_5.md para pruebas y límites; aceptación del parpadeo en pantalla pendiente.
