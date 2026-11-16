# Scout: revisión visual de PDF — 19 de octubre de 2026

Estado: corrección aplicada a la misma candidata, después de cerrar Scout. Sus 34 archivos se verificaron por SHA-256. Binario nuevo: AC517F453DAE2C7E. El binario 8F2673930048CA65 corresponde a las capturas anteriores. La instalación cotidiana y los datos personales no se modificaron.

## Evidencia del usuario

La consulta «un error» muestra el fragmento amarillo en PDS, página 20 del archivo. La captura «edge» abre la página 28, sobre el borde/padding, sin resaltado visible. La captura acredita navegación de página, pero no permite identificar si ganó el canal visual, texto semántico o una coincidencia literal; no se atribuye un canal específico sin evidencia. Es compatible con una recuperación por concepto sin palabra literal/localización del pasaje.

El usuario confirma una mejora percibida de búsqueda. Es aceptación cualitativa de estos ejemplos, no de todo el corpus. Las otras capturas muestran resultados por nombre y audio; no demuestran por sí mismas calidad global ni recuperación de todos los archivos esperados.

## Causa y corrección

El visor mostraba «Ir a coincidencia» y «Coincidencia · página N» tanto para cajas de un pasaje localizado como para una página recuperada sin cajas. La unidad de página del índice multimedia no siempre conserva las coordenadas de un fragmento. Ese segundo caso no permite afirmar qué palabras explican la similitud.

- Con coordenadas: mantiene el resaltado y «Ir a coincidencia»; la nota explica si se localizó el fragmento o solo palabras literales.
- Sin coordenadas pero con página: muestra «Ir a página» y «Coincidencia visual/de texto · página N · Sin pasaje localizado para resaltar».
- Las etiquetas de cobertura multimedia no se usan como si fueran texto original del PDF.
- Un intento de localizar palabras sin éxito conserva la página conocida, en vez de devolver la página 1.
- Al disponer el visor se limpian también las cajas de evidencia.

No se pinta una frase o región arbitraria para explicar una similitud semántica. Localizar y resaltar el pasaje semántico exacto, cuando solo existe evidencia de página, sigue siendo una capacidad pendiente.

## Verificación

23 comprobaciones PASS: 7 de extracción/evidencia PDF y 16 del visor WPF. El fixture tiene 61 páginas y comprueba raster, resaltado real, navegación, página por encima de la posición guardada, coincidencia solo de página y ausencia de cajas inventadas. El host de prueba es transparente y no activa el foco; no equivale a revisión visual manual. La compilación/publicación terminó correctamente. La obtención de metadatos de vulnerabilidad de NuGet no estuvo disponible (NU1900), por lo que no se declara auditoría de dependencias completada.

El patch pasó `git apply --check` contra la copia previa de estos cuatro archivos. No se reinició ni modificó el índice personal, no se ejecutó inferencia y no se creó otro instalador. Los hashes de la candidata aplicada coinciden con la publicación preparada. El ejecutable publicado también decodificó imagen y PDF de fixture, con código 0 y originales intactos.

## Otro hallazgo del diagnóstico

La relevancia mejora, pero la latencia real por significado sigue pendiente: cuatro consultas completadas reportan p50 11,0 s y p95 35,4 s; la vía interactiva completa reporta p95 37,3 s sobre 31 consultas completadas. No deben confundirse con los aproximadamente 30 ms de consultas internas sobre fixtures de carga. Hay cancelaciones y trabajo concurrente, por lo que no se atribuye una causa única desde este diagnóstico. Requiere un perfilado posterior del recorrido real y sus cachés.

El diagnóstico confirma fallback `volume-access-5`; la lectura elevada realizada en la fase anterior no habilitó MFT/USN para el proceso normal. Un error de decodificación individual se aísla y reintenta; la captura no identifica la ruta completa del archivo, por lo que no se descarta como irrelevante sin inspección.

## Archivos

- `REVISION_VISTA_PDF_2026-10-19.json`: cambios, hashes y estado preparado/aplicado.
- `Scout-correccion-vista-pdf.patch`: corrección incremental revisable.
- `evidencia-revision-pdf`: logs de pruebas y publicación.

Las 1.112 comprobaciones de la consolidación anterior corresponden a su versión registrada; no se vuelven a atribuir a esta publicación con hashes nuevos. Esta revisión añade comprobaciones focalizadas del visor.
