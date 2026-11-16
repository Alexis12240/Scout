# Integración de respuesta y experiencia — Scout 0.13.8

Implementación sin subagentes sobre las fuentes activas, preservando los cambios de 0.13.7. La petición amplió el diagnóstico anterior a la corrección e integración de todas las áreas. La reparación de aplicaciones e iconos es general y se basa en el catálogo de cada dispositivo; no contiene una excepción para Arduino ni instala iconos especiales para esa aplicación.

## Comportamiento integrado

- Búsqueda: la personalización devuelve la cabecera directamente si no hay cola y copia explícitamente las páginas mayores, evitando el fallo de Skip/Concat del runtime. Si la personalización no puede aplicarse se conservan los resultados elegibles. Un fallo del recorrido de documentos se contabiliza como Failed, en lugar de anunciarse después como Completed.
- Recuperación por nombre: se consultan primero los nombres; sólo si queda presupuesto se consultan nombre/ruta juntos. Se preservan filtros, comprobación de acceso, deduplicación, diversidad de nombres y cancelación. Las coincidencias por contenido continúan en su canal existente. El cambio evita ordenar el subárbol completo de rutas para una palabra habitual cuando los nombres ya cubren la página.
- Prioridad de interacción: la admisión de mantenimiento y el inicio automático de semántica respetan una ventana corta durante escritura y consultas en primer plano. No cancela lotes confirmados ni cambia modelo/dimensiones.
- Estado: las consultas SQLite de reparaciones se muestrean fuera de WPF. La consulta de GPU ya no retrasa las cifras de archivos. El informe técnico se construye al desplegarlo o copiarlo. Se separan texto semántico, multimedia, recursos y tiempos, con disponibilidad de búsqueda explícita.
- Aplicaciones: las entradas frecuentes se proyectan sobre el catálogo actual por ruta o nombre inequívoco; se toleran cambios de unidad o ubicación del acceso. Un nombre ambiguo no se reasigna. Se conserva el título personalizado de un fijado y la frecuencia al abrir el destino reconciliado. No se reescribe el historial sólo por dibujar la pantalla. Las aplicaciones no disponibles dejan de aparecer como frecuentes. La misma lógica funciona para cualquier programa.
- Iconos: una personalización rota usa el icono del Shell como respaldo. La revisión del catálogo invalida metadatos e iconos para detectar cambios y vuelve a cargar los iconos visibles de aplicaciones. No se añade un icono fijo de Arduino.
- Pantalla principal: grupos Fijados, Frecuentes y Aplicaciones; en inicio, las aplicaciones preceden a las utilidades de Scout. Los ejecutables encontrados como archivos se identifican como tales. “Captura de pantalla” reconoce la acción de Windows y evita inferencia innecesaria sin ocultar documentos coincidentes.
- Personaje: espacio de 42 px para el aro de 38 px; saludo, escritura, exploración, encontrado, vacío curioso, selección, apertura y gesto ocasional de reposo. Ojos de éxito, inclinación, salto y deformación se vinculan a eventos reales, con movimiento reducido y parada al ocultarse. El HTML Scout_Mascota_Viva.html se usa como referencia visual, sin copiar su búsqueda simulada ni sus temporizadores de resultados.
- Desinstalador: respeta el idioma de Scout cuando existe una preferencia válida; usa Windows como respaldo. No se ejecutó una desinstalación para probarlo.

## Atajo y auxiliar

La captura se renueva en una frontera física de teclas liberadas sin exigir inactividad del ratón. Instala los handles nuevos antes de retirar los anteriores; una renovación fallida conserva los previos. No renueva con modificadores o teclas observadas todavía presionados.

El protocolo existente admite un saludo de capacidad 2, latidos, renovaciones, pendientes y acuse de pulsación atendida. El envío incorpora únicamente un tiempo modular para medir la llegada a WPF. El receptor conserva validación de ruta, proceso y sesión. Un auxiliar anterior sigue funcionando durante la transición y no se interpreta como averiado por no emitir el nuevo latido.

shortcut-health-v1.json es un recibo local acotado, con conexión, protocolo, renovaciones, pulsaciones atendidas, pendientes y última demora si hubo pulsaciones. No contiene texto, consultas, títulos de ventana ni secuencias de teclas. La existencia del proceso o de handles no se presenta como certificación de recepción física.

El instalador elevado valida todos los hashes de origen y del auxiliar previo antes de detenerlo. Rechaza rutas fuera del paquete, enlaces, tareas ajenas y archivos inesperados. Conserva la carpeta previa en un hermano protegido, sustituye con ACL administrativa y registra la tarea sin trigger independiente. Ante fallo restaura carpeta/tarea anteriores; conserva una carpeta fallida como evidencia en vez de borrar el previo. El lanzador nativo protegido conserva exactamente sus bytes anteriores. La interfaz sigue sin elevarse.

## Verificación

- Suite combinada de WPF: 80 comprobaciones; suite final de integración: 58; latidos/traspaso: 25. Se solapan; no se suman como comprobaciones únicas.
- Casos de personalización con aprendizaje activo: 0, 1, 2, 6, 21, 50, 99, 100, 101, 200 y 245 resultados. No aparece el error oculto de personalización.
- Catálogo genérico en otra unidad, ausencia de aplicación, ambigüedad, fijado con título propio, continuidad de frecuencia y respaldo de icono personalizado inexistente.
- Índice incremental: 37. Acciones: 122, sin ejecutarlas. Coordinador: 81, con fuentes sintéticas. Layout del instalador: 50. Superficies de idioma: 705 comprobaciones. Auxiliar: 20 contratos de identidad, ACL declarada, paquetes y codificación, sin registrar tareas ni generar entrada durante la suite.
- Trece consultas WPF con índice personal de sólo lectura y aprendizaje activo terminaron sin la excepción: scout, pdf, tortuga, ignis, un error, almacenamiento, eno, reporte, .pdf, mala, edg, device man. y captura de pantalla. En la ejecución final, primeras publicaciones entre 12,37 y 55,63 ms, y recorrido completo entre 83 y 942 ms. La primera publicación puede ser una aplicación/comando; no certifica el primer documento útil, todos los arranques fríos ni el recorrido semántico, que estuvo desactivado en ese host aislado. La ejecución anterior bajo carga había alcanzado 23,3 s: la comparación no es un benchmark controlado de caché/carga y no se presenta como aceleración garantizada.
- Renders revisados: Estado, encabezado/aro y ocho poses. Usan un perfil de prueba y no representan las cifras reales del equipo.

Evidencia de esta ronda: .evaluation/integration-0138. Los logs acceptance.log, integrated-final.log, heartbeat-checks.log, index-final.log, action-checks.log, coordinator-checks.log, setup-checks.log, language-final.log y live-learning-final.log conservan los resultados. El informe de instalación y recibos reales se registran aparte en consolidacion-2026-10-28/reparacion-2026-11-15g.

## Alcance y aceptación pendiente

Conecta búsqueda/personalización y presentación productivas con las correcciones de coordinación y UI de los capítulos 6–7 y 11–13 del plan. No redefine el modelo, no migra dimensiones, no borra índices ni completa por sí solo supervisor, reconciliación NTFS o CORE01.

La estabilización del atajo requiere probar pulsaciones físicas delante de aplicaciones normales y elevadas después de instalar el auxiliar nuevo. Los contratos sintéticos y los latidos no sustituyen esa aceptación. La latencia de inferencia y el funcionamiento prolongado siguen requiriendo medición real; las cifras rápidas anteriores corresponden al recorrido sin inferencia.

## Instalación y comprobación real

Identidad 39759806e1a2408fa25d06f35b46cf0b, 1796 archivos y 23 del perfil verificados; inicio y accesos conservados. Doce binarios cambiados (8,241,680 bytes de respaldo). Auxiliar nuevo: 401 archivos verificados, ACL administrativa, escritura denegada al usuario normal, cero triggers y carpeta previa conservada. Arranque desde la tarea real sin fallos; protocolo 2 y renovaciones observados. Prueba física de Windows/Win+E solicitada, todavía pendiente.

El modelo real produjo un embedding de consulta válido de 256 dimensiones en 409 ms, tras 7,46 s de carga inicial. El índice textual seleccionado contiene cero documentos: la recuperación textual semántica completa NO queda aceptada. Las posiciones de PDF observadas durante el probe proceden de la búsqueda léxica. El host aislado no conecta el sidecar multimedia personal. Los intentos iniciales del probe, conservados como evidencia, usaban una ruta de evaluación antigua o exigían un índice textual no vacío; se corrigió el host de prueba, sin modificar datos ni la instalación. Último resultado: semantic-native-smoke/latency-result.json, exit_code 0 y textual_semantic_retrieval_accepted false explícito.
