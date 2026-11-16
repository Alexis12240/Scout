# Búsqueda integrada · candidata local 16

18 de octubre de 2026. Esta entrega trabaja sobre el índice Q8 existente; no incorpora visión, audio ni video.

## Problemas confirmados

- «Todo» no consultaba el índice semántico; nombres y rutas tenían prioridad de grupo sobre el contenido y consumían su cupo.
- La consulta semántica devolvía como máximo 20 documentos y recorría SQLite con deserialización de cada vector por consulta.
- La búsqueda textual «un error» exigía ambos términos. En los PDF de ejemplo, la extracción anterior concatenaba palabras posicionadas por el PDF, perjudicando tanto FTS como la entrada del modelo.

## Implementación

- «Todo» y «Archivos» muestran primero apps/comandos/nombres/texto y enriquecen los documentos con semántica tras una pausa adicional de 300 ms. Prefijos breves, extensiones, URLs, rutas e intenciones internas no activan inferencia automáticamente. El modo Semántica sigue permitiendo una consulta explícita.
- Los documentos se fusionan por RRF (k=60), con una contribución por ruta y fuente, sin sumar escalas BM25/coseno incompatibles. Las frases reducen el peso de nombres/rutas. Un único grupo conserva ese orden; Google queda después de los resultados locales.
- Hasta 100 documentos, sin que los nombres agoten el presupuesto de contenido. Es un límite de presentación, no un conteo exhaustivo de coincidencias ni una promesa de relevancia de los cien resultados.
- Snapshot vectorial exacto por perfil/revisión, con presupuesto conservador de 384 MiB; si no cabe, se usa SQLite. Revisión y triggers invalidan documentos/vectores confirmados, no checkpoints. La primera carga sigue leyendo el índice; las siguientes reutilizan los vectores. No hay ANN, cuantización adicional ni nueva generación del índice por este cambio.
- Hasta 16 embeddings de consulta en memoria, separados por perfil verificado. La carga del modelo en frío sigue existiendo; no se afirma un factor de aceleración total sin medición.
- Cancelación al cambiar consulta, guardas de revisión antes de publicar y un único recorrido semántico concurrente. Los resultados de texto se conservan si falla el modelo.
- Diagnóstico separa preparación del motor, embedding y recuperación/filtros, y registra cargas/reutilizaciones del snapshot.

## Reparación de PDF

`ContentReader` recupera palabras por geometría y ordena bloques, conservando marcadores de página. Se mantienen los límites actuales de tamaño/páginas/texto y no se añade OCR.

La columna aditiva `body_version` comienza en cero. La actualización de archivos revisa los PDF antiguos con cuerpo no vacío; conserva su texto anterior hasta guardar el reemplazo. Una extracción vacía durante reparación no borra el texto previo. La versión nueva forma parte de la firma semántica, evitando presentar vectores del texto anterior como actuales. Los documentos no PDF conservan sus firmas anteriores.

Esto requiere recalcular **la parte semántica de los PDF reparados**, no todo el corpus. Tras actualizar el texto, «Indexar por significado» reutiliza los demás documentos y procesa los pendientes. Antes de esa pasada, el texto reparado ya participa en la búsqueda textual; los vectores obsoletos quedan excluidos.

Inventario de solo lectura: 185 PDF registrados, 182 con texto no vacío; 7.272.457 caracteres extraídos en conjunto. Treinta cuerpos de al menos cien caracteres prácticamente carecían de espacios fuera de los marcadores de página. No se interpreta una secuencia larga sin espacios como prueba suficiente de defecto en todos los casos. Tres PDF exceden el límite actual de 25 MiB; no se promete recuperar contenido que quede fuera de los límites del lector.

## Validación acotada

- Fusión y búsqueda textual: 23 comprobaciones focalizadas aprobadas; incluye «un error», deduplicación, límites, evidencia, bibliotecas y consultas parametrizadas.
- Recuperación exacta: 37 comprobaciones aprobadas (25 existentes y 12 específicas del snapshot, invalidación, presupuesto y compatibilidad de firmas).
- PDF: seis comprobaciones focalizadas aprobadas, incluyendo reparación sin pérdida del texto anterior, cambio de versión, invalidación semántica y ausencia de segunda reparación innecesaria.
- No se repitieron las baterías generales, benchmarks de GPU ni la indexación completa.

Lecturas locales en memoria de los dos originales, sin escribirlos ni actualizar el índice:

| PDF | Frase «un error» antes | Con extracción nueva | Tiempo puntual de lectura |
|---|---:|---|---:|
| Reporte_Practica_01_Mamdani.pdf | 0 | 1, página 17 | 1,47 s |
| 2da versión PDS II Unidad 1.pdf | 0 | 1, página 20 | 1,24–1,62 s |

No son mediciones de inferencia ni pruebas de posición final en el ranking. En PDS se repitió únicamente la inspección para corregir el parser del informe de páginas (un corchete matemático se confundía con un delimitador).

La cobertura visual/multimedia y la validación subjetiva de relevancia frente a DigUp siguen pendientes. La candidata se publica en `candidates/local-16`; la activación requiere Scout cerrado para respaldar primero sus bases. No se ha modificado el índice activo durante la preparación.

## Activación verificada

El usuario confirmó la salida desde la bandeja. El guard de procesos pasó y el respaldo con hashes quedó en `C:\Work\active\Scout\backups\2026-10-18_085528`. Se abrió `candidates/local-16/Scout.exe`, PID 27832, y respondió a la comprobación de ventana. Configuración conservada: LlamaCpp, Auto y semántica activada. La publicación Release win-x64 terminó sin errores; persiste el aviso NU1900 de consulta de vulnerabilidades NuGet no disponible.

La actualización de PDF empezó al iniciar: una lectura puntual de la base mostró 80 PDF en versión nueva y 105 en versión anterior. Es una muestra intermedia, no una afirmación de reparación completa. No se inició una nueva pasada de embeddings ni una batería de rendimiento. Al finalizar la actualización de archivos, el usuario puede elegir «Indexar por significado» para actualizar los PDF reparados y reutilizar el resto.
