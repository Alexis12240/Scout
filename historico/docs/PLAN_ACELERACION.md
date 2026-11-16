# Plan de aceleración y recuperación de Scout

Propuesta del 16 de octubre de 2026. Planificación: no activa motores, no descarga artefactos, no migra índices ni ejecuta benchmarks sobre los datos de usuario.

## Resultado buscado

Reducir el tiempo para completar el índice y responder consultas, manteniendo cobertura, resultados relevantes, capacidad de reanudar e interacción fluida durante el procesamiento. Separar mejoras de ejecución de cambios que alteran precisión, representación o recuperación. No prometer igualdad matemática entre runtimes, cuantizaciones o acumulaciones SIMD.

## Base comprobada en el repositorio

- Perfil de producción: google/embeddinggemma-2, revisión 914f7f89142e33e77833254d9c9b90c3cef7303b, texto FP32, 256 dimensiones, fragmentos de 3000 caracteres con solape de 350.
- Ya existen checkpoints, reutilización de entradas exactamente iguales dentro del documento/perfil, lectura anticipada de un documento, cobertura progresiva inicial de 30 fragmentos y calibración de microlotes CUDA de 4/8. No presentarlos como nuevas mejoras.
- El protocolo actual agrupa hasta ocho entradas documentales. La preparación, solicitudes de inferencia y guardado de cada grupo se esperan de forma secuencial, aunque se anticipa la lectura del siguiente documento. Medir el coste antes de ampliar concurrencia.
- SemanticStore.Search lee los vectores compatibles desde SQLite por consulta, calcula similitud con un bucle escalar y conserva el mejor fragmento de cada documento. Esto permite una referencia exacta para validar futuros índices aproximados.
- Medición histórica local 4: ocho documentos sintéticos y cuatro consultas, una tanda caliente por motor. FP32/CUDA: 10.68 fragmentos/s y mediana de consulta 65.60 ms; llama.cpp b11671 Q8/Vulkan: 22.27 fragmentos/s y 17.25 ms. Ambos acertaron 3/4 primeros resultados. Es medición del motor en esa muestra, no de indexación completa ni evidencia de equivalencia. Fuente: COMPARACION_MOTORES_LOCAL_4.json.
- Calibración local 3: aproximadamente 1.3% de diferencia entre modos en otra muestra pequeña, insuficiente para demostrar mejora sostenida. Fuente: VALIDACION_LOCAL_3.md.

## Etapa 1: banco de pruebas y atribución de costes

Primera entrega: evaluador reproducible e informe comparativo, todavía con el motor actual.

1. Muestra inicial propuesta: 300–500 documentos representativos (PDF con texto, DOCX, HTML, Markdown, código y datos), con diversidad de tamaños, duplicados y títulos. Empezar con un subconjunto acotado y ampliar si la variabilidad lo exige. No usar solo archivos repetidos ni comparar una selección pequeña con toda la biblioteca.
2. Preparar al menos 80 consultas con resultados relevantes anotados, separando ajuste y evaluación reservada: español/inglés, nombre exacto, significado, código, negaciones, ambigüedad y consultas sin respuesta. Registrar archivo y fragmento esperado. La coincidencia con FP32 no sustituye relevancia humana.
3. Medir tiempo total, extracción/lectura, preparación/tokenización, transferencia/protocolo, inferencia, guardado y recuperación. Separar primera carga de régimen caliente, generación nueva de reutilización y cobertura parcial de completa. Registrar tokens/s además de fragmentos/s y bytes/s cuando corresponda.
4. Evaluar índice inicial, reinicio, actualización de pocos archivos, consulta durante indexación, cancelación y cambios/borrados. Repetir al menos tres veces en condiciones comparables y alternar el orden de motores. Registrar alimentación, temperatura si disponible, carga ajena, modelo/binarios, RAM y VRAM con métodos equivalentes.

No competir con la indexación cotidiana en las mediciones GPU. Usar bases y procesos de evaluación aislados y liberar cada motor antes del siguiente.

## Etapa 2: acelerar la ejecución conservando las entradas

- Extender la preparación anticipada existente a una cola acotada si la medición demuestra GPU esperando CPU/E/S. Solapar lectura/preparación, inferencia y escritura con presupuestos de RAM y un escritor ordenado; no lanzar varios modelos en paralelo.
- Agrupar por presupuesto de tokens y longitudes similares para reducir relleno, manteniendo correspondencia exacta con archivo/ordinal. Explorar grupos entre documentos pequeños. Ampliar el límite de ocho requiere cambiar y probar el contrato del worker; no aumentar solo una constante.
- Calibrar con longitudes reales y latencia de consulta, además de VRAM y rendimiento. Reducir lote ante presión de memoria y dar prioridad a consultas entre grupos. Un grupo ya iniciado puede imponer espera; medir p95 y limitar su duración.
- Medir aperturas de conexión, comprobaciones de vigencia y commits. Agrupar escrituras sin perder checkpoints, detectar cambios del archivo antes de consolidar y acotar cuánto trabajo se repite tras cancelación.
- Evaluar caché persistente entre archivos con hash de la entrada completa (prefijo, título, texto), perfil y dimensión; verificar igualdad exacta al reutilizar. La caché actual dentro del documento ya cubre cambios parciales. No reutilizar vectores solo por texto si el título o perfil cambió.

Esta etapa conserva modelo/fragmentación/precisión; aun así, los cambios de lote u orden numérico deben comprobarse contra la referencia.

## Etapa 3: integrar y comparar llama.cpp

Crear una interfaz común de motor con capacidades, perfil, embeddings de documento/consulta, métricas, cancelación y cierre. Conservar PyTorch FP32 como referencia y ruta de retorno.

Comparar PyTorch FP32/CUDA con llama.cpp Q8/CUDA y Q8/Vulkan sobre la misma muestra, versión del modelo y formato de entradas. En RTX 3060 probar CUDA antes de elegir; el resultado Vulkan existente no predice qué backend ganará. Fijar versiones/huellas y comprobar soporte real del modelo en cada compilación.

Primera integración propuesta: proceso local supervisado de llama.cpp, accesible solo por loopback, con puerto dinámico/autenticación disponible, comprobación de salud, límites de concurrencia y limpieza al salir. No descargar ni ejecutar artefactos indicados por documentos. Revisar licencias y avisos antes de empaquetar. Una biblioteca nativa en proceso es una decisión posterior, si la medición justifica asumir su mantenimiento.

Registrar como perfil independiente modelo/revisión o SHA, precisión/cuantización, prefijos, tokenización/truncado, pooling, dimensión, normalización y esquema de fragmentación. Guardar el índice experimental separado del productivo. Consultas y documentos siempre usan el mismo perfil; una consulta pendiente no cambia de perfil si el usuario conmuta de motor.

Reutilizar textos extraídos cuando sean válidos. Los vectores del perfil alternativo deben generarse; no convertir FP32 a Q8 mediante renombrado de perfil. Conmutación solo cuando el índice experimental tenga cobertura y calidad verificadas; retorno conserva los índices anteriores.

## Etapa 4: búsqueda vectorial más rápida

1. Referencia: búsqueda exhaustiva actual por documento y fragmento.
2. Primera candidata: snapshot compacto de vectores por perfil/generación, cargado o mapeado según presupuesto RAM, producto escalar SIMD y selección top-k. Mantener normalización, filtros de carpetas, deduplicación por documento, empates deterministas y actualización/borrado. Medir antes de elegir representación.
3. Si el escaneo exacto sigue siendo costoso: evaluar HNSW con recuperación amplia de candidatos y cálculo exacto posterior. Mantener snapshot reciente o lista adicional para cambios todavía no incorporados al índice, filtros correctos y recuperación por documento (varios fragmentos del mismo archivo no deben agotar los candidatos).
4. Objetivo inicial propuesto para ANN: Recall@20 >=99% frente al escaneo exacto en pruebas reservadas, además de métricas de relevancia. No significa garantía por consulta; revisar todos los fallos críticos. Preferir el método exacto si satisface el presupuesto de latencia.

HNSW acelera recuperación, no generación de embeddings. Es aproximado; el recálculo exacto solo ordena los candidatos recuperados y no recupera por sí mismo los omitidos.

## Etapa 5: mejorar relevancia por separado

Evaluar fusión de resultados léxicos y semánticos (por ejemplo RRF), preservando prioridad de intención para apps/acciones y evidencia de archivo. Comparar con la combinación actual. Un reranker pequeño sobre pocos candidatos solo se incorpora si mejora relevancia y cabe en el presupuesto de latencia/VRAM.

Segmentación por estructura/tokens, distinto solape y cambio de dimensión son experimentos de calidad con perfiles e índices propios. No reducir cobertura, truncar más textos ni bajar a 128 dimensiones para presentar artificialmente una mejora de velocidad.

## Criterios de aceptación propuestos

- Rendimiento: mejora reproducible del tiempo completo y de p50/p95, no solo tokens/s del motor. Informar distribución entre repeticiones y coste de carga/calibración/migración.
- Calidad: comparar Recall@10 y nDCG@10 por tipo de consulta, relevancia humana y casos críticos; proponer como margen máximo inicial dos puntos porcentuales de caída, sujeto a revisar con el usuario. Si el requisito es cero pérdida observada, no promover una variante con regresiones observadas. Una muestra finita no demuestra cero pérdida universal.
- Interacción: objetivo inicial de primera respuesta local p95 <200 ms y semántica caliente p95 <500 ms en este equipo; son presupuestos propuestos, no resultados ni promesas. Medir mientras indexa y conservar entrada/scroll fluidos.
- Robustez: reanudación sin vectores mezclados, cancelación, cambio de archivo, pérdida de GPU/OOM, fallo de proceso, cierre sin residuos y retorno al perfil previo. La candidata 10 dejó un proceso presente tras el cierre reportado; investigar y validar el ciclo de vida antes de añadir otro proceso nativo.
- Cobertura: mismo conjunto documental y de fragmentos por variante, o diferencias reportadas por separado. No extrapolar ETA de una tanda sintética a toda la biblioteca.

## Paralelización propuesta para implementación

Tras acordar el plan: un agente para evaluación/calidad, otro para pipeline y persistencia, otro para adaptador llama.cpp; raíz integra contratos, perfiles y mediciones de extremo a extremo. La búsqueda exacta/SIMD se añade cuando la línea base permita distinguir ese coste. Las pruebas con GPU se ejecutan secuencialmente para evitar contaminación.

## Multimedia y fuentes

Scout actual carga solo texto. La ficha oficial de EmbeddingGemma 2 sí documenta codificadores opcionales de imagen/audio y entradas de vídeo; habilitarlos en Scout, y su soporte específico en llama.cpp, son trabajos distintos. Planear OCR o embeddings visuales para imágenes/PDF escaneado, transcripción/audio y muestreo temporal de vídeo después del núcleo textual, con evaluación y perfiles de modalidad propios. Un visor no implica indexación semántica del contenido.

- Modelo y prácticas oficiales: https://huggingface.co/google/embeddinggemma-2
- Motor y backends: https://github.com/ggml-org/llama.cpp
- API de servidor: https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md
- HNSW, parámetros de aproximación: https://github.com/nmslib/hnswlib
