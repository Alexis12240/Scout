# Scout 0.11 · Alcance acordado con Alexis · 15 octubre 2026

Este documento es la memoria del proyecto para la siguiente versión. No marcar una tarea como comprobada en Windows por haber compilado en Linux. Mantener avances, preferencias e índices existentes. Firma del instalador aplazada.

## Criterios de aceptación

- [ ] Aplicaciones: alias (vs code→Visual Studio Code, Visual Studio IDE distinto), palabras parciales, errores pequeños; descubrimiento de nuevas instalaciones, DigUp incluido.
- [ ] Búsqueda: respuesta local inmediata, cancelación de consultas antiguas, semántica fuera del camino crítico; extensiones .p/.pd/.pdf progresivas.
- [ ] Índice: nuevos archivos, cambios, movimientos y borrados visibles sin esperar semántica; reiniciar no recalcula contenido sin cambios. Diferenciar comprobar cambios de generar embeddings.
- [ ] Vista inicial: ficha ligera con miniatura, nombre, metadatos y evidencia. No cargar lector completo automáticamente. Espacio/Ampliar abre visor interno ancho; volver conserva consulta, selección, página y desplazamiento.
- [ ] PDF: eliminar páginas blancas, scroll continuo, salto de página, miniaturas o índice cuando exista, evidencia localizada cuando sea posible.
- [ ] Vídeo: visor ampliado, reproducción al solicitar vista previa, inicialmente silencio; pausar al salir. No cambiar orientación: incidente aislado del archivo.
- [ ] Ctrl+K: acciones por tipo de resultado, búsqueda funcional, navegación por teclado, información/abrir/ubicación/copiar/fijar cuando corresponda.
- [ ] Tema global: misma tipografía, Lucide, espaciado, selección, scrollbar, menús, ajustes y estado; navegación interna con volver/Escape en lugar de nuevas ventanas.
- [ ] Transparencia: texto legible sobre fondos claros/oscuros, borde superior sin artefactos también al ampliar/cambiar sección.
- [ ] Movimiento: apertura suave, sin bloquear escritura, respeta movimiento reducido; mascota transparente vectorial con ojos alargados, mirada/parpadeo perceptibles sin distraer.
- [ ] Iconos: alta resolución sin fondo accidental, indicador de app abierta, icono elegido coherente en ventana/bandeja/accesos/barra de tareas tras actualización.
- [ ] Tecla Windows: abre/cierra Scout desde ajustes y demás secciones, sin romper combinaciones de Windows.
- [ ] Favoritos: fijados con orden persistente, alias/atajos; sugerencias frecuentes/recientes descartables que no desplazan lo fijado.
- [ ] Navegador: dentro de Scout, botones sin duplicación de función, regreso conserva búsqueda. No prometer Google OAuth si el proveedor bloquea el WebView.
- [ ] Instalador: asistente único con etapas y progreso, sin consolas auxiliares; reutilizar componentes compatibles, reparar solo los dañados, conservar configuración e índice.
- [ ] Almacenamiento: aplicación, entorno semántico, modelos/caché, índices con WAL, otros datos y total; dependencias compartidas separadas, no doble contar enlaces.
- [ ] Semántica: fase, dispositivo, archivos/fragmentos completados/pendientes y estimación; reanudar desde checkpoint válido.

## Optimización semántica acordada

1. Medir lectura/extracción, preparación, cálculo y guardado.
2. Lotes CUDA ajustados a memoria, preparación solapada y reutilización exacta de fragmentos sin cambios.
3. Evaluar cobertura progresiva en documentos largos, indicando claramente lo que aún falta.
4. Reglas configurables para código, cachés, datos y archivos generados, sin ocultar contenido silenciosamente.
5. Comparar llama.cpp/GGUF cuantizado con backend actual: velocidad, memoria, disco y calidad. No mezclar vectores de perfiles distintos ni forzar migración sin validación. Mantener interfaz WPF.
6. Comparar DigUp con igual conjunto de archivos, páginas y fragmentos, no solo carpetas. Reutilización de código sujeta a avisos de licencia MIT y licencias de dependencias/modelo.

## Entrega

Guardar fuentes, instalador y resultados reales de pruebas. Incluir estado por criterio (implementado/verificado automáticamente/pendiente Windows/diferido con motivo). El número de versión no demuestra que todos los criterios estén comprobados.
