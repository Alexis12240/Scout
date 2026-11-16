# Corrección de imágenes grandes, estado y vista previa

Fecha: 18 de octubre de 2026. Publicación sobre el mismo `app/Scout.exe`, perfil personal conservado. Motor nativo llama.cpp con EmbeddingGemma 2; no cambia a Python ni reconstruye todos los vectores.

## Cambios

- El límite de píxeles se aplica al derivado decodificado. Se solicita reducción al códec antes de obtener el bitmap, con lado máximo 1280 y límite configurable de píxeles. El lector permanece aislado con presupuesto duro de 768 MiB, CPU 20 % y 90 s por proceso. Un códec que no puede atenderlo puede fallar dentro de ese presupuesto; no se promete admitir cualquier archivo malformado.
- Se rearman exclusivamente los reintentos del mismo perfil con el antiguo error 6 de imágenes. No se aceleran otros errores. Los originales permanecen intactos.
- Porcentajes inferiores al total se limitan a 99,9 %. La cobertura multimedia guardada se distingue de los archivos revisados del lote. El porcentaje no estima tiempo restante.
- La comprobación registra ruta, fase y motivo en un informe JSONL local junto al catálogo. El botón «Archivos pendientes» presenta errores y trabajos aplazados de las revisiones del catálogo actual; las exclusiones se cuentan aparte como entradas, sin afirmar cuántos descendientes contiene una carpeta excluida. No puede reconstruir las rutas de los antiguos contadores sin registro.
- Un reintento multimedia normal aparece en el estado detallado y la lista, sin ocupar la alerta global reservada a fallos de la tarea. Las fechas vencidas se describen como disponibles para reintentar.
- La vista previa usa el lector PDF nativo verificado cuando está configurado; mantiene páginas, zoom, desplazamiento, marcadores y coincidencias. Conserva el camino Windows cuando no existe configuración nativa. Renderiza solo páginas cercanas al viewport y miniaturas visibles; el PDF original no se reescribe.
- Se trasladan las consultas del resumen multimedia y la planificación durable de texto fuera del dispatcher. Las firmas multimedia se leen en una consulta de lote, sustituyendo una apertura SQLite por cada archivo vigente. Windows sola despacha la activación con prioridad de entrada. Una segunda ejecución activa la instancia existente mediante una señal local por perfil.
- La publicación reemplaza explícitamente la biblioteca portable residual de System.Management por el binario Windows del mismo paquete instalado, para recuperar la observación de recursos y GPU.

## Comprobaciones

| Prueba | Comprobaciones aprobadas |
|---|---:|
| Imágenes reales, vista PDF WPF, porcentajes, motivos y respuesta | 26 |
| Catálogo incremental | 34 |
| Regresión general del núcleo | 219 |
| Cola durable, recuperación y motivos | 32 |
| Lectores multimedia y firmas en lote | 27 |
| Extracción y evidencia PDF | 6 |
| Indexación automática real solapada con comprobación | 22 |
| Metadatos de texto y migración de blancos Unicode | 22 |
| Total | 388 |

Resultados y manifiestos: `.evaluation/ui-media-repairs-current/validation.json`, `result.json`, `published-artifacts.json` y `source-manifest.json`. Los registros están en `.evaluation/media-error-current/repairs-*.log`.

`02b.jpg` y `06c.jpg` reales tienen 7680 × 7680 píxeles (58 982 400). Se verificaron derivados 1280 × 1280 con el presupuesto habitual y 32 × 32 con un presupuesto de 1024 píxeles. Sus hashes originales no cambiaron. La base personal confirmó ambos archivos de Downloads como cobertura completa, una unidad cada uno; también las imágenes IMG_4408.jpeg e IMG_4409.jpeg. La otra copia de 02b.jpg en Documents quedó igualmente guardada. Evidencia en `personal-recovered.json`.

La prueba WPF del PDF BME conserva sus 60 páginas y renderiza 1, 9 y 60, navegación al final y zoom. El PNG de la página 9 se inspeccionó visualmente. Con Computer Use, la aplicación publicada mostró la página 26 con el fragmento localizado, además de Estado y la lista de motivos. Evidencia accesible en `computer-use.json`.

El dispatcher se midió con un temporizador de entrada: consultar los máximos observados en los resultados. Es una muestra de integración, no una garantía de latencia para todo el corpus. La tecla física Windows no se automatiza mediante Computer Use; se verifica reapertura del ejecutable y navegación de Estado. El índice personal continúa procesándose; no se declara completo el corpus ni cerrada toda la sección del PDF de arquitectura.

## Incidencias de validación corregidas

Un fallo de codificación durante la edición vació transitoriamente MainWindow.xaml.cs. Se recuperó desde el respaldo de fuentes y las modificaciones registradas; el SHA-256 exacto previo a la sesión coincidió con el manifiesto anterior antes de aplicar los cambios nuevos. Evidencia `source-recovery.json` en el directorio de la incidencia anterior. No se publicó el archivo incompleto.

Una prueba del informe comparó inicialmente una ruta sin decodificar su JSON; se corrigió para comprobar la propiedad path. Una invocación de Scout.Pdf.Refresh.Checks sin sus argumentos obligatorios terminó con mensaje de uso; no se contabiliza como aprobada. Las seis pruebas de contenido PDF y las 26 de integración WPF sí finalizaron correctamente.

La reapertura final se comprobó ocultando Scout y ejecutando de nuevo el mismo app/Scout.exe: el proceso secundario terminó con código 0, la instancia inicial conservó su PID y reapareció la misma ventana. Estado abrió con la primera activación. La biblioteca System.Management cargada por el proceso coincide con el binario Windows (314 152 bytes) y la muestra del árbol volvió a ser completa. Las rutas y hashes están en relaunch.json y published-artifacts.json.

## Pendientes de texto que solo contenían un salto de línea

La inspección de las cinco revisiones aplazadas mostró archivos de un byte con texto exclusivamente blanco. El catálogo antiguo usaba trim de SQLite, que solo quitaba espacios ASCII, mientras el codificador rechazaba todos los blancos Unicode; eso causaba reintentos permanentes. La migración ahora actualiza únicamente body_has_text para esos registros y los triggers mantienen el mismo criterio de blancos Unicode en escrituras posteriores. No modifica cuerpos, versiones, firmas de origen ni archivos; no escribe de nuevo el corpus FTS. La migración se detecta una sola vez mediante la definición del trigger. El informe de trabajos recibe las revisiones elegibles de texto y multimedia, excluyendo los trabajos antiguos de archivos sin texto útil.

Las 22 comprobaciones de metadatos y las 22 de indexación automática incluyen esta corrección. La primera ampliación del fixture legado intentó actualizar una fila cuyo FTS todavía no había sido inicializado; se corrigió el fixture construyendo su FTS antes de simular la actualización. No fue un error de la migración publicada.

El PNG pendiente tres_plantas_ajustado.png tiene cero bytes, comprobado también con un lector independiente. No hay una imagen que recuperar en ese archivo; se conserva el original y el resto de medios continúa. Evidencia: remaining-png.json. Los cinco textos se conservan tal como están; blank-sources-before.json y blank-sources-after.json registran sus hashes al aplicar la clasificación.

Tras la última publicación, el panel personal mostró 19 451/19 451 textos vigentes, 0 pendientes de actualizar, con multimedia aún en curso. Los cinco originales de un byte conservaron su SHA-256 y su cuerpo de un carácter; solo su elegibilidad dejó de producir tareas imposibles.

## Archivos multimedia de cero bytes fuera de la cola

Los medios de cero bytes se excluyen del plan de decodificación, del denominador de cobertura y del contador de indexados. Se registra su revisión con estado durable empty, sin temporizador de reintento, después de comprobar que el archivo sigue siendo el observado. Las siguientes comprobaciones del catálogo no reactivan ese trabajo; un cambio de firma y tamaño crea una revisión nueva, que vuelve a ser elegible si tiene contenido. El archivo original se conserva y sigue disponible por nombre.

El panel muestra «Sin contenido: N archivos de 0 bytes · fuera de la cola hasta que cambien». Los antiguos errores de esa revisión dejan de aparecer en Archivos pendientes. El lector incluye una segunda defensa que retorna cobertura vacía sin iniciar un proceso externo, y rechaza snapshots que ya recibieron bytes.

Pruebas: empty-jobs.log (37), empty-readers.log (29) y empty-pipeline.log (25) en .evaluation/ui-media-repairs-current/. La integración crea una imagen vacía, comprueba que no se publica como indexada ni falla, le añade una imagen real y comprueba que el mismo archivo entra automáticamente en el índice. Los archivos no vacíos con fallos transitorios conservan sus reintentos.

En la base personal, tres_plantas_ajustado.png pasó de retry_wait a empty, con retry_ms=0. El contador de intentos permaneció en 2 y el original vacío conservó su SHA-256. Evidencia: empty-personal-before.json, empty-personal-after.json y empty-validation.json.
