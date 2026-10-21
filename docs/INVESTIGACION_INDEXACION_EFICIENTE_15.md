# Scout en una PC modesta: indexar menos trabajo y acotar el coste

Investigación del 17 de octubre de 2026. Propuesta basada en código local y cinco fuentes primarias consultadas; no incorpora cambios de aplicación, modelos descargados ni benchmarks nuevos. Las capacidades descritas en las fuentes actuales no se suponen presentes en las versiones fijadas de Scout.

La prioridad propuesta es reducir inferencias repetidas y sostener respuesta de teclado/búsqueda bajo un presupuesto de memoria. Cambiar de runtime o comprar una GPU no reemplaza ese trabajo. Para una PC sin acelerador, la búsqueda por nombre/texto debe seguir disponible mientras la semántica se completa progresivamente; no presentar un índice parcial como cobertura total.

## Lo que ya hace Scout y no debe anunciarse como nuevo

Lectura del estado actual de `src/Scout.App/SemanticSearch.cs`, `src/Scout.Core/SemanticStore.cs`, `src/Scout.App/SemanticEngineSession.cs` y `semantic/embedding_worker.py`:

- `CurrentPaths` omite documentos guardados cuya firma y perfil siguen vigentes. La firma actual combina fecha, bytes, título y raíz; no es un hash del contenido.
- `semantic_pending` conserva checkpoints por ruta/firma/perfil/ordinal. La consolidación del documento es transaccional y un documento largo parcialmente guardado todavía no se anuncia buscable.
- `Reusable` recupera fragmentos exactamente iguales del mismo documento, título y perfil; la pasada también mantiene reutilización en memoria. No es una caché persistente compartida entre documentos.
- La lectura anticipada ya prepara **un documento** mientras se trabaja en el anterior. Preparación/inferencia/guardado de cada grupo aún se esperan secuencialmente; no hay un pipeline general de colas acotadas entre esas etapas en la ruta examinada.
- Ya existe prioridad de consulta entre grupos, pausa, comprobación de cambios antes/después de inferencia y liberación del modelo inactivo.
- El worker FP32 ya calibra microlotes 1/2/4/8, limita solicitudes a ocho textos, baja ante OOM y mantiene modelo/precisión/perfil. En la sesión medida eligió 1; no elevar límites a ciegas.
- Los perfiles nativos verificados usan índices separados. La fachada todavía exige dimensión `SemanticWorker.Dimension` (256); no acepta automáticamente un modelo distinto de 384 dimensiones.
- La recuperación actual recorre vectores compatibles y conserva el mejor fragmento por archivo. Acelerar esa consulta no reduce por sí mismo el coste de generar embeddings.

La evidencia real anterior se encuentra en [VALIDACION_MOTOR_LOCAL_13.md](VALIDACION_MOTOR_LOCAL_13.md): FP32 de una entrada rindió más que lote cuatro en aquella muestra; Q8 NVIDIA tuvo una primera vuelta lenta conservada, AMD fue lenta y la ruta CPU solicitada tampoco equivale a velocidad instantánea. Son mediciones de esta laptop, no un benchmark de una “potato PC” ni una garantía para otro equipo.

## Prioridades propuestas

| Orden | Cambio | Qué conserva / qué cambia | Aceptación antes de activar |
|---|---|---|---|
| P0 | Medir inferencias necesarias y coste de cada etapa; caché global exacta y hash incremental | Conserva entradas y perfil cuando hay igualdad exacta | Contadores de hits reales, mismos archivos/resultados, reinicio y cambio de título/perfil correctos |
| P1 | Pipeline pequeño con contrapresión y un escritor; reserva de turnos de consulta | Conserva texto, cobertura y checkpoints; cambia planificación | RAM acotada, cancelación/cambio de archivo sin escrituras obsoletas, p95 de consulta durante indexación |
| P2 | Agrupar por longitud/token-budget dentro de una ventana pequeña | Conserva inputs; cambia agrupación/orden y puede cambiar redondeo numérico | Comparación contra baseline, tokens efectivos/padding, beneficio wall total sin deteriorar interacción |
| P3 | Modo CPU experimental con encoder compacto y evaluación ONNX INT8 frente a Q8 actual | Cambia modelo o representación; exige índice/perfil propio | Cobertura sin truncado silencioso, relevancia humana ES/EN/código, RAM/carga/latencia medidas en hardware modesto |
| P4 | Límites de chunk guiados por contenido/estructura | Cambia fragmentación y contexto semántico | Reindexado experimental, estabilidad ante inserciones y calidad/fragmentos totales comparados |

No hay multiplicadores prometidos. Si una etapa no consume tiempo apreciable o no tiene duplicados, optimizarla no produce un ahorro importante. Primero cuantificar cuánto trabajo puede evitarse.

## P0: caché global exacta por input completo y perfil

Propuesta propia para Scout: una clave compuesta por `profile_id + SHA256(input_UTF8_exacto) + dimensión`, donde el input incluye título y prefijos efectivos, no solo el cuerpo. Guardar suficiente información para comparar igualdad exacta del input, comprobar dimensión/norma/valores finitos y detectar entradas corruptas. Si se usa un hash como índice, tratar una discrepancia de bytes como miss, nunca como permiso de reutilización. Sin normalizar espacios, mayúsculas o Unicode para fabricar equivalencia.

Separar dos identidades:

1. Input/vector inmutable identificado por perfil y contenido exacto.
2. Referencia del documento: ruta, firma actual, ordinal y evidencia. Varios documentos pueden referenciar el mismo vector sin dejar de ser resultados independientes.

Conservar los filtros por raíz y el mejor fragmento por archivo. Borrar un archivo elimina su referencia, no el vector todavía usado por otro. La limpieza de entradas sin referencias requiere límite de disco y coordinación con lectores; no cargar toda la caché en RAM. Una primera versión puede ser un almacenamiento local acotado, con migración reversible, antes de cambiar el esquema de los índices existentes.

Hay un límite relevante: dos copias del mismo cuerpo con **distinto título** producen inputs distintos en Scout y no pueden compartir embeddings bajo esta regla. El porcentaje de texto repetido no es automáticamente porcentaje de inferencias ahorrables. Reutilizar pese a distinto título sería otro experimento de representación, no una optimización equivalente. Medir hits sobre inputs completos y bytes guardados adicionales antes de diseñar una caché grande.

Si más adelante hay preparación concurrente, añadir coalescencia de solicitudes idénticas en vuelo: un cálculo por clave y varios consumidores. Una consulta con prefijo diferente no comparte entrada con un documento solo porque su texto coincida. La cancelación de un consumidor no debe cancelar un cálculo que otro necesita.

El antecedente primario es la especificación de Xet: utiliza límites deterministas y hashes para compartir contenido. Aplicar esa idea a inputs de embeddings es una **propuesta para Scout**, no una capacidad de caché semántica proporcionada por Xet. No se propone subir documentos ni instalar su cliente. [Especificación primaria de chunking Xet](https://huggingface.co/docs/xet/chunking).

### Hash incremental antes de cambiar los chunks

Primer paso conservador: cuando un archivo candidato cambie, comparar el hash del texto extraído y del input preparado antes de volver a inferir. Si solo cambió metadato/fecha pero el input es idéntico, actualizar la firma/referencia de forma atómica reutilizando vectores válidos. Cambiar el título invalida el input aunque el cuerpo sea idéntico.

El hash del archivo fuente y el del texto extraído responden preguntas distintas. Un hash de bytes original permite reconocer fuentes idénticas, pero no justifica reutilizar una extracción hecha con otra versión/política. Hashing también consume E/S/CPU; no releer cada archivo entero continuamente. Usar candidatos del seguimiento de cambios y una reconciliación acotada, con verificaciones de vigencia alrededor de extracción/inferencia/commit. Ni un evento de watcher ni fecha/tamaño por sí solos prueban que el contenido no cambió.

Pruebas necesarias: renombrado, mismo nombre en otra raíz, cambio solo de fecha, edición manteniendo tamaño, cambio de título, corrupción de caché, cambio de precisión/perfil, borrado con referencias compartidas y modificación durante una tarea.

## P1: pipeline acotado, no más modelos ni todos los núcleos ocupados

Propuesta: productor de snapshots → cola pequeña de inputs preparados → **un** motor activo → cola de resultados → **un** escritor SQLite. Limitar por bytes y tokens además del número de elementos: dos documentos enormes pueden superar el presupuesto aunque la cola tenga capacidad dos. Empezar con una preparación y una escritura pendientes; ampliar solo si una medición demuestra espera evitable.

Cada sobre debe conservar `generation`, perfil, documento/firma, ordinal e input-hash. El escritor vuelve a verificar vigencia y descarta resultados obsoletos. Los checkpoints solo se confirman al persistirse; una cola llena bloquea al productor en lugar de consumir toda la memoria. Al cancelar: dejar de producir, invalidar la generación, cerrar canales y conservar únicamente lo ya confirmado. No prometer que cancelar detiene instantáneamente un kernel ya iniciado.

La consulta debe poder tomar turno antes del siguiente grupo de indexación; fijar un presupuesto de duración de grupo observado, no solo ocho textos. No hay preempción gratuita de una llamada activa. En CPU probar pocos hilos, evitar varios workers con el mismo modelo y conservar capacidad para UI/lector. Multiplicar procesos de extracción/tokenización puede aumentar RAM y contención; en Windows hay que verificar arranque/serialización y cierre del árbol propio.

La guía primaria de PyTorch explica transferencias asíncronas y memoria fijada, pero advierte que el pinning explícito puede perjudicar y que las lecturas CPU de transferencias asíncronas deben sincronizarse correctamente. No activar `pin_memory/non_blocking` por receta ni extrapolarlo a un servidor llama.cpp. [Guía primaria PyTorch](https://docs.pytorch.org/tutorials/intermediate/pinmem_nonblock.html).

Aplicación propuesta: instrumentar tiempo esperando preparación, motor y escritor, ocupación máxima de colas y RAM del árbol completo. Optimizar transferencia CPU/GPU solamente si esa espera aparece en el perfil; en una PC solo CPU esa etapa GPU no existe. Aceptar la mejora si reduce wall completo conservando respuesta de búsqueda, no solo si sube utilización de CPU/GPU.

## P2: longitud de tokens y grupos dentro de una ventana pequeña

No sustituir 3.000 caracteres por un recorte menor para presumir velocidad. Propuesta: conservar cada input exacto, obtener longitud con el tokenizer efectivo, ordenar temporalmente una ventana acotada en grupos de longitud similar y restaurar la correspondencia original por identidad/ordinal. Meter en un grupo únicamente lo que cabe en el presupuesto de tokens/VRAM y tiempo. No cargar ni tokenizar todo el corpus para ordenar globalmente.

Medir primero si la versión instalada de `SentenceTransformer.encode` ya ordena entradas internamente. El beneficio nuevo tendría que provenir de una ventana que abarque solicitudes/documentos o de evitar relleno que todavía exista, no de anunciar otra vez una optimización de la biblioteca. Contar el coste de tokenizar adicionalmente; no asumir que estimar tokens por caracteres sustituye al tokenizer.

La documentación de Sentence Transformers describe que longitudes mezcladas generan relleno y que unpadding requiere arquitectura/versiones compatibles; no prueba que EmbeddingGemma 2 ni el paquete fijado de Scout lo soporten en Windows. La misma fuente indica exportación ONNX, cuantización dinámica INT8 y que, fuera de su wrapper, pooling/normalización deben conservarse explícitamente. [Documentación primaria de eficiencia](https://sbert.net/docs/sentence_transformer/usage/efficiency.html).

Riesgos propios: una ventana grande retrasa documentos cortos, puede aumentar recomputación al cancelar y complejiza la consolidación de cada documento. El orden/lote también puede alterar redondeo sin cambiar intención matemática. Comparar vectores, ranking por archivo y cobertura; conservar una referencia estable antes de promover. Mantener lote 1 cuando resulte mejor, como ocurrió en la medición local.

## P3: CPU compacta, ONNX INT8 y llama.cpp Q8 son experimentos distintos

Para un equipo modesto hay dos preguntas separadas: ejecutar el mismo modelo de manera más eficiente, o aceptar otro encoder más económico con una calidad medida diferente. INT8 y Q8_0 no designan el mismo formato ni garantizan mismos errores/operadores. Cuantizar pesos tampoco equivale a comprimir los vectores almacenados; reducir dimensión de salida no elimina automáticamente el coste del encoder.

La fuente primaria de llama.cpp declara implementación C/C++, extensiones SIMD CPU, cuantizaciones y backends GPU; su licencia de runtime es MIT. Eso no certifica velocidad para cualquier GGUF, ISA/CPU o paquete Windows, ni concede automáticamente licencia sobre los pesos. [Repositorio oficial llama.cpp](https://github.com/ggml-org/llama.cpp).

Candidato concreto de investigación CPU: `sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2`. Su ficha declara 50 idiomas, Apache-2.0, 384 dimensiones y `max_seq_length=128`. Es un candidato para comparar, no una recomendación de sustitución: esas características no demuestran buena recuperación del corpus ES/EN/código de Scout. [Ficha primaria del modelo](https://huggingface.co/sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2).

El contexto corto del candidato es una restricción decisiva. No enviarle los actuales inputs de 3.000 caracteres permitiendo truncado silencioso: perdería cobertura y el supuesto ahorro sería engañoso. Un ensayo de cobertura equivalente necesita fragmentación por sus tokens, offsets de evidencia y posiblemente muchos más fragmentos; medir bytes/documentos completos por segundo y coste total, no comparar solo fragmentos/s. Su encoder de paráfrasis tampoco debe suponerse óptimo para consultas asimétricas, código o negaciones.

Experimentos propuestos, cada uno con perfil/índice propio y baseline FP32 preservado:

| Ensayo | Qué comprobar primero | Qué no inferir |
|---|---|---|
| EmbeddingGemma 2 actual → ONNX FP32/INT8 | Exportación real, operadores, tokenizer, prefijos, pooling, normalización, revisión y contexto equivalentes | Que el wrapper genérico ya soporte esta arquitectura o que INT8 mantenga automáticamente relevancia |
| Encoder compacto multilingüe en CPU → ONNX FP32/INT8 | Cobertura por tokens, idioma/código y dimensión; comparar FP32 del mismo candidato antes de atribuir efecto a INT8 | Que bajar parámetros o latencia de una frase conserve calidad de documentos largos |
| GGUF Q8 actual en CPU / GPU disponible | Versión/ISA/backend efectivo, input completo, tokens, arranque, RAM y perfil aislado | Que “nativo” o “GPU integrada” signifique más rápido en cualquier PC |

La fachada de Scout hoy valida 256 dimensiones. Un candidato de 384 requiere generalizar/verificar ese contrato y almacenamiento antes de integrar, no truncar sus vectores a 256 sin que el modelo lo garantice. Primero hacer el ensayo externo, fijar perfiles y calidad; ninguna conversión de índice productivo en el sitio.

En Windows fijar runtime, arquitectura y flags ISA reales del equipo objetivo. No distribuir un artefacto AVX512 como universal; comprobar las rutas x64/ARM64 que se decidan soportar, RAM de proceso+descendientes y comportamiento bajo presión. La compatibilidad de ONNX Runtime/exportadores/paquetes con el modelo concreto se valida, no se deduce de que un repositorio contenga una carpeta ONNX.

Licencias: MIT del runtime llama.cpp y Apache-2.0 del candidato no sustituyen la revisión de pesos, tokenizer, conversiones, DLLs y avisos de terceros de la revisión exacta que se empaquete. La licencia del GGUF no se infiere de la del ejecutable. La propuesta no añade redistribuciones ahora.

## P4: content-defined chunking frente a segmentación semántica

La especificación Xet usa Gearhash para límites dependientes del contenido, con tamaños orientados a almacenamiento (objetivo de aproximadamente 64 KiB). Esas unidades no son ventanas recomendadas para embeddings. [Fuente primaria Xet](https://huggingface.co/docs/xet/chunking).

Inferencia/propuesta para Scout: los actuales cortes de posición fija pueden desplazarse tras una inserción al principio y hacer que muchos inputs dejen de coincidir. Límites estables por párrafo/sección o una variante CDC sobre texto extraído podrían conservar más unidades tras ediciones locales. Sin embargo, ambos cambian contexto, fragmentación y ranking; no mantienen el perfil actual como si nada cambiara. Un hash rápido de borde no reemplaza un hash fuerte del contenido para igualdad/integridad.

Separar dos capas posibles: CDC de almacenamiento para reutilizar extracción/bytes, y segmentación semántica para lo que realmente ve el encoder. La primera no vuelve equivalente una segunda distinta. No fragmentar DOCX/PDF comprimidos arbitrariamente para inferir correspondencia textual; usar la representación extraída versionada y offsets trazables.

Posponer este cambio hasta medir cuánto pierde la caché exacta tras ediciones pequeñas. Pruebas propias propuestas: insertar una línea al principio, editar una sección central, cambiar encabezado, PDF con saltos de línea/OCR, código con comentarios y JSON minificado. Comparar cobertura, porcentaje de inputs preservados, fragmentos totales y Recall/nDCG con anotaciones; no elegir solo por ratio de deduplicación.

## Secuencia de entrega recomendada

1. Auditoría local de inputs necesarios: tasa de igualdad exacta global, cambios reales de texto versus metadatos, distribución de tokens y tiempos de espera. No requiere inferencia nueva para inventariar hashes, pero sí presupuesto de lectura.
2. Caché/hash incrementales y pipeline pequeño con pruebas de integridad, consulta prioritaria, cancelación y límites de RAM. Una mejora de ejecución se acepta con entradas/perfil/cobertura conservados y wall medido.
3. Bucketing/token-budget comparado contra la calibración actual. Mantener la opción más simple si no mejora p95/tiempo total.
4. Banco CPU separado para un candidato compacto y ONNX, con calidad humana y dimensionamiento correcto. Conservar Q8/FP32 como perfiles distintos y opción de retorno.
5. Solo después, segmentación estable/CDC con perfil nuevo si las ediciones reales justifican su complejidad.

Los ensayos de una PC modesta deben registrar RAM disponible, ISA/CPU, almacenamiento, alimentación, arranque y uso durante indexación. Los presupuestos de memoria/hilos se fijan con medición del equipo objetivo, no a partir de que esta laptop tenga RTX 3060. Ninguna propuesta garantiza una aceleración concreta ni pérdida cero de calidad sin evaluación.

## Fuentes primarias consultadas

1. [Sentence Transformers: eficiencia, ONNX y cuantización](https://sbert.net/docs/sentence_transformer/usage/efficiency.html).
2. [PyTorch: transferencias asíncronas y memoria fijada](https://docs.pytorch.org/tutorials/intermediate/pinmem_nonblock.html).
3. [Hugging Face Xet: especificación CDC determinista](https://huggingface.co/docs/xet/chunking).
4. [Ficha de paraphrase-multilingual-MiniLM-L12-v2](https://huggingface.co/sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2).
5. [Repositorio oficial llama.cpp](https://github.com/ggml-org/llama.cpp).
