# Scout 0.9 · criterios de aceptación

Implementado significa que hay código en el paquete; no equivale a aceptación visual en Windows. La validación final de esta versión requiere las pruebas nativas indicadas. Los puntos heredados de 0.8 se identifican para no presentarlos como funciones nuevas.

| Meta | Estado de entrega | Evidencia y prueba de aceptación |
|---|---|---|
| Acciones contextuales y generales, filtro y teclado | Implementado; prueba nativa pendiente | ShowActions agrega ambos grupos. Elegir un archivo, Ctrl K, escribir apariencia; abrir preferencias. Probar flechas, Enter, Escape y filtro vacío. |
| PDF continuo, página concreta, miniaturas, índice, zoom y posición | Implementado; prueba nativa pendiente | PdfPreview/PdfNavigation; pruebas de límites y marcadores reales. Abrir PDF largo, desplazarse rápido, ir a página y marcador, cerrar/volver a abrir. |
| Evidencia PDF honesta y apertura por extensión | Implementado; prueba nativa pendiente | Pruebas de evidencia y cajas dentro de página; abrir por .pdf no activa búsqueda de evidencia. Comprobar página girada y PDF escaneado. |
| Diseño común y preferencias por secciones | Implementado en preferencias y controles; revisión visual pendiente | General/Apariencia/Semántica/Identidad, tema común y barras horizontales corregidas. Revisar también favoritos, carpetas y preparador. El wizard usa diseño estándar de Windows. |
| Marco, cristal, arrastre y tamaños | Parcial; no se afirma resuelto el borde reportado | Conserva el área cliente completa de 0.8, añade redondeo a píxel y tema coherente. Probar borde superior sobre fondos claro/oscuro; arrastrar cabecera/Alt; redimensionar; ir de compacto a PDF y web. Si reaparece el borde, la meta no se acepta. |
| Mascota A sin fondo y búsqueda nítida | Implementado; recursos comprobados | Vector en cabecera, PNG 512 transparente, ICO 16/20/24/32/40/48/64/128/256; seis colores. Inspeccionar a 100/125/150%. |
| Icono coherente en tareas, ventana, bandeja y accesos | Implementado; caché de Windows pendiente | AppUserModelID, relanzamiento, WM_SETICON y accesos dirigidos a Scout. Cambiar color, reiniciar y comprobar anclado. No se borra la caché global de Explorer. |
| Instalación, actualización y conservación de datos | Wizard compilado; ciclo nativo pendiente | ScoutSetup, requisitos solo si faltan, desinstalador, acceso de Inicio y escritorio opcional. Reusar instalación 0.8 y comprobar preferencias/índices antes y después. No hay rollback transaccional de todos los archivos del programa. |
| Optimización RAM/VRAM y respuesta | Parcial: mejoras implementadas; medición en tu GPU pendiente | GPU microbatch 1 y presupuesto del asignador 80%, liberación del worker y plan de firmas en una consulta. Medición local de planificación documentada. No hay aún comparación RAM/VRAM en RTX 3060 ni promesa de tiempo total. |
| Pausa, cancelación, reinicio y recuperación | Persistencia y protocolo comprobados; experiencia nativa pendiente | Puntos parciales sobreviven a reapertura; commit limpia pendientes atómicamente; worker se recupera de cinco clases de fallo. Probar pausa/consulta/detener/cerrar/reanudar con documentos reales. |
| Diagnóstico fiel y controles válidos | Implementado; prueba nativa pendiente | Conteos persistentes separados de la tarea, métricas del asignador y último backend. Revisar sin tarea, indexando, pausado, consultando y tras error. |
| Favoritos automáticos, ocultos, fijados y desactivación | Conservado de 0.8; reglas comprobadas | Pruebas frecuencia, exclusiones y conflictos. Abrir dos veces, ocultar/fijar, reiniciar, desactivar sugerencias; sin duplicados ni comandos destructivos sugeridos. |
| Descubrimiento de apps y atajos persistentes | Conservado de 0.8; integración Windows pendiente | Watchers y revisión de apps existentes; pruebas de teclas, alias y conflictos. Instalar/desinstalar DigUp; buscar sin reiniciar; comprobar atajo ocupado y Win+E. |
| DPI, teclado y multimonitor | Pendiente nativo | 100/125/150%, monitor secundario a la izquierda y de distinto DPI, cambios de monitor y barra de tareas. No se ha ejecutado WPF en este entorno Linux. |

Fuera de alcance: nuevos modelos, embeddings de imagen/audio/vídeo, OCR, firma de editor y promesas de eliminar restricciones de inicio de sesión Google en WebView2.
