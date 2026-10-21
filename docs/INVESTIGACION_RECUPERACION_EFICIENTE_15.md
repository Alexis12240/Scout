# Recuperación eficiente para Scout en hardware débil

Fecha: 2026-10-17. Alcance: investigación y lectura de código; sin implementar algoritmos, iniciar modelos ni consultar índices personales. Las prioridades siguientes son propuestas de ingeniería, no resultados de benchmark de Scout.

## Decisión propuesta

Primero medir y corregir la selección de candidatos válidos; después comparar barrido exacto SIMD y fusión RRF sobre los índices existentes. Evaluar USearch/HNSW únicamente si el barrido ya optimizado incumple la latencia o presupuesto de memoria. DiskANN queda para índices que realmente excedan la memoria disponible. Ninguno de estos algoritmos acelera por sí mismo el cálculo de embeddings del modelo.

## Qué existe hoy: comprobación en el código

| Lugar | Comportamiento observado | Implicación |
|---|---|---|
| `src/Scout.Core/IndexStore.cs`, `Search` y `SearchNames` | FTS5, `bm25(search,8.0,2.0,1.0)` para contenido y pesos `8,2,0` para nombre/ruta; límite 80. Hay prioridades previas al BM25 en `ORDER BY`. | BM25 ya está implementado. Cambiar a `rank` no garantiza mejora si otros criterios siguen forzando ordenación. |
| `src/Scout.Core/SemanticStore.cs`, `Search` | Filtra perfil y raíz en SQL; recorre todos los fragmentos elegibles; reutiliza un buffer de bytes y otro de floats; máximo por documento; ordena los documentos y toma veinte; obtiene extractos sólo para los ganadores. | Ya evita asignar un vector nuevo y transferir texto por cada fragmento. El coste principal pendiente incluye lectura SQLite, copia, producto escalar y agrupación; hay que medirlos separados. |
| `SemanticMath.Dot` en el mismo archivo | Bucle escalar con productos/acumulador `double` y resultado `float`; vectores normalizados, dimensión actual 256. | Candidato a SIMD, conservando referencia numérica y orden estable en empates. |
| `src/Scout.App/SemanticSearch.cs`, `SemanticSearch` | Genera vector de consulta y ejecuta búsqueda; posteriormente filtra `InSemanticScope` y `CurrentPaths`; muestra lista semántica propia. | No fusiona rankings BM25/vector mediante RRF. El filtrado posterior al top20 puede descartar ganadores sin reponer candidatos válidos. |
| `src/Scout.App/MainWindow.xaml.cs`, búsqueda general | Clasifica aplicaciones, comandos y archivos por reglas/grupos, deduplica rutas. | Una fusión de documentos no debe deshacer las prioridades de lanzamiento de aplicaciones o acciones de Scout. |
| `SemanticStore.Reusable` y flujo de indexación | Reutiliza fragmentos con título, contenido y perfil coincidentes; guarda pendientes y documentos completos. | La reutilización incremental ya existe: no venderla como nueva aceleración. Mantenerla al añadir un índice auxiliar. |

No se ha encontrado HNSW, USearch, DiskANN ni un índice ANN en este camino. El escaneo exacto actual sigue siendo una referencia útil de calidad de recuperación.

## Cuatro fuentes primarias y lectura para Scout

**1. SQLite FTS5.** BM25 pondera columnas; valores menores representan mejores coincidencias. La documentación permite configurar el auxiliar de `rank` y señala ventajas de ordenar por esa columna con LIMIT. Propuesta: comparar SQL equivalente con los mismos pesos y prioridades, revisar plan y resultados. No asumir que cambiar el nombre de la función elimina el coste de ordenar por `scout_library` u otro criterio previo. [Documentación oficial FTS5](https://www.sqlite.org/fts5.html#the_bm25_function).

**2. RRF.** Microsoft documenta la combinación de listas ordenadas mediante `sum(1/(k+posición))`, con ejemplo de constante 60, sin equiparar directamente BM25 y similitud vectorial. Propuesta: fusionar por identidad de documento, con una contribución máxima por lista; evaluar 60 como punto inicial, no óptimo demostrado. Los fragmentos de un mismo archivo no deben multiplicar votos. El coste de fusión es pequeño con listas cortas, pero generar el embedding de consulta sigue costando. [Documentación oficial RRF](https://learn.microsoft.com/en-us/azure/search/hybrid-search-ranking).

**3. USearch.** Su repositorio documenta búsqueda exacta con métricas SIMD, HNSW, tipos reducidos, persistencia/mapeo de archivos, borrado y predicados durante recorrido. Es una alternativa concreta para comparar; el ejemplo `exact=True` es de Python y no demuestra paridad de la API C# ni un binario Windows compatible con todos nuestros equipos. No trasladar sus multiplicadores promocionales a Scout. Propuesta: primero exacto sin grafo; después grafo FP32 y, separadamente, representación reducida con reranking FP32. [Repositorio oficial USearch](https://github.com/nomic-ai/usearch#exact-vs-approximate-search).

**4. DiskANN.** El repositorio actual describe DiskANN3 mediante proveedores de almacenamiento, niveles de memoria, filtros y actualizaciones; el C++ histórico permanece en `cpp_main` y se identifica como no mantenido activamente. Por tanto, integrar una antigua librería C++ de un tutorial no equivale a integrar el proyecto actual. Propuesta: sólo una prueba aislada cuando SSD y tamaño del corpus justifiquen un proveedor persistente y su coste de integración con .NET. [Repositorio oficial DiskANN](https://github.com/microsoft/DiskANN#diskann3-a-composable-vector-indexing-library).

## Prioridades y límites prácticos

| Prioridad | Cambio a evaluar | Qué puede mejorar | Calidad, filtros, actualizaciones y RAM |
|---|---|---|---|
| P0 | Medir preparación/modelo, embedding de consulta, SQLite, distancias, selección, validación y UI por separado | Evita acelerar una fase pequeña mientras domina la inferencia | Sin cambio de calidad. Datos fríos/calientes y tamaño real del índice deben acompañar cada tiempo. |
| P0 | Seleccionar topk sólo entre documentos vigentes y dentro del alcance | Recupera plazas consumidas por candidatos que luego se descartan | Preferible identidad/firma elegible antes del topk y comprobación final de vigencia. Si se usa sobreobtención, un factor fijo no garantiza veinte resultados válidos. |
| P1 | SIMD exacto, lectura por bloques y topk acotado por documento | CPU y selección durante consulta | Visita todos los vectores; no pierde candidatos por aproximación. SIMD puede variar redondeo: comparar con escalar, tolerancia y empates deterministas. No llamar idéntico bit a bit sin demostrarlo. |
| P1 | BM25 existente + RRF opcional | Robustez ante identificadores y paráfrasis | Cambia orden, requiere consultas juzgadas. No reducir búsqueda semántica sólo al topBM25: eliminaría documentos sin solapamiento léxico. Mantener respuesta léxica inmediata y consulta semántica explícita en equipos débiles. |
| P2 | USearch/HNSW FP32 y reranking exacto de candidatos | Reduce distancias evaluadas en índices grandes | Es aproximado: reranking no recupera un vecino jamás visitado. Ajustar búsqueda para recall, medir filtros selectivos y muchos fragmentos del mismo documento. Grafo añade RAM, construcción y mantenimiento. |
| P3 | DiskANN/proveedor en disco | Corpus mayor que RAM, si SSD resulta adecuado | Grafo, caché y metadatos siguen consumiendo RAM; I/O aleatorio y disco lento pueden dominar. Integración, recuperación tras fallo y filtros cuestan más que el barrido actual. |

### Memoria: presupuesto antes de elegir biblioteca

Cálculo propio, sólo payload vectorial: 256 dimensiones × 4 bytes = 1024 bytes/fragmento. Para 230000 fragmentos son 235520000 bytes, aproximadamente **224.6 MiB**; un millón requiere **976.6 MiB**. No incluye textos, SQLite, páginas en caché, IDs, diccionarios, grafo, proceso del modelo ni copias transitorias.

Por ello, cargar todos los vectores en una matriz RAM puede empeorar equipos de 4 GB aunque baje la latencia. Comparar barrido SQLite por bloques y caché acotada antes de introducir una copia completa residente. Un archivo mapeado evita una carga ansiosa completa, pero sus páginas y fallos de página siguen teniendo coste. Tipos FP16/INT8 reducen payload; cambiar precisión es otro experimento de calidad, independiente de SIMD o HNSW, y requiere un artefacto derivado identificado.

### Actualizaciones, filtros y recuperación

SQLite debe seguir siendo la fuente de verdad. Un índice ANN auxiliar necesita IDs estables, perfil exacto, dimensión, generación y versión del esquema. Una sustitución de documento debe retirar sus fragmentos anteriores e incorporar los nuevos sin exponer una mezcla; registrar deltas y reconstruir el derivado tras una interrupción es preferible a corromper el índice fuente. No indexar pendientes como documentos completos por accidente.

Aplicar raíz, alcance y vigencia con la misma semántica en ambos rankings. En ANN, comparar predicado durante recorrido contra particionado y sobreobtención; nunca presentar el filtrado posterior como garantía de recall. Un top20 de fragmentos puede contener un solo archivo: la unidad final sigue siendo documento, con mejor fragmento y deduplicación.

## Ensayo mínimo para decidir, sin esperar todo el índice

Construir un corpus de evaluación aislado y versionado con 10000, 50000 y 230000 vectores cuando estén disponibles. Vectores sintéticos sirven para rendimiento, no para calidad semántica. Usar consultas juzgadas en español para nombres exactos, comandos/apps, códigos raros, paráfrasis y filtros por raíz/alcance; incluir archivos borrados/modificados.

Comparar: referencia escalar actual; exacto SIMD FP32 con memoria acotada; híbrido BM25+RRF; y sólo después ANN. Medir p50/p95 por etapa, inicio frío/caliente, memoria máxima total y del modelo por separado, tamaño en disco, coste de alta/borrado y cancelación. Para ANN medir recall de documentos frente al exacto con los mismos filtros; para relevancia medir nDCG@10/MRR con juicios, que no equivale a recall ANN. Sin estas mediciones no fijar umbrales mágicos para cambiar a grafo ni prometer una aceleración determinada.

Una prueba real corta verifica que el recorrido funciona; no demuestra calidad equivalente ni rendimiento al crecer. Generar embeddings más deprisa sigue requiriendo investigación separada del backend/modelo, batching compatible y reutilización. La recuperación propuesta permite aprovechar antes lo ya indexado y conservar un modo léxico útil sin cargar el modelo.
