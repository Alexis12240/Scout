# Scout 0.11.1 · Correcciones acordadas tras probar 0.11

Alexis usa Scout como sustituto cotidiano de Raycast. Prioridad: que abrir, buscar, ajustes y favoritos sean fiables. Después de esta entrega continuará la inspección directamente en la computadora con Codex/Work. No marcar un resultado visual como verificado solo por compilar.

## Entregado

- Arranque: mostrar barra antes de abrir/migrar índice; SQLite y metadatos COM de accesos en segundo plano; tiempos reales de Loaded, catálogo de apps y apertura de índice en diagnóstico.
- Migración de extensiones/metadatos sin reescribir innecesariamente FTS y su WAL.
- Ajustes accesible con consulta vacía: expandir barra antes de mostrar menú, restaurar al cerrar.
- Ficha lateral automática únicamente para archivos; apps/carpetas mediante información explícita en Ctrl+K.
- Favoritos: Fijados y Frecuentes; usar historial anterior sin duplicar aperturas; fijar/ocultar, selector de apps, estado vacío explicativo y controles habilitados según selección. Solo aprende aperturas desde Scout.
- Navegación interna con único encabezado/volver, sin consulta anterior editable ni pie de acciones ajeno.
- Menos falsos positivos: prefijos de palabras y consultas completas; Google visible desde primera publicación, primero ante preguntas. Separar nombre, ruta, contenido y bibliotecas sin excluir silenciosamente código propio.
- PDF: zoom fraccional mediante Ctrl+rueda y ruta de compatibilidad de Windows del touchpad; mantener punto, página y raster, desplazamiento dos dedos y horizontal.
- Almacenamiento: desglosar cada base SQLite y WAL para investigar los 3,2 GiB observados. No borrar ni compactar automáticamente.

## Pendiente de prueba directa

- Medir arranque real frío/caliente después de instalar, al iniciar Windows y al invocar el atajo.
- Confirmar pellizco del touchpad concreto: implementada compatibilidad de Windows, no DirectManipulation; algunos dispositivos podrían necesitar otro mecanismo.
- Revisar nuevamente borde blanco persistente, Acrylic/legibilidad, caché de iconos anclados y monitores/DPI. No se afirma resuelto el borde.
- Analizar contenido y espacio libre de las bases reales antes de recomendar VACUUM o eliminar cachés. El desglose nuevo no garantiza reducir tamaño.
- Comparar motor actual con llama.cpp cuantizado en GPU real, sin mezclar perfiles ni perder índices. No está incorporado en esta entrega.

Conservar datos, favoritos, modelo y checkpoints al actualizar. Actualizar solo Scout si CUDA ya funciona.
