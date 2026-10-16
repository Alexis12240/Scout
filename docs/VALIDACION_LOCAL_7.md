# Candidata local 7 — cierre de bandeja y relevancia visible

## Evidencia

Windows registró a las 22:31:55 del 15 de octubre de 2026 un cierre de local-6 (PID 14072) por InvalidOperationException: llamar Close mientras la ventana ya está cerrándose. La pila identifica el manejador Deactivated de ShowTrayMenu. No se atribuye el fallo al motor semántico ni a la GPU.

Las capturas muestran aplicaciones/favoritos y acciones de Scout debajo de contenido, una consulta nueva desplazada hacia abajo, la franja superior opaca en bandeja y un mensaje de volumen como texto verde al pie de la lista.

## Cambios

- TrayPopup protege el cierre repetido antes de notificar Closing. Deactivated, Escape, acciones y salida usan Dismiss. No se añade un manejador global que silencie excepciones ajenas.
- La ventana de bandeja trata WM_NCCALCSIZE como toda el área cliente y evita repintar el marco durante WM_NCACTIVATE. Conserva Acrylic; no deja un área nativa de título encima.
- Orden explícito de grupos WPF: acciones Scout, favoritos, aplicaciones, comandos, archivos por nombre/ruta y contenido. Funciona cuando el grupo de aplicaciones aparece después de archivos. Las consultas de preguntas conservan Internet primero, excepto cuando se reconoce intención de ajustes de Scout.
- La lista de entrada y el agrupado usan el mismo orden para que la selección inicial coincida con el grupo visible prioritario. Una consulta nueva vuelve arriba, tanto inmediatamente como después de layout; las actualizaciones de la misma consulta conservan desplazamiento y selección.
- Vocabulario local de intención para preferencias y apariencia: configura, quiero ver los ajustes, cómo cambio la apariencia de Scout, cambiar color y dónde puedo cambiar la tipografía. No requiere un modelo ni cambia la configuración automáticamente. No reclama configurar sonido, apariencia de Windows o configurar AutoCAD como ajustes de Scout. Es reconocimiento acotado, no comprensión general del lenguaje.
- Avisos con icono y texto neutro dentro de una tarjeta compacta superpuesta; no añaden la anterior línea verde a los resultados.

## Verificación

- 155 comprobaciones generales aprobadas, incluidas diez de intención positiva/negativa.
- Pruebas WPF aprobadas: menú, arrastre, estado, halo, conservación de selección y nueva prueba de grupos que llegan tarde y se colocan por delante de archivos.
- Pruebas nativas aprobadas: tres ciclos de hooks en hilo independiente, activar/desactivar/reactivar Acrylic y ventana de bandeja sin franja nativa reservada.
- Reproducción del ciclo de cierre: el evento Closing pide otro cierre y después se vuelve a pedir; solo se emite un cierre, sin excepción.
- Publicación Release win-x64 local-7 aprobada sin errores ni advertencias. La prueba nativa mostró un aviso NU1900 previamente almacenado de consulta de vulnerabilidades.

La franja se verifica mediante rectángulos nativos de área cliente/ventana; esto no equivale a aceptación visual de píxeles en la laptop. Quedan para aceptación real la presentación de avisos, búsqueda de apariencia/configura/Edge y estabilidad usando la bandeja, Escape y cambios de foco. Se preserva el motor semántico y la instalación habitual.
