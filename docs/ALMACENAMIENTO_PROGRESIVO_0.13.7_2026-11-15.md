# Scout 0.13.7 — cuadrícula y medición progresiva

Implementación preparada en las fuentes activas. Sin subagentes.

- Se recupera la matriz de celdas de las capturas del usuario, con colores por categoría, foco y tooltip. Las celdas representan proporciones aproximadas de bytes, no archivos individuales.
- El clasificador entrega snapshots inmutables cada 250 ms como máximo. WPF actualiza gráfico y cifras conforme aparecen datos reales, sin animación temporal. Conserva botones, foco y categoría seleccionada durante las publicaciones.
- La clasificación general empieza antes del desglose de Scout; el propio desglose ya no retrasa la primera categoría.
- Una sola apertura de metadatos obtiene asignación e identidad. Conserva deduplicación por identidad y omisión de enlaces/nube sin descargar contenido.
- Caché de metadatos en storage-snapshot-v1.json, por perfil y ubicación de la app. Reutilización inmediata durante 30 minutos, también tras reiniciar. Las mediciones antiguas muestran fecha y se renuevan; Actualizar medición fuerza una lectura. El reciclaje invalida la caché. No se reemplazan índices.
- El lanzador muestra un mensaje localizado de búsqueda fallida. last-search-error.json conserva clase, parámetro y pila del último error, sin texto de consulta ni extractos. Cambiar el mensaje no acredita que esté resuelta la excepción original.

Validación local: 75 comprobaciones WPF y 32 de datos aprobadas. La vista de producción publicó categorías del disco real en aproximadamente 1 segundo en la prueba acotada; se canceló después de comprobar la primera publicación. Ese tiempo no corresponde a un escaneo completo ni garantiza todos los discos. Caché persistente, cancelación, publicación parcial, paginación 100/200/245, temas, idiomas y foco comprobados. El fixture de enlace de la suite de datos declara SKIP por privilegio ausente.

Nueve consultas con el índice personal abierto exclusivamente en modo de lectura pasaron por WPF, incluyendo expansión de resultados: scout, pdf, tortuga, ignis, un error, almacenamiento, eno, reporte y .pdf. Primeras consultas entre 110 y 612 ms en esa ejecución; semántica y aprendizaje desactivados en el host aislado. No son una certificación de latencia general. No se reprodujo la excepción original, descrita por el usuario como una búsqueda cualquiera. Falta identificar su causa con el registro si reaparece y comprobar el recorrido semántico habitual del usuario.

Evidencia: .evaluation/storage-0137/{data-final.log,acceptance.log,live-ui.log,publish-final.log}; fixtures/render finales en .evaluation/startup-52b01a35f4bc48ababe32f22fe32d274. Las imágenes son datos sintéticos explícitos, no cifras nuevas de la laptop. No se declara CORE01 terminado. Aporta al flujo productivo de UI de capítulos 11–13; no completa el supervisor y coordinadores pendientes.

Despliegue preparado por delta verificable, con respaldo sólo de binarios cambiados, en consolidacion-2026-10-28/reparacion-2026-11-15f. Verificar installed.json antes de considerarlo instalado. No repetir prepare.py ni ApplyRepair después de una ejecución correcta. Auxiliar de teclado 0.13.6 y servicio NTFS conservados.

## Instalación verificada

Identidad 8a170507c9264d27a1f4987a465808d3, 1796 archivos instalados y 22 del perfil verificados por hash; inicio y accesos conservados. App arrancada por la tarea real, recibos window-loaded y local-index-ready sin FailureClass. Sólo seis binarios cambiados (6,499,053 bytes de respaldo), con auxiliar de teclado previo y servicio NTFS conservados. El control de Windows no expuso la ventana de Scout; el usuario confirmó su cierre normal antes de ejecutar el runner nuevo. La aceptación visual de esta instalación y el diagnóstico de la excepción original siguen pendientes.
