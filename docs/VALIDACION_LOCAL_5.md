# Candidata local 5: estabilidad de resultados y halo

15 de octubre de 2026, hora de Cancún. Salida: candidates/local-5/Scout.exe.

## Cambios

- Una colección observable y una vista agrupada se mantienen durante las búsquedas normales. Las actualizaciones aplican inserciones, movimientos, sustituciones y borrados por ruta; los objetos sin cambios se conservan y no se emite Reset.
- Las actualizaciones del índice publican únicamente el resultado completo, evitando vaciar temporalmente los archivos para volver a agregarlos al terminar la consulta de contenido. Se agrupan las solicitudes simultáneas y las pendientes durante una búsqueda del usuario se atienden después. No interrumpir búsquedas en primer plano por actualizaciones del índice.
- Conservar selección y desplazamiento al actualizar la misma consulta. No reconstruir la ficha lateral si su resultado, consulta, evidencia, fecha y tamaño del archivo siguen iguales. Mantener el visor ampliado mientras hay actualizaciones del índice.
- Los cambios del catálogo de aplicaciones también usan publicación completa en segundo plano y evitan interrumpir la búsqueda que se está escribiendo.
- Halo alrededor de la mascota: arco de progreso cuando hay una proporción conocida, giro discreto para actividad indeterminada, arco detenido y atenuado en pausa, oculto en reposo. Respetar movimiento reducido y detener el giro al ocultarse/descargarse. El halo no recibe clics ni sustituye la zona de arrastre.
- Se elimina el punto/barra de actividad junto a Opciones. Estado y diagnóstico siguen disponibles escribiendo estado/diagnóstico en el buscador o desde Opciones; la zona de arrastre muestra el estado en su ayuda.
- Retirar Elegir/Restaurar icono de aplicaciones y el selector de símbolos prediseñados. Conservar la mascota Scout y su selector de color. Los datos antiguos de personalización no se borran de la configuración, pero los overrides de iconos de resultados dejan de aplicarse.
- No mostrar acciones contextuales de una selección oculta con la barra compacta; el encabezado usa Scout · Acciones en ese caso.
- Detalles técnicos incorporan contadores de publicaciones, lotes con cambios de resultados, fichas construidas y aplicaciones del fondo para investigar parpadeos restantes.

## Verificación

- 145 comprobaciones generales aprobadas, incluidas cuatro pruebas de reconciliación de resultados: ninguna notificación en resultados idénticos, conservación de objetos al reordenar, actualización selectiva de evidencia y borrado sin Reset.
- Comprobaciones WPF fuera de pantalla aprobadas: menú acotado y filtrado, superficie de arrastre compacto/expandido, estado con detalles plegados, dibujo del halo activo/pausado y ausencia en reposo.
- Prueba adicional con ListBox y ListCollectionView agrupada reales: actualizaciones repetidas y reordenación mantienen el objeto seleccionado y no reinician la vista.
- Publicación WPF Release win-x64 aprobada. La revisión final incluye la publicación del catálogo de apps en segundo plano.
- Respaldo previo al arranque verificado: C:\Work\active\Scout\backups\2026-10-15_220020.

El parpadeo reportado motivó estos cambios, pero las pruebas no equivalen a observar el ciclo de indexación en la pantalla. Falta aceptación de Alexis con indexación real, consulta escrita, desplazamiento, selección y ficha lateral. Si continúa un parpadeo de toda la ventana, diferenciarlo del cambio de lista usando los contadores de detalles técnicos; el ciclo DWM/foco sigue bajo revisión.

Esta tanda conserva el motor FP32 y sus perfiles/checkpoints. La integración de llama.cpp, OCR, transcripción, semántica multimedia y HTML renderizado siguen pendientes. No se actualizó la instalación cotidiana.
