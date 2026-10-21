# Evaluador reproducible de recuperación

Herramienta local de atribución y calidad de la etapa 1. No ejecuta modelos, no accede a SQLite, no escanea carpetas, no descarga artefactos y no usa GPU. Solo lee archivos expresamente enumerados para crear/verificar un manifiesto y puntúa rankings ya registrados por un adaptador independiente.

Las 14 pruebas de `tests/test_evaluation_benchmark.py` usan documentos, relevancias y tiempos **sintéticos**. Validan la herramienta; no miden calidad, velocidad, igualdad de motores ni mejoras sobre Scout.

## Uso

Desde la raíz del repositorio:

```powershell
python tools/evaluation/benchmark.py manifest --spec corpus-spec.json --root C:\ruta\corpus --out corpus-manifest.json
python tools/evaluation/benchmark.py report --manifest corpus-manifest.json --run engine-run.json --verify-root C:\ruta\corpus --k 1 10 20 --out report.json
python -m unittest discover -s tests -p test_evaluation_benchmark.py -v
```

Las rutas de salida son explícitas. El informe no abre fuentes salvo que se pase `--verify-root`; esa opción verifica de nuevo los SHA256 de los archivos y falla si cambiaron. Los manifiestos contienen texto exacto y anotaciones potencialmente sensibles: mantenerlos locales. El llamador debe elegir una salida distinta de los originales.

## Corpus / entradas exactas

`corpus-spec.json` tiene estas claves, sin campos desconocidos:

```json
{
  "schema_version": 1,
  "name": "nombre-del-corpus",
  "evidence_kind": "human_annotated",
  "input_contract": {
    "document_prefix": "title: ",
    "query_prefix": "task: search result | query: ",
    "chunker": {"name": "character", "version": "1", "size": 3000, "overlap": 350, "unit": "characters"}
  },
  "documents": [
    {"id": "documento-001", "source_path": "subcarpeta/archivo.pdf", "chunks": [
      {"ordinal": 0, "input": "title: Título | text: texto exacto preparado"}
    ]}
  ],
  "queries": [
    {"id": "consulta-001", "input": "task: search result | query: consulta exacta", "split": "evaluation", "category": "meaning-es", "answerable": true,
     "qrels": [{"document_id": "documento-001", "relevance": 3, "chunk_ordinals": [0]}]}
  ]
}
```

El ejemplo muestra el formato, no constituye corpus evaluado. `evidence_kind` acepta `synthetic`, `human_annotated`, `unreviewed`; la etiqueta la proporciona el autor y la herramienta no certifica la anotación humana. `split` separa `tune` y `evaluation`, sin mezclarlos en métricas agregadas. Las consultas sin respuesta usan `answerable:false` y `qrels:[]`.

El llamador entrega los fragmentos completos **ya preparados**, incluyendo título y prefijos exactos. La herramienta no reconstruye ni extrae contenido y no puede demostrar que la extracción corresponde al original. Guarda SHA256 del archivo fuente, tamaño en bytes y SHA256 UTF-8 de cada entrada documental y consulta. Los ordinales son contiguos desde cero. No se admiten rutas absolutas, escapes `..` ni enlaces cuya ruta resuelta salga de la raíz explícita.

Relevancia por archivo: entero de 1 a 4. Los archivos omitidos son no relevantes bajo esta anotación; no se confunde ausencia de anotaciones con verdad universal. `chunk_ordinals` opcional conserva trazabilidad de evidencia esperada, pero no altera la métrica por archivo. El manifiesto agrega `source_sha256`, `source_bytes`, `input_sha256` y `manifest_sha256`. La huella global usa JSON UTF-8 con claves ordenadas, sin espacios y `ensure_ascii=False`, excluyendo únicamente el propio `manifest_sha256`.

## Contrato para adaptadores FP32 / llama.cpp / recuperación

Cada ejecución entrega un JSON independiente:

```json
{
  "schema_version": 1,
  "manifest_sha256": "64 dígitos hexadecimales del manifiesto",
  "profile": {
    "model_id": "google/embeddinggemma-2",
    "model_revision": "revisión exacta",
    "artifact_sha256": "64 dígitos hexadecimales del artefacto",
    "runtime": "llama.cpp",
    "runtime_version": "commit/build exacto",
    "backend": "CUDA",
    "precision": "Q8_0",
    "dimensions": 256,
    "pooling": "valor efectivo",
    "normalization": "l2",
    "tokenizer_revision": "identidad exacta",
    "max_tokens": 2048,
    "truncation": "política efectiva",
    "input_contract": {"document_prefix":"title: ","query_prefix":"task: search result | query: ","chunker":{"name":"character","version":"1","size":3000,"overlap":350,"unit":"characters"}}
  },
  "profile_sha256": "huella canónica del objeto profile",
  "measurement": {
    "clock": "monotonic",
    "latency_scope": "consulta completa: preparación + embedding + recuperación",
    "cold_policy": "describir exactamente qué se reinició y qué cachés permanecieron",
    "environment": {"device":"identificación efectiva", "power":"estado observado"}
  },
  "samples": [
    {"query_id":"consulta-001", "phase":"warm", "repetition":0, "elapsed_ms":12.4,
     "stage_ms":{"preparation":0.4,"embedding":10.0,"retrieval":2.0},
     "results":[{"document_id":"documento-001","chunk_ordinal":0,"score":0.7}]}
  ]
}
```

Los números son ilustrativos. No usar el perfil de ejemplo como perfil efectivo. El adaptador calcula `canonical_sha256(profile)` con la función exportada o su equivalente exacto. Cada ejecución tiene un único perfil; documentos y consultas deben generarse con ese perfil y los hashes de entrada del mismo manifiesto. El evaluador valida perfil completo/huella y contrato de entradas; no puede demostrar a partir de rankings que un adaptador realmente usó el modelo declarado. Esa garantía corresponde a las pruebas del adaptador y al aislamiento de sus índices.

`phase` acepta `cold`/`warm`; `repetition` es entero no negativo. Cada pareja `(phase,repetition)` presente debe incluir **todas** las consultas una sola vez; no se permite omitir los casos lentos o fallidos. Una ejecución puede registrar solo warm si no midió cold: no se inventan fases. Para comparaciones reales, producir al menos tres repeticiones comparables y registrar el orden de motores y las condiciones en `environment`. El evaluador no inicia/reinicia procesos ni controla temperatura o cachés.

Resultados en orden descendente por score finito. Los empates conservan el orden observado del adaptador; no se reordenan para mejorar métricas. IDs y ordinales deben existir en el manifiesto; no puede repetirse un mismo fragmento. Varios fragmentos distintos de un mismo archivo son válidos: se colapsan conservando la primera aparición antes de puntuar. El adaptador debe recuperar candidatos suficientes para completar k **archivos**, no k fragmentos del mismo archivo.

Los tiempos son milisegundos finitos no negativos obtenidos con reloj monotónico. `stage_ms` es opcional y no se suma automáticamente: las etapas pueden solaparse y el adaptador debe explicar su alcance. `elapsed_ms` es la duración observada del alcance declarado, no la suma supuesta de etapas ni el tiempo completo de indexación si solo se midió consulta. Para indexación, guardar atribución de extracción/guardado y rendimiento en un registro separado; esta primera herramienta evalúa recuperación y latencia de consultas.

## Métricas / límites

- Recall@k: archivos relevantes recuperados entre los primeros k archivos únicos / todos los archivos anotados relevantes.
- nDCG@k: ganancia `2^relevance - 1`, descuento `log2(rank+1)` y ranking ideal con las mismas anotaciones.
- MRR: inverso del primer rango de archivo relevante en el ranking completo registrado, sin corte implícito.
- Consultas sin respuesta: métricas de relevancia `null`, excluidas del promedio, y tasa separada de rankings no vacíos. Esto no demuestra abstención calibrada: depende del umbral aplicado por el adaptador.
- Reporte de cada consulta conserva ranking por archivo, categoría, split, fase, repetición y métricas. Agregados por fase/split dan igual peso a cada consulta, sin mezclar tune con evaluation.
- Tiempos p50/p95 usan interpolación lineal de muestras ordenadas, separados por fase/split y por consulta; etapas conservan sus propios tamaños muestrales. Un p95 con pocas observaciones tiene poca estabilidad y no se presenta como garantía.

Las pruebas comprueban fórmulas con resultados manualmente conocidos, duplicación de fragmentos, consulta sin respuesta, separación tune/evaluation, cuantiles, entradas y archivos alterados, mezcla de perfiles, cobertura incompleta, resultados inválidos y CLI de extremo a extremo. No contienen mediciones de rendimiento real.
