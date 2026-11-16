# Adaptador llama.cpp experimental

El adaptador es una biblioteca interna y un harness aislado. No abre bases de datos ni selecciona automáticamente una GPU. El host puede conectarlo a una sesión e índice experimental independientes; PyTorch FP32 conserva su ruta previa. No descarga artefactos.

## Contrato

`IEmbeddingBackend` expone Profile, StartAsync, EmbedAsync e IAsyncDisposable. Una tanda devuelve ProfileId, vectores y métricas de arranque/solicitud/número de entradas/dimensión nativa/tokens de prompt cuando el servidor los informa. Los documentos llegan ya preparados mediante `EmbeddingText.Document(title,text)`; el adaptador conserva esa entrada exacta. SearchQuery y CodeQuery usan los prefijos actuales de Scout. Máximo ocho entradas de 16000 caracteres por solicitud; el evaluador puede usar el mismo contrato sin acceder al índice productivo.

LlamaBackendOptions requiere rutas absolutas y SHA256 del ejecutable/GGUF. RuntimeDependencies permite fijar las DLL adicionales y sus huellas; el smoke obtiene esa lista desde la distribución ZIP oficial previamente verificada. Device debe ser un identificador enumerado explícito (`none`, `VulkanN`, `CUDAN`); aceptar su sintaxis no demuestra soporte ni aceleración real. `none` solicita cero capas GPU. El perfil excluye la elección de dispositivo dentro de la misma configuración de artefactos, pero cambia al modificar artefactos/runtime/configuración numérica.

La identidad experimental incluye SHA del GGUF, SHA del ejecutable y dependencias declaradas, cuantización, política de entrada, pooling mean, dimensión nativa, contexto/batch, truncamiento de vector first256 y normalización L2. El perfil v2 también declara una entrada por solicitud HTTP y preflight de tokens con reserva de ocho. No equivale al perfil FP32, al perfil inicial v1 ni al perfil simplificado de la comparación histórica. No se deben mezclar esos vectores. Cambiar de build CUDA/Vulkan puede cambiar el runtime y, por tanto, el perfil aunque el GGUF sea el mismo.

## Supervisión

Se verifica cada artefacto antes de cada nuevo proceso. Se crea un puerto dinámico 127.0.0.1 y una clave aleatoria por adaptador, enviada al proceso por LLAMA_API_KEY y por Authorization en HTTP. No se aceptan endpoints externos, proxies ni redirecciones. Los argumentos se pasan mediante ArgumentList, sin shell ni UI. La clave no se coloca en la línea de comandos.

La cola es de una solicitud. Arranque y HTTP tienen plazos independientes; una cancelación, timeout, salida del proceso o respuesta inválida cierra la sesión antes de permitir reinicio. Dispose cancela trabajo activo y espera limpieza. En Windows el proceso se asigna a un JobObject con kill-on-close y se termina con su árbol al cerrar; no se buscan ni matan procesos ajenos por nombre. Se retiene únicamente la última línea de diagnóstico stderr, acotada a 500 caracteres.

La respuesta exige el alias de modelo esperado, número correcto de filas, índices únicos dentro del rango, dimensión nativa exacta, todos los valores finitos —también después de la dimensión 256— y norma no nula de las primeras 256. Se reordenan las filas por index, se truncan vectores y se renormalizan. Antes de inferir cualquier entrada de la tanda se consulta /tokenize con add_special=true; si excede min(contexto,batch)-8 se rechaza explícitamente en lugar de truncar. Cada solicitud de inferencia contiene una sola entrada, de modo que ocho fragmentos largos no desbordan juntos ubatch=4096. La configuración está registrada en el perfil; aún hace falta evaluar textos largos/tokenización frente a la referencia. No se afirma equivalencia universal de calidad ni rendimiento.

## Fábrica fijada y enumeración

`LlamaPinnedRuntime.CreateAsync(runtimePath,modelPath,token)` acepta el ejecutable o su directorio explícito y una ruta absoluta al GGUF. Verifica el ZIP hermano fijado, deriva sus DLL esperadas sin extraer, rechaza DLL ajenas y verifica todas las instaladas junto con exe/modelo. No confía en un manifiesto generado desde DLLs instaladas sin una base fijada.

`EnumerateDevicesAsync` ejecuta únicamente --list-devices en proceso oculto supervisado y con plazo de 20 s; conserva IDs/nombres reales y línea original, sin clasificar toda AMD como integrada ni confundir memoria compartida con VRAM dedicada. La lista se cachea por instancia y no se vuelve a ejecutar en cada lote. Enumerar no demuestra calidad ni compatibilidad con el modelo; la política de Auto pertenece al host y sus pruebas de capacidades. `CreateOptions`/`CreateBackend` reciben un ID explícito. `TryFindKnownEvaluation` solo comprueba rutas conocidas .evaluation hasta tres ancestros de la carpeta candidata y no ejecuta hardware.

## Verificación sin modelo

`dotnet run --project tests/Scout.Llama.Checks -c Release`

54 comprobaciones con HttpMessageHandler y procesos simulados: prefijos, correspondencia de índices, normas, perfiles, huellas, dispositivos, cabeceras loopback/autenticación, concurrencia, respuestas inválidas, límites de tokens antes de inferir, cancelación, timeouts, salida, reinicio y cierre repetido; además parser de enumeración y caché. Ninguna ejecuta el servidor ni una GPU.

## Smoke real explícito

`dotnet run --project tests/Scout.Llama.Checks -c Release --no-build -- --smoke <serverAbs> <ggufAbs> <device>`

Solo soporta por ahora el paquete Vulkan b11671 fijado, su exe y el GGUF Q8_0 histórico. Requiere el ZIP hermano `llama-b11671-bin-win-vulkan-x64.zip`, verifica SHA `53758a131e48b51b284a41cec997a89446286b90340dd30f33f7e2532d1b7195`, deriva la lista de DLL desde sus entradas sin extraer y rechaza DLL adicionales. Después el adaptador verifica las DLL instaladas, exe y GGUF antes de ejecutar. Un paquete CUDA requiere un manifiesto verificado propio; no se sustituye silenciosamente el binario.

El smoke solicita un documento y una consulta breves, valida vectores/normas/perfil y emite JSON con PID y comprobación de salida tras Dispose. No es un benchmark, no valida relevancia ni comparte datos con Scout. Debe coordinarse para no competir con la indexación cotidiana. Hasta que la raíz lo ejecute, las pruebas de fixtures no demuestran que flags, alias y endpoints del servidor real funcionen.

`--benchmark <serverAbs> <ggufAbs> <device>` usa la misma fábrica y, después del smoke caliente, mide tres tandas de ocho documentos sintéticos de 3000 caracteres y cinco consultas. Informa cada tiempo, fragmentos/s y percentiles de consulta nearest-rank, incluidos tokenización preflight/HTTP/inferencia/validación. Es una muestra sintética, no un resultado de indexación completa, calidad ni energía. Solo se ejecuta por decisión explícita de la raíz cuando Scout no compite por GPU.

Referencias primarias: [API oficial del servidor](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md), [release b11671](https://github.com/ggml-org/llama.cpp/releases/tag/b11671). La documentación actual describe /health, /v1/embeddings, pooling, dispositivo y autenticación; su compatibilidad con el binario fijado queda sujeta al smoke real. La cabecera GGUF local verificada indica embedding_length_out=768 y pooling_type=1; leerla no ejecuta el modelo.
