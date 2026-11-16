# Motor local 13: medición de embeddings sobre texto real ya extraído

16 de octubre de 2026. Se completaron siete ejecuciones independientes con 48 fragmentos de 24 documentos, sin esperar a que terminara toda la indexación. Los resultados siguientes proceden de los JSON brutos indicados, conservados sin reescritura. Cada ejecución completó tres vueltas de los mismos 48 inputs, después de una primera solicitud de warmup. No hay qrels humanos ni medición de relevancia en esta tanda.

## Corpus y alcance

SHA256 común: `21a851269d85bb4bba0ecaa04140ab767879076b06448b5950b030f39409cee4`. Fuente: `.evaluation/corpus-real-013.json`, obtenido de `semantic.sqlite`, modo `ro`/`query_only`, documentos consolidados; no se muestrearon fragmentos pendientes ni se leyeron vectores. No se copian aquí textos, títulos ni el corpus privado.

La extracción de muestra examinó una ventana acotada a 5.000 documentos ordenados por ruta, con 3.233 candidatos de los tipos admitidos. Selección determinista por tipo y estratos de tamaño/longitud, alternando fragmentos largos y cortos, sin repetir artificialmente texto. Esta selección cubre seis familias, pero no constituye una muestra estadísticamente representativa de toda la biblioteca ni de documentos todavía no extraídos/completados. La firma de fuente y los inputs preparados tienen hashes; no se volvieron a abrir los originales para verificar que seguían vigentes.

| Familia | Extensiones | Documentos | Fragmentos | Caracteres por input (mín.–máx.) |
|---|---|---:|---:|---:|
| code | .m, .py | 4 | 9 | 1835–3045 |
| html | .html | 4 | 8 | 1823–3038 |
| json | .json | 4 | 9 | 395–3046 |
| markdown | .md | 4 | 8 | 1154–3025 |
| pdf | .pdf | 4 | 8 | 1117–3032 |
| word | .docx | 4 | 6 | 545–3061 |

El input común fue exactamente `title: {title} | text: {text}`, con título/texto extraídos guardados, no un texto sintético repetido. Los tamaños de la tabla incluyen ese formato. Los JSON largos participan realmente en las entradas y no se sustituyeron por resúmenes. La suma de longitudes documentales guardada por el sampler incluye solape; no equivale a caracteres únicos del archivo.

## Rendimiento por vuelta, sin eliminar observaciones

Cada celda triple corresponde a vueltas 1 / 2 / 3. Cifras transcritas de `summaries`, con seis decimales para presentación; los JSON conservan la precisión original. `Wall` es la suma de duración de las solicitudes de embedding, no extracción, guardado SQLite, tiempo de UI ni indexación completa. El lote indica entradas por solicitud externa; en adaptativo, el microlote interno elegido fue 1.

| Ejecución | Fragmentos/s: vueltas 1 / 2 / 3 | Wall por 48 entradas (s): 1 / 2 / 3 |
|---|---:|---:|
| FP32 CUDA, solicitud 1 (`014-torch`) | 6.900283 / 7.102397 / 7.097396 | 6.956237 / 6.758282 / 6.763043 |
| Q8 NVIDIA Vulkan1, inicial (`014-nvidia`) | 2.636520 / 14.930482 / 15.031698 | 18.205813 / 3.214900 / 3.193252 |
| Q8 AMD Vulkan0 (`014-amd`) | 0.142665 / 0.144028 / 0.143523 | 336.453026 / 333.269289 / 334.440439 |
| FP32 CUDA, solicitud 4 (`015-torch-b4`) | 4.525591 / 4.504463 / 4.491504 | 10.606349 / 10.656099 / 10.686843 |
| Q8 NVIDIA Vulkan1, repetición (`015-nvidia`) | 15.368476 / 14.878621 / 15.127621 | 3.123277 / 3.226105 / 3.173004 |
| Q8 CPU solicitada (`none`) (`015-cpu`) | 0.721799 / 0.696837 / 0.711812 | 66.500521 / 68.882638 / 67.433504 |
| FP32 CUDA adaptativo, solicitud 8 / microlote 1 (`016-torch-adaptive`) | 3.279556 / 7.497129 / 7.010696 | 14.636127 / 6.402451 / 6.846682 |

La primera vuelta NVIDIA 014, 18,205813 s y 2,636520 fragmentos/s, permanece íntegra. Fue mucho más lenta que las siguientes, pese al warmup de una entrada; no se supone una causa concreta ni se elimina como “error”. La repetición independiente 015 confirma régimen caliente cercano a 15 fragmentos/s, pero no elimina el coste de inicialización observado en 014. Estas ejecuciones fueron secuenciales; no hubo un diseño completo de orden aleatorizado ni monitorización térmica continua.

El lote FP32 de cuatro entradas rindió menos que el baseline de una entrada en esta muestra. No se puede asumir que aumentar lote acelere la RTX 3060. La calibración adaptativa amplió la comparación a microlotes 1, 2, 4 y 8, con las mismas ocho entradas: el worker registró 5,77 / 4,64 / 3,34 / 2,08 fragmentos/s y eligió 1. Esa primera solicitud de calibración tardó 9.505,913900 ms de wall y permanece dentro de la vuelta 1 adaptativa: 3,279556 fragmentos/s. Las otras vueltas dieron 7,497129 y 7,010696, sin ocultar el coste inicial. Una calibración breve no garantiza que el mismo microlote sea óptimo para todos los documentos.

## Latencia de solicitudes y coste inicial

Los p50/p95 siguientes son por solicitud, no por fragmento: los lotes externos 4/8 no son directamente comparables con el lote 1 como latencia individual. El p95 de seis solicitudes en adaptativo es especialmente inestable. Se conservaron todas las solicitudes, incluida la calibración.

| Ejecución | p50 por solicitud (ms): 1 / 2 / 3 | p95 por solicitud (ms): 1 / 2 / 3 |
|---|---:|---:|
| `014-torch` | 118.091 / 112.173 / 112.936 | 305.844 / 302.503 / 295.066 |
| `014-nvidia` | 62.727 / 58.139 / 59.176 | 196.433 / 132.361 / 116.855 |
| `014-amd` | 5684.823 / 5711.386 / 5693.644 | 19729.977 / 19682.986 / 19989.126 |
| `015-torch-b4` | 661.887 / 665.940 / 667.198 | 1697.021 / 1697.155 / 1703.256 |
| `015-nvidia` | 60.651 / 58.734 / 61.956 | 128.907 / 128.237 / 127.456 |
| `015-cpu` | 1129.828 / 1278.564 / 1211.304 | 2845.044 / 3106.776 / 2990.694 |
| `016-torch-adaptive` | 1116.306 / 1071.124 / 1198.633 | 7445.279 / 1362.171 / 1436.773 |

`Arranque + primer resultado` incluye creación de proceso y, para nativo, verificación de artefactos, carga del modelo y health; en PyTorch el modelo se carga de forma diferida en la primera solicitud. No es una medición aislada equivalente de solo inferencia fría ni del primer píxel de Scout. Ningún valor se extrapola al tiempo restante de toda la biblioteca.

| Ejecución | Arranque (s) | Primera solicitud (s) | Arranque + primer resultado (s) |
|---|---:|---:|---:|
| `014-torch` | 0.016493 | 28.295131 | 28.311623 |
| `014-nvidia` | 5.677947 | 0.096077 | 5.774024 |
| `014-amd` | 3.388446 | 10.694298 | 14.082743 |
| `015-torch-b4` | 0.012503 | 22.378125 | 22.390628 |
| `015-nvidia` | 3.434070 | 0.095906 | 3.529976 |
| `015-cpu` | 2.783246 | 1.483665 | 4.266911 |
| `016-torch-adaptive` | 0.011810 | 20.353995 | 20.365805 |

PyTorch reporta `encode_ms` y métricas de su asignador GPU. llama.cpp reporta wall de HTTP y `usage.prompt_tokens`; no se fabricó encode_ms nativo. Las métricas de memoria del asignador PyTorch no equivalen a memoria de proceso/driver de llama.cpp, por lo que no se presenta una comparación de memoria no equivalente.

| Ejecución | Encode reportado (s): 1 / 2 / 3 | Tokens/s reportados: 1 / 2 / 3 |
|---|---:|---:|
| `014-torch` | 6.924937 / 6.726625 / 6.731707 | — / — / — |
| `014-nvidia` | — / — / — | 2427.411442 / 13746.307972 / 13839.496538 |
| `014-amd` | — / — / — | 131.349688 / 132.604478 / 132.140121 |
| `015-torch-b4` | 10.584112 / 10.634936 / 10.664079 | — / — / — |
| `015-nvidia` | — / — / — | 14149.563314 / 13698.560075 / 13927.811434 |
| `015-cpu` | — / — / — | 664.551186 / 641.569507 / 655.356720 |
| `016-torch-adaptive` | 14.617766 / 6.384510 / 6.827109 | — / — / — |

`—` significa no reportado por ese runtime, no cero. Los tokens de ambos runtimes no se imputan entre sí.

## Tokens, entradas y perfiles

Los cuatro recorridos nativos 014-NVIDIA, 014-AMD, 015-NVIDIA y 015-CPU registraron exactamente 44.193 tokens de entrada por vuelta según `usage.prompt_tokens`, con solicitudes de 155–2.603 tokens. Los tokens se informan desde el motor, no se estiman a partir de caracteres. PyTorch no devolvió un contador comparable y su tokens/s permanece `null`.

FP32 mantuvo el perfil semántico:

`google/embeddinggemma-2@914f7f89142e33e77833254d9c9b90c3cef7303b|text-f32|256|3000-350|v1`.

El worker anterior tenía SHA256 `4da71304f377c8d8623d4588824c8e2db69124473a788a4579b85e86310524b7`; el adaptativo medido tenía `6620becd77355fe317d92eb6c0010487a598c2d566dfe77f194e962321bf6a6a`. El cambio de calibración queda trazado sin renombrar el perfil semántico, modificar fragmentos ni bajar precisión/dimensión. Igual perfil no constituye por sí solo una prueba de igualdad numérica entre distintos lotes.

La ruta Q8 fue llama.cpp Vulkan b11671, con GGUF SHA256 `2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135`, bundle SHA256 `53758a131e48b51b284a41cec997a89446286b90340dd30f33f7e2532d1b7195` y servidor SHA256 `684c38646d9db7caf1245114a93f575cc0fbc16b1b82d6375c9d9ea52142b1f2`. Se verificaron también los archivos extraídos del ZIP. Salida first256+L2 y contexto/batch 4096. No se convierte ni reutiliza un vector FP32 como si fuera Q8: las rutas y sus índices deben permanecer separados.

Esta tanda no demuestra que la revisión Transformers y el GGUF procedan exactamente del mismo checkpoint. La diferencia observada no se atribuye exclusivamente a cuantización o exclusivamente a runtime. Se necesita verificar procedencia y evaluar relevancia antes de plantear equivalencia.

El runner crudo identifica el modelo Q8 por su artefacto y normalización, pero no constituye el ID completo del perfil que construye la fachada C# (runtime/dependencias, pooling, prefijos y otras políticas). Estos siete JSON se produjeron con un runner Python externo y procesos propios; no validan por sí solos la integración de la fachada en la aplicación, la búsqueda sobre un índice experimental, cancelación desde la UI, persistencia, retorno de motor ni calidad de recuperación.

## Entorno observado y cautelas

Los informes 014 no contienen metadatos de alimentación/fecha de inicio-fin; no se completaron retroactivamente. Los informes 015-torch-b4, 015-nvidia, 015-cpu y 016-torch-adaptive registraron Windows 11 `10.0.26300`, AMD64 y CPython 3.12.10, con AC conectado, batería 100% y ahorro desactivado al inicio y al final. Son dos observaciones puntuales, sin demostrar alimentación invariable entre ambas ni medir temperatura, consumo o carga ajena. UTC y reloj monotónico originales permanecen en cada JSON.

El intento previo `throughput-real-013-torch.json` falló por decodificación UTF-8 antes de completar la primera respuesta y no es una medición de throughput. Permanece conservado como fallo; el runner posterior fuerza UTF-8 y convierte errores de lectura/protocolo en fallo explícito con cierre del proceso. No se sustituyó silenciosamente su JSON por una ejecución correcta.

NVIDIA y AMD corresponden en esta enumeración a Vulkan1 y Vulkan0; esos índices no deben fijarse universalmente en una distribución. El hardware de referencia es NVIDIA GeForce RTX 3060 Laptop GPU y AMD Radeon(TM) Graphics de esta laptop.

La medición 015-CPU solicitó `--device none`, pero su comando bruto conserva `-ngl 99` de la versión anterior del runner. No se reescribió el registro. El log de esa ejecución no incluye un desglose explícito de capas/buffers offloaded al nivel de verbosidad usado; por ello no se presenta como verificación independiente de cero offload. El runner actual fija también `-ngl 0` cuando se solicita `none`, con prueba sintética específica. Si se necesita ese control explícito como criterio de aceptación, repetir con la versión corregida y guardar salida nueva.

## Decisiones conservadoras y próximos criterios

- Mantener FP32 como referencia y ruta de retorno. La mejora aparente de throughput nativo caliente requiere evaluación de relevancia humana antes de promover Q8 o compartir resultados de búsqueda entre perfiles.
- Para Auto, preferir la NVIDIA compatible con corriente y CPU en batería; respetar la selección manual y cambios en fronteras de solicitudes, sin interrumpir un lote a mitad. Esta política evita activar la dedicada automáticamente en batería; **no** es una conclusión de consumo energético medido, pues esta tanda no midió energía.
- Dejar AMD integrada como selección explícita por ahora. Funciona en la prueba, pero sus 0,142665–0,144028 fragmentos/s fueron inferiores incluso a la ruta CPU solicitada (0,696837–0,721799); no habilitarla automáticamente suponiendo que cualquier GPU será más rápida. No generalizar ese resultado a otra AMD, controlador o compilación.
- Conservar la primera pasada lenta nativa y el coste de calibración adaptativa al informar expectativas. Distinguir rendimiento estabilizado de arranque y del tiempo completo de indexación.
- Antes de promoción: consultas anotadas/reservadas con Recall@k/nDCG/MRR por archivo, cobertura equivalente, índice separado, actualización/borrado, cancelación, retorno y latencia durante indexación. Este documento no acredita esos criterios pendientes.

## Comprobaciones automatizadas después de medir

Terminadas todas las sesiones de benchmark, se ejecutó:

`C:\Work\tools\Python312\python.exe -m unittest discover -s tests -p test_*.py -v`

Resultado: **49 pruebas aprobadas** en 1,262 s: 19 de selección/calibración del worker, 14 del evaluador de relevancia, 15 del sampler/runner y 1 de recursos UI. Incluyen UTF-8 bajo entorno cp1252, stderr separado, cierre inmediato por protocolo inválido, Job Object que termina descendientes propios, hashes/SQLite de solo lectura, alimentación desconocida conservada y `none` con offload cero en futuras invocaciones. Estas pruebas usan fixtures; no son mediciones GPU ni validación de calidad real.

## Integración y publicación de la candidata 13

La publicación Release win-x64 `candidates/local-13` terminó correctamente. Comprobaciones adicionales: 219 generales, 20 de Preferencias, 42 de sesión Engine, 36 de política Device, 54 del adaptador Llama y 12 de protocolo/recuperación del worker. La consulta de avisos de vulnerabilidad NuGet emitió NU1900 por falta de acceso al servicio; compilación y comprobaciones terminaron correctamente.

Se verificó además el recorrido real de sesión, checkpoint, commit, consulta y reapertura con NVIDIA y CPU: véase [VALIDACION_SESION_NATIVE_013.md](VALIDACION_SESION_NATIVE_013.md). Cada muestra consta de 9 fragmentos de 3 documentos parciales de prueba; no representa una indexación completa ni acredita calidad de recuperación.

El usuario eligió explícitamente probar Q8 con índice separado. Con Scout cerrado se verificaron todos los hashes del respaldo `C:\Work\active\Scout\backups\2026-10-16_132424` contra los datos actuales. Antes de seleccionar `SemanticBackend=LlamaCpp`, `SemanticNativeDevice=Auto` y las rutas fijadas se guardó también `settings-before-native-13.json`. Se abrió la candidata 13, PID 34956. La aplicación no inicia por sí sola la tarea semántica: el usuario puede iniciarla desde «Indexar por significado» en la bandeja. El índice FP32 permanece disponible al volver a seleccionar PyTorch.

## Informes brutos

| Identificador | JSON bruto |
|---|---|
| `014-torch` | [throughput-real-014-torch.json](../.evaluation/throughput-real-014-torch.json) |
| `014-nvidia` | [throughput-real-014-nvidia.json](../.evaluation/throughput-real-014-nvidia.json) |
| `014-amd` | [throughput-real-014-amd.json](../.evaluation/throughput-real-014-amd.json) |
| `015-torch-b4` | [throughput-real-015-torch-b4.json](../.evaluation/throughput-real-015-torch-b4.json) |
| `015-nvidia` | [throughput-real-015-nvidia.json](../.evaluation/throughput-real-015-nvidia.json) |
| `015-cpu` | [throughput-real-015-cpu.json](../.evaluation/throughput-real-015-cpu.json) |
| `016-torch-adaptive` | [throughput-real-016-torch-adaptive.json](../.evaluation/throughput-real-016-torch-adaptive.json) |
