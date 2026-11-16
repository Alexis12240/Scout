# Extracción, evidencia y relevancia: local-17

Fecha: 18 de octubre de 2026, America/Cancun. Cambios de fuentes y pruebas aisladas; no se abrió la base personal ni se ejecutó inferencia, descarga de modelos o indexación de la biblioteca del usuario.

## Problema comprobado y cambio

El recorrido anterior leía `.html` como código crudo. FTS y embeddings podían recibir scripts, estilos y atributos, mientras el visor mostraba una página. Un resultado con extracto HTML no demostraba que faltara relevancia semántica: había un fallo anterior de representación del contenido. La fusión elegía cualquier extracto léxico no vacío aunque el semántico incluyera más términos significativos de la consulta. El factor fijo 0,98 por ruta de biblioteca carecía de evidencia de relevancia.

`ContentReader.ReadDetailed` mantiene el API `Read` e integra un canal HTML/HTM pasivo: tokenización con atributos entre comillas, comentarios, script/style raw-text, templates anidados, entidades y separadores de bloque/tabla. No tiene motor JavaScript, navegador, resolución de URI ni API de red. No pretende reproducir CSS, layout o visibilidad de un navegador: texto oculto por CSS y texto de navegación pueden permanecer. El código fuente propio conserva su canal textual habitual.

La cuota de HTML legible se aplica después de omitir scripts; los bytes de scripts no agotan prematuramente los 500.000 caracteres de salida. La fuente sigue limitada a 25 MiB. Los cortes de texto no dejan pares sustitutos UTF-16 partidos. La extracción PDF conserva el algoritmo geométrico y su versión 1; HTML/HTM usa versión 2; los demás formatos mantienen su identidad previa. Esto limita la invalidación por formato.

`ContentExtraction` declara perfil, versión, estado, razón, unidades y páginas. `Complete` significa completo para el **canal textual acotado**, no análisis visual/OCR de todo el original. `Partial(char_limit/page_limit)`, `Empty(no_text/binary)`, `Skipped(file_limit/office_entry_limit)` y `Unsupported(format_unsupported)` no son equivalentes. Los PDF sin palabras mantienen el texto compatible con marcadores de página, pero su estado es `Empty/no_text`; esos marcadores no acreditan OCR. Los fallos de parser continúan propagándose al coordinador, no se convierten en extracción válida.

En coordinación con el agente de catálogo, `IndexStore` consume la extracción detallada y persiste `catalog_extraction` en la misma transacción del cuerpo, con stamp/bytes/versión/perfil/cobertura/razón/unidades. Repara HTML heredado selectivamente; conserva cuerpo y versión previos ante reparación vacía y aumenta el contador de errores. Ese contenido conservado sigue siendo heredado, no una reparación terminada; queda pendiente distinguirlo explícitamente en la presentación histórica/vigente. No se ejecutó esta migración sobre datos personales.

Los localizadores se expresan en unidades UTF-16 del texto extraído. PDF incluye página real; texto/código incluye líneas. HTML/Office no inventan página ni coordenadas del XML/HTML original. `ContentEvidence.ForRange` transforma un intervalo conocido del texto extraído en las páginas/líneas correspondientes y rechaza límites que partan un par sustituto. El consumidor debe vincular la extracción a la revisión vigente antes de navegar. Esta entrega no produce bounding boxes PDF nuevos ni tiempos multimedia.

`HybridSearch` conserva RRF, sus pesos existentes, un voto por ruta/fuente y desempate determinista. Retira el factor no medido por biblioteca: igual evidencia tiene igual puntuación. No excluye código ni paquetes. Para mostrar un extracto, compara cantidad de términos significativos distintos presentes y conserva el léxico en empate; devuelve `PreviewSource` y retiene ambas evidencias. La selección de presentación no modifica el orden documental. No se alteraron pesos para favorecer los ejemplos.

## Pruebas actuales

Todas las órdenes se ejecutaron desde `C:\Work\active\Scout\Scout-dev`, compilando fuentes actuales contra dependencias ya disponibles. Las bases son temporales y se eliminan al terminar:

| Orden | Resultado nuevo | Alcance |
|---|---|---|
| `dotnet run --project tests/Scout.Hybrid.Checks -c Release --no-restore` | 25/25 PASS | Fusión, fuentes, snippet, bibliotecas/código, límites y FTS aislado |
| `dotnet run --project tests/Scout.Extraction.Checks -c Release --no-restore` | 27/27 PASS | HTML pasivo, entidades/templates/raw-text, cuotas, Unicode, páginas/líneas, estados, reparación e integración FTS |
| `dotnet run --project tests/Scout.Pdf.Content.Checks -c Release --no-restore` | Seis bloques PASS | Espacios/orden PDF, FTS, evidencia glyph existente, reparación/snapshots semánticos y dos fixtures anteriores |

El proyecto nuevo se restauró desde paquetes disponibles con `dotnet restore tests/Scout.Extraction.Checks -p:NuGetAudit=false --ignore-failed-sources`. La suite PDF mostró NU1900 al consultar el feed de vulnerabilidades: sus comprobaciones terminaron correctamente, pero no constituye una auditoría de vulnerabilidades actualizada. No se repitió la batería general ni se midieron p95, RAM, consumo energético o inferencia.

Las regresiones «un error» y «contraseña de ignis» son **sintéticas**, explícitamente ficticias. La primera genera un PDF con palabras dibujadas por operadores separados y comprueba que entra en candidatos de contenido. La segunda crea una nota visible sin credenciales reales y documentos con esos términos solo en scripts; comprueba candidatos, primer resultado y extracto legible. Un fixture usa el nombre `Reporte_Practica_01_Mamdani.pdf` exclusivamente para trazabilidad del fallo reportado, sin reutilizar el documento privado. No se asignan a los originales páginas, posiciones ni métricas desde estos ejemplos.

## Trazabilidad y pendientes

| Puntos de la guía | Avance verificable | Pendiente |
|---|---|---|
| 3, 7 y 15: relevancia y recuperación | Causa HTML identificada; fusión sin penalización arbitraria por ruta; fuentes y extracto trazables; regresiones de consultas conocidas | Qrels humanos reservados; corpus ES/EN/código/negaciones/sin respuesta; Recall@20/nDCG@10/MRR reales |
| 9.3: invalidación mínima | Identidad de extracción por formato; HTML2/PDF1; integración selectiva y preservación ante reparación vacía | Cobertura histórica/vigente visible al usuario; política de reintentos para reparaciones permanentemente vacías |
| 10.1 y 12.1/12.3: contrato/evidencia/cobertura | Manifiesto textual y localizadores UTF-16/página/líneas; cuotas y estados diferenciados | Bbox/tablas/fórmulas; aislamiento de parsers en workers con timeout duro; anchors multimedia por motor efectivo |
| 12.2 y 13: contenido pasivo/privacidad | HTML sin ejecución/red; XML DTD prohibido y resolver nulo; pruebas sin documentos personales | Revisión amplia de licencias/seguridad de futuras herramientas y formatos |
| 14/16: aceptación | Fuentes compiladas y fixtures de integración actuales, sin reset de índices ni cambio de modelo | Promoción y QA de UI según flujo local; no se declara relevancia personal aceptada |

El documento esperado de «contraseña de ignis» sigue sin identificarse en el contexto recuperado. El éxito sintético prueba la corrección del recorrido, no que ese documento real esté cubierto o bien clasificado. Las posiciones actuales de los dos PDF reportados para «un error» tampoco se midieron. La aceptación de calidad debe separar cobertura, extracción, candidatos, ranking y evidencia sobre una muestra local acordada. No se presenta una mejora porcentual inventada.

OCR, imagen, audio/ASR y video no se acreditan por este contrato textual. Los motores, modelos, idiomas, licencias y coordenadas de cada canal requieren su implementación/validación independiente; el API actual conserva `Unsupported` para medios sin extractor. ANN, Rust y cambios de modelo no fueron necesarios para esta corrección.
