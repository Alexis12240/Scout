# Medición sobre texto ya extraído, sin esperar el índice completo

Estas herramientas son optativas y solo se ejecutan con rutas explícitas. El sampler no abre los documentos originales: usa texto que Scout ya extrajo. El benchmark no abre SQLite ni los índices de Scout; solo lee el corpus exportado y lanza su propio worker/servidor aislado. Las pruebas usan fixtures sintéticos y no cargan modelos ni GPU.

## 1. Fijar una muestra local

```powershell
python tools/sample_semantic_corpus.py --database C:\ruta\Scout\semantic.sqlite --out .evaluation/corpus-real-001.json --limit 48 --documents 24
```

El sampler abre SQLite con `mode=ro`, `query_only=ON`, timeout corto y una transacción de lectura cerrada antes de escribir la salida. No usa `immutable=1` sobre una base WAL activa, no ejecuta checkpoint y no modifica tablas. La consulta está acotada a 5.000 documentos candidatos y 15 segundos por defecto; esos límites son explícitos. SQLite puede necesitar los archivos WAL/SHM existentes para una lectura coherente. No debe copiarse solo el archivo principal de una base activa para sortearlos.

`semantic.sqlite` aporta documentos consolidados y sus fragmentos completos. Se excluye `semantic_pending`, y no se leen vectores. Si se indica expresamente `index.sqlite`, se reconoce la tabla `files` y se extraen fragmentos de su `body` ya guardado, con tamaño 3000/solape 350. No se mezclan bases automáticamente. En ese fallback las posiciones Python/SQLite son puntos de código Unicode: textos con caracteres astrales pueden diferir de los ordinales UTF-16 de C#; la entrada exportada permanece exacta para comparar motores, y no se reclama reutilización de ordinales del índice semántico.

Selección determinista: ventana de candidatos ordenada por ruta, reparto por tipo (PDF, Word, HTML, Markdown, código, JSON), luego estratos por bytes de fuente/longitud de texto y orden por hash de ruta+semilla. No equivale a una muestra aleatoria de toda la biblioteca; se informa el límite y cobertura. Se alternan fragmentos largos/cortos por documento y se evitan repeticiones artificiales para que JSON grande no monopolice la tanda. Si la base completada no contiene alguna familia, no se inventa representación.

El valor `document_text_characters` es la suma de longitudes de fragmentos del documento, incluido solape cuando existe, no la longitud única del original. `source_bytes` proviene de la firma/cache, no de una nueva lectura del archivo. Se conservan título y texto exactos; `input` replica `title: {title} | text: {text}` y tiene SHA256 UTF-8. Los IDs de ruta son opacos, pero **no son anonimización criptográfica de un corpus público**. La salida contiene contenido y títulos privados y debe permanecer local.

Se exige al menos 48 fragmentos de 24 documentos, con máximo 96 fragmentos. Si 24 documentos solo aportan un fragmento cada uno, aumentar `--documents 48`, manteniendo `--limit 48`, o ampliar cobertura. `--allow-small` existe para fixtures/diagnóstico y debe informarse si se usa en una medición. `--out` crea un archivo nuevo y falla si ya existe.

## 2. Medir cada backend por separado

Primero batch 1 en ambos motores, tres vueltas calientes, idéntico corpus y entradas:

```powershell
python tools/benchmark_corpus.py --corpus .evaluation/corpus-real-001.json --backend torch --python C:\ruta\semantic-runtime\.venv\Scripts\python.exe --torch-device cuda --repetitions 3 --batch-sizes 1 --out .evaluation/throughput-torch-001.json
python tools/benchmark_corpus.py --corpus .evaluation/corpus-real-001.json --backend llama --native-device Vulkan1 --repetitions 3 --batch-sizes 1 --out .evaluation/throughput-native-001.json
```

Los comandos muestran formato; no documentan una ejecución real. La segunda invocación usa por defecto los artefactos históricos locales de `.evaluation`: b11671 Vulkan y EmbeddingGemma-2 Q8_0. Se verifican SHA256 de GGUF y ZIP, además del contenido de cada archivo extraído del paquete (incluidas DLL). No hay descargas. Para otro paquete fijado, pasar `--server`, `--bundle-zip`, `--bundle-sha256`, y el modelo/huella si cambia; revisar expresamente compatibilidad y perfil.

PyTorch usa el worker existente con modelo/prefijos FP32 actuales, `kind=document`, modo estándar y caché offline. Se fuerzan `PYTHONUTF8=1` y `PYTHONIOENCODING=utf-8` incluso si el entorno padre define cp1252. stdout es JSON por líneas estricto; stderr va separado al log. Una salida UTF-8/JSON inválida se comunica como fallo al llamador y cierra inmediatamente el árbol propio, sin perder la excepción en el hilo lector ni esperar todo el timeout. Debe usar el dispositivo explícito; no se acepta fallback de CUDA a CPU como si fuera la misma medición. El runner registra huella del worker/model-lock y perfil devuelto. No cambia workers, preferencias, motores productivos ni bases. `standard` evita que una calibración 4/8 contamine el baseline; experimentos de lotes mayores se ejecutan aparte.

Cada invocación cierra su Job Object de Windows y los descendientes que creó, incluso ante timeout/error. Hay pruebas con proceso hijo real propio. No busca ni mata procesos ajenos. Si no puede asignar el proceso al Job Object, aborta. Los dos motores deben ejecutarse secuencialmente, con Scout sin indexar, no competir por GPU. Alternar orden entre invocaciones y registrar condiciones externas (alimentación, otra carga, temperatura si se mide). No inferir esas condiciones de una etiqueta del archivo.

El baseline HTTP envía un input por solicitud para no agotar contexto/no causal microbatch con lotes largos. Las pruebas de throughput agrupado son explícitas: `--batch-sizes 1 4` u `8` como máximo, ajustando `--context` según soporte/VRAM de esa compilación. No usar un lote cuyo total de tokens exceda contexto/microbatch; si falla, se registra fracaso y no se presenta una tanda parcial como mejora.

Para una futura invocación CPU explícita, `--native-device none` fija también `-ngl 0`; los dispositivos GPU mantienen `-ngl 99`. Cambiar el runner no altera procesos ya iniciados: el comando y la selección efectiva deben verificarse en el informe/log de cada ejecución.

Para medir la calibración real del worker en una ejecución separada, el runner acepta `--performance standard|maximum` (default `standard`) y lo pasa como `SCOUT_PERFORMANCE`. `--batch-sizes 8 --performance maximum --repetitions 3` permite que el worker calibre con ocho entradas. Su coste permanece dentro del wall/encode de la vuelta donde ocurra; `tuning_requests_included` lo cuenta y las filas brutas conservan `tuning_performed`. No se elimina esa vuelta para mejorar el resultado. El ajuste de rendimiento se registra como metadato y no renombra el perfil semántico FP32 devuelto por el worker.

## 3. Interpretar el informe

- `corpus_composition`: documentos/fragmentos/extensiones y rango real de caracteres por tipo; identidad por `corpus_sha256` común a ambos motores.
- `startup_ms`: creación del proceso y, en nativo, verificación de artefactos+carga+health. El worker PyTorch carga el modelo al recibir la primera solicitud.
- Primera solicitud real del corpus: warmup separado, no se incluye en las tres vueltas calientes. `startup_plus_first_request_ms` ofrece una medida comparable de la preparación observada más primer resultado, con la diferencia de alcance explicitada.
- Cada vuelta registra wall por solicitud, p50/p95, entradas/s y bytes UTF-8/s. El wall sumado corresponde a solicitudes de embedding: no es tiempo de indexación completa ni incluye extracción/persistencia SQLite.
- `reported_encode_ms`: suma solo si el worker reporta ese campo en todas las solicitudes. El HTTP no inventa encode_ms a partir de wall.
- Tokens/s solo si el motor devuelve `usage.prompt_tokens`; en caso contrario es `null`. No se estima tokenización con caracteres ni se simulan tokens del otro runtime.
- Desglose por tipo atribuye tiempo únicamente a solicitudes de una entrada; un batch mixto no se reparte artificialmente en tiempos por archivo.
- Las métricas GPU del asignador PyTorch son propias del runtime y no equivalen a memoria de proceso/driver de llama.cpp. El informe lo indica, sin comparar cifras no equivalentes.
- stderr emite JSON de arranque, warmup, inicio/fin de vuelta y progreso cada 16 entradas, sin imprimir texto/títulos del corpus.
- Futuras invocaciones registran `environment_start` y `environment_end`: fecha UTC, reloj monotónico, sistema/versión/arquitectura e intérprete Python. En Windows, `GetSystemPowerStatus` aporta AC/batería/porcentaje/ahorro y sus valores originales; desconocidos permanecen `null` o `available:false`. Son dos observaciones puntuales, sin temperatura ni carga CPU/GPU ajena. Los informes anteriores no se completan retroactivamente con datos que no se midieron. Ninguna vuelta atípica se elimina del JSON bruto.

No hay consultas anotadas ni qrels humanos en esta muestra. Se puede evaluar rendimiento de embeddings y robustez; no calidad de búsqueda, equivalencia de FP32/Q8 ni ausencia de pérdida. La herramienta `tools/evaluation/benchmark.py` cubre relevancia cuando exista un corpus realmente anotado.

Validación aislada: `python -m unittest discover -s tests -p test_real_corpus_tools.py -v` comprueba once casos con SQLite sintético, hashes antes/después, composición, entradas exactas, fallback, límites, vectores inválidos, ZIP/DLL alterados, protocolo, timeout y limpieza del árbol propio. Incluye acentos/π bajo cp1252 heredado y cierre inmediato por bytes UTF-8/JSON inválidos. No contiene mediciones de rendimiento real.
