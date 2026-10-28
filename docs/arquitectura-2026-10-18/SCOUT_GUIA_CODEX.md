# Scout: arquitectura de búsqueda local y plan de evolución

**Documento maestro y guía de ejecución para Codex. Corte de revisión: 18 de octubre de 2026, America/Cancun.**

## 1. Alcance, lectura y niveles de evidencia

Este documento estudia Scout, el proyecto local del usuario ubicado en `C:\Work\active\Scout\Scout-dev`. No se refiere a productos públicos homónimos. La revisión del código precedió a la investigación externa. Tres agentes investigaron en paralelo Apple/Raycast, DigUp/modelos/multimodalidad y recuperación/identidad/reanudación; el agente principal auditó Scout e integró los resultados. No se instalaron versiones de Scout ni se modificaron sus fuentes, configuración, modelos o índices personales.

La meta es mantener un buscador local útil mientras construye su biblioteca: aplicaciones y nombres primero; contenido después; semántica progresiva, durable y controlada por recursos. Debe reconocer archivos movidos, conservar embeddings válidos, tolerar apagados e hibernación y extenderse a documentos, imágenes, audio y video. Windows Search no puede ser una dependencia obligatoria. Rust es una opción para componentes concretos, no una condición de calidad ni motivo para reescribir todo.

Se utilizan estas etiquetas de evidencia:

- **V-CÓDIGO:** comportamiento comprobado por lectura de los archivos locales o código público indicado. Leer código no demuestra su ejecución en la instalación.
- **V-PRUEBA:** comprobación ejecutada en esta revisión, con alcance indicado.
- **V-FUENTE:** afirmación respaldada por documentación primaria consultada; se limita a su producto, fecha y versión.
- **REGISTRO:** resultado histórico encontrado en documentos del proyecto; no se repitió ni se convierte en medición actual.
- **HIPÓTESIS:** explicación o transferencia razonable que todavía requiere prueba.
- **PROPUESTA:** diseño y objetivo futuro; no se presenta como función ya disponible.
- **NO VERIFICADO:** acceso insuficiente, implementación cerrada o prueba no realizada.

Las medidas de rendimiento y los objetivos de aceptación se distinguen expresamente. Un gráfico de un benchmark histórico no promete velocidad futura. Un ejemplo SQL/JSON define un diseño propuesto, no una migración ejecutada.

### 1.1 Contexto de la conversación y límites de recuperación

Se recuperó la conversación Arquitectura de Spotlight mediante lectura de sus turnos. Su identificador es `6ad41d9d-5044-83e8-a0ea-69408fbaeb26`. El servicio devolvió cinco turnos, sin cursor anterior. Los textos del usuario están disponibles; varias respuestas del asistente aparecen únicamente como referencias `chatgpt-content-reference`, sin el contenido original. Se localizó y examinó la imagen adjunta del turno «Mira esto». Por ello se integra todo el contenido recuperable, pero no puede certificarse la reproducción de afirmaciones ausentes de aquellas respuestas. No se inventan acuerdos a partir de esos marcadores.

| Mensaje o evidencia recuperada | Requisito que se conserva | Tratamiento en este plan |
|---|---|---|
| Windows Search desactivado por búsquedas en blanco | Búsqueda local autónoma | Índices SQLite propios, sin reactivar el servicio como solución |
| Interés por Spotlight e ingeniería inversa | Entender mecanismos reales | Separar APIs públicas, análisis forense y partes propietarias |
| Google, Raycast macOS/Windows y «DickUp» | Comparación de motores | Nombre verificado DigUp; contrastar documentación y repositorios |
| Procesamiento durante horas e interrupciones por movilidad | No exigir una sesión continua | Trabajos durables, tiempos activos separados del tiempo de calendario |
| CPU, integrada, dedicada y multihilo | Aprovechar el equipo disponible | Política medida por etapa y presupuesto, sin asumir que toda GPU mejora |
| Posible uso de Rust | Optimizar componentes adecuados | Evaluar indexación de metadatos y workers aislados antes de una reescritura |
| Cambio de ruta sin regenerar todos los vectores | Identidad y reutilización | Entidad de archivo independiente de rutas; contenido e inputs por hash |
| Audio, video y otros contenidos | Evitar una arquitectura solo textual | Contratos con modalidad y coordenadas; OCR/ASR y encoder visual por fases |
| Solicitud de .tex/.md con figuras y agentes | Entregables consistentes y verificables | Un cuerpo común, diagramas TikZ/PGFPlots y bibliografía integrada |

La imagen contiene propuestas de caché global exacta, pipeline CPU/GPU con colas pequeñas, agrupación por tokens, RRF, búsqueda exacta SIMD, vectores INT8 y un modelo textual pequeño para CPU. Advierte que HNSW no acelera generar embeddings y que una muestra pequeña de ordenación no demuestra un porcentaje global de fallos. También menciona un modo para un equipo de 4 GB sin GPU dedicada. Se conservan esas ideas, con una corrección de estado: caché, solapamiento de guardado, SIMD y RRF ya están en el código disponible. El modo de equipos modestos figura aplazado en el registro local-15; no se convierte en requisito inmediato ni en compatibilidad validada con 4 GB.

## 2. Inventario y diagnóstico de la versión disponible

### 2.1 Tres identidades de versión que no deben confundirse

**V-CÓDIGO:** las entregas históricas visibles llegan a `Scout_Windows_v0_11_1`; `Scout-dev` contiene candidatas `local-2` a `local-16` y documentación de cambios posteriores. `src/Scout.App/Scout.App.csproj` declara `Version=0.11.1` y `net10.0-windows10.0.19041.0`. La última candidata visible es `candidates/local-16`, con binarios del 18 de octubre. Una etiqueta 0.11.1 por sí sola no distingue estas revisiones.

| Elemento | Identidad observada | Qué demuestra |
|---|---|---|
| Fuentes revisadas | `C:\Work\active\Scout\Scout-dev` | Estado de trabajo accesible durante el corte |
| Rama/referencia legible | `main`, `fa5c4d9ca578eefd90d54c179969c896d903c9e7` | Valor de `.git/HEAD` y `.git/refs/heads/main`; no representa por sí solo el código posterior |
| Última candidata disponible | `candidates/local-16` | Artefacto local publicado; no se verificó su activación |
| Binario instalado | `%LOCALAPPDATA%\Programs\Scout\Scout.dll` | Tiene hash distinto de local-15 y local-16 |
| Versión del ejecutable instalado | FileVersion `0.11.1.0`; ProductVersion `0.11.1` | Metadatos de archivo, no identidad suficiente de compilación |
| Remoto Git | No figura sección remote en el config leído | No permite afirmar que esta sea la última revisión de un servidor externo |

El comando Git no pudo cambiar al directorio por los permisos de este entorno, aunque la lectura directa del código y archivos de referencia sí funcionó. No se obtuvo un `git status` o diff fiable. El documento trata las fuentes como snapshot de trabajo; no afirma que estén limpias ni que todo esté comprometido. No se vio proceso Scout en la consulta puntual de procesos. Esto no prueba qué acceso directo abriría el usuario ni qué candidata eligió en una sesión anterior.

Huellas SHA-256 obtenidas en esta revisión:

```text
candidates/local-16/Scout.dll
21D0B12B7CCAB44BB305B4BF9B3164A84EAFCDE55B7E33654620902210B99AE5
candidates/local-15/Scout.dll
040BA26A437EE38513B963A2B736D260A83961F513F57FFA2CBF02BD5E590646
%LOCALAPPDATA%/Programs/Scout/Scout.dll
43C1BEEC7E6B47015CDAB5BA119EBD2E4EAD123D20BB4E0FAD2691926AE3E061
```

Para continuar, Codex debe volver a fijar raíz, HEAD, cambios locales, hashes, binario elegido, perfil efectivo y bases asociadas. No debe reemplazar una candidata más nueva por el instalador histórico solo porque ambos dicen 0.11.1.

### 2.2 Mapa de componentes inspeccionados

Las rutas de esta tabla son relativas a la raíz anterior. El inventario de huellas del apéndice permite detectar cambios posteriores. Se inspeccionaron el recorrido principal y contratos indicados; no se hizo una auditoría exhaustiva de cada visor o elemento visual.

| Archivo o grupo | Función comprobada | Implicación |
|---|---|---|
| `src/Scout.App/Scout.App.csproj` | WPF/WinForms .NET 10, WebView2, NAudio | Mantener UI y contratos existentes durante la migración |
| `src/Scout.Core/Scout.Core.csproj` | Microsoft.Data.Sqlite 10.0.13, PdfPig 0.1.9 | SQLite/FTS y extracción ya son propios |
| `src/Scout.Core/IndexStore.cs` | Metadatos, cuerpos, FTS5, migraciones aditivas | Reutilizar; evitar reconstrucción global por una columna |
| `src/Scout.App/StartupIndex.cs` | Apertura del índice en segundo plano y apps utilizables | Preservar respuesta inicial y nombres antes del contenido |
| `src/Scout.App/MainWindow.xaml.cs` | Vigilancia de archivos, consulta progresiva y cancelación | Hoy vigila rutas; no resuelve identidad durable |
| `src/Scout.Core/ContentReader.cs` | Texto, PDF geométrico, DOCX/ODT | No hay OCR/ASR ni lectura semántica de video |
| `src/Scout.Core/HybridSearch.cs` | Fusión por documento con RRF | Ya implementada en local-16; requiere evaluación de relevancia |
| `src/Scout.Core/SemanticStore.cs` | Vectores, pending, consolidación, SIMD y snapshot | Base para persistencia; claves documentales siguen siendo rutas |
| `src/Scout.Core/SemanticEmbeddingCache.cs` | Reutilización exacta global acotada | Preservar igualdad exacta y perfil, no sustituir por coincidencias aproximadas |
| `src/Scout.App/SemanticBatchEncoder.cs` | Caché y agrupación de inputs idénticos | No recalcular aciertos completos |
| `src/Scout.App/SemanticBatchPipeline.cs` | Un guardado puede solaparse con el lote siguiente | Pipeline parcial existente; no un scheduler multimodal completo |
| `src/Scout.App/SemanticSearch.cs` | Preparación, checkpoints, pausas y prioridad de consultas | El estado en memoria no equivale a una cola durable general |
| `src/Scout.App/EmbeddingBackend.cs` | Perfil, métricas, fachada y prefijos | Punto para ampliar modalidad sin romper el contrato textual |
| `src/Scout.App/LlamaEmbeddingBackend.cs` | Servidor local supervisado, hashes y preflight de tokens | Mantener aislamiento del perfil nativo experimental |
| `src/Scout.App/LlamaPinnedRuntime.cs` | Build Vulkan y dependencias fijadas | Identidad de hardware no es prueba de inicialización válida |
| `src/Scout.App/SemanticEngineSession.cs` | Sesión estable de backend/dispositivo/perfil | Conservar fronteras seguras y no cambiar inputs a mitad |
| `src/Scout.Core/SemanticDevicePolicy.cs` | Elección CPU/NVIDIA/integrada por capacidades validadas | La política ya existe; falta medir energía y ampliarla por etapa |
| `src/Scout.App/SemanticPower.cs` | Alimentación con histéresis | No es un protocolo completo de suspend/resume |
| `semantic/embedding_worker.py` y `model-lock.json` | Sentence Transformers/PyTorch FP32 y modelo fijado | Texto exclusivamente en el recorrido actual |
| `docs/VALIDACION_*`, `.evaluation`, `tests` | Registros, fixtures y evaluadores | Diferenciar pruebas sintéticas, datos históricos y calidad humana |

### 2.3 Datos, extracción e indexación actuales

**V-CÓDIGO:** `index.sqlite` contiene `files(id,path,name,root,stamp,bytes,body)` más `body_stamp`, `extension` y `body_version` añadidos por migraciones. `path` es único con comparación NOCASE. `search` usa FTS5, tokenizer `unicode61 remove_diacritics 2`, contenido externo y triggers. El trigger de actualización se limita a `name,path,body`; una modificación de otros metadatos no debería regenerar por sí sola todos los postings FTS. Hay búsquedas separadas para nombres, extensiones y cuerpo. Las consultas están parametrizadas.

El descubrimiento enumera directorios y recibe `FileSystemWatcher`, con descendientes, buffer de 32 KiB y notificaciones de nombres, directorios, escritura y tamaño. `Renamed` encola ruta anterior y nueva; `Error` marca trabajo pendiente. Se realiza reconciliación periódica y se preservan raíces no disponibles ante notificaciones ambiguas. No se encontró lector MFT/USN o un identificador estable de archivo en este recorrido. La comparación NOCASE y las exclusiones de reparse points son decisiones actuales, no compatibilidad universal con directorios Windows sensibles a mayúsculas o enlaces.

`ContentReader` limita archivos a 25 MiB, texto a 500.000 caracteres y PDF a 500 páginas. Extrae texto PDF usando palabras y bloques geométricos, con marcadores de página. DOCX/ODT se abren como ZIP/XML, con límite de 8 MiB para la entrada interna y DTD prohibido. Los demás formatos siguen apareciendo por nombre/ruta. Los límites son cobertura real: no debe mostrarse «completo» para un PDF truncado aunque tenga algún texto. Un visor de video o una dependencia de audio no constituyen extracción de significado audiovisual.

Local-16 repara cuerpos PDF heredados con `body_version=0`, conserva texto anterior si la reparación queda vacía y cambia la firma semántica mediante `ContentVersion`. Recalcular los PDF cuyo texto cambió es una invalidación necesaria; no justifica regenerar el resto del corpus. La reparación de espacios y orden geométrico no resuelve OCR, tablas complejas ni lectura científica perfecta.

### 2.4 Perfiles, reutilización y recuperación actuales

El lock contiene `google/embeddinggemma-2`, revisión `914f7f89142e33e77833254d9c9b90c3cef7303b`, modalidad `text`, dimensión 256, fragmentos de 3.000 caracteres y solape 350. El worker comprueba `model_type=embedding_gemma2`. Su perfil incorpora modelo, revisión, FP32, dimensión y política 3000-350. Se prepara cada documento como `title: {title} | text: {chunk}` y la consulta como `task: search result | query: {query}`; código usa un prefijo específico.

La ruta nativa usa llama.cpp `b11671`, GGUF Q8_0 fijado por hash, pooling mean, 768 dimensiones nativas y salida normalizada de las primeras 256. El contexto y presupuesto de batch predeterminados son 4096 tokens; se prevalidan los inputs. El perfil v2 incluye hashes del modelo/runtime y la política de entrada. No se deben mezclar sus vectores con FP32 por compartir dimensión o nombre comercial. El índice de referencia es `semantic.sqlite`; los nativos se separan como `semantic-native-<SHA256 completo del perfil>.sqlite`. Estas identidades se deben verificar en cada sesión efectiva.

La firma documental actual combina stamp, bytes, título, raíz y versión de extracción; no es un hash fuerte del archivo. `semantic_documents` y `semantic_chunks` pertenecen a una ruta; pending se identifica por ruta/firma/perfil/ordinal. Se reutilizan fragmentos iguales en una misma ruta/título/perfil. La caché global de local-15 agrega igualdad de input preparado completo entre documentos: SHA-256, verificación de bytes exactos y checksum del vector, con 64 MiB lógicos por base y retención LRU aproximada. Ese presupuesto no limita el archivo SQLite, WAL ni el working set total. La caché se calienta incrementalmente; no contiene necesariamente todos los embeddings históricos.

Consecuencia: mover un archivo puede invalidar su pertenencia por ruta o raíz aunque el texto permanezca igual. La caché puede evitar algunas inferencias si el input exacto está conservado, pero no demuestra identidad durable ni reutilización garantizada tras una mudanza. Renombrar cambia el título y, por tanto, la entrada del encoder actual. Prometer cero inferencias para cualquier renombrado requeriría separar el título del contenido bajo un perfil nuevo; no se pueden declarar equivalentes esos vectores retroactivamente.

La búsqueda vectorial actual es exhaustiva/exacta, con cálculo SIMD y referencia escalar. Local-16 añade snapshot por identidad/revisión/perfil con presupuesto de 384 MiB; si no cabe se usa SQLite en streaming, sin devolver un subconjunto arbitrario. Hay exclusión de documentos no vigentes antes de elegir ganadores, revalidación posterior, límite de hasta 100 documentos y una búsqueda semántica concurrente por store. La caché de consultas retiene hasta 16 embeddings por perfil. Los extractos se leen de una transacción consistente. HNSW/ANN y vectores INT8 no están incorporados en ese recorrido.

La fusión ya utiliza RRF con constante 60 y un voto por ruta/fuente. El peso de nombres baja a 0,5 para preguntas/frases; texto y semántica pesan 1; hay preferencias adicionales de nombre exacto y factor 0,98 para bibliotecas. Son heurísticas, no mejoras de calidad demostradas. No se suman directamente BM25 y coseno. La UI muestra primero fuentes rápidas y enriquece semántica tras una pausa adicional de 300 ms para consultas elegibles, con cancelación y revisión antes de publicar. Consultas breves, rutas, URL e intenciones internas tienen puertas específicas.

### 2.5 Pausas, reanudación y hardware: qué ya existe

Ya hay checkpoints de fragmentos, primera tanda de 30 fragmentos por documento largo, continuación posterior y publicación atómica del documento completado. Consulta y pausa ceden el turno antes de otro lote. El guardado pendiente se drena antes de consolidar; firma obsoleta y cancelación impiden anunciar una finalización inexistente. Esto protege trabajo realizado, pero no equivale a persistir cada estado de un scheduler multimodal ni garantiza que la tarea se reinicie sola tras abrir Scout.

La selección nativa Auto elige NVIDIA compatible con corriente y CPU en batería; integrada requiere selección explícita o `Auto con integrada`. Los cambios se estabilizan durante 10 s y respetan residencia de 30 s cuando corresponde; se aplican en una frontera segura. Hay fallback técnico conservando el mismo perfil nativo cuando es válido. No se permite interpretar una detección de adaptador como capacidad validada ni suponer ahorro energético por ser integrada.

La implementación PyTorch limita hilos CPU mediante `SCOUT_THREADS` (predeterminado 2) y calibra microlotes en modo máximo. El adaptador nativo usa hilos configurados (predeterminado 4). Aumentar hilos y lotes puede empeorar contención, latencia o memoria. No hay prueba actual de que ejecutar simultáneamente CPU+iGPU+dGPU acelere esta biblioteca.

### 2.6 Evidencia de validación y resultados históricos

**V-PRUEBA, esta revisión:** se ejecutaron DLLs de pruebas aisladas existentes en `tests/*/bin/Release/net10.0`, sin recompilar ni abrir bases del usuario: Hybrid 23/23, Retrieval 37/37 (SIMD disponible, ocho lanes), PDF Content seis comprobaciones PASS. La ejecución valida esos binarios de prueba; la correspondencia completa con cada fuente de trabajo no queda demostrada sin recompilar desde un snapshot reproducible. No se ejecutó Scout, una indexación completa, benchmarks GPU ni QA visual de la aplicación.

**REGISTRO, local-15:** el proyecto documenta general 219, caché 30, pipeline 25, integración encoder 11, retrieval 25, engine 42 y preferencias 26 comprobaciones aprobadas. No se suman a los resultados actuales ni se presentan como repetidos. Local-16 registra pruebas focalizadas, no una batería general completa. El aviso histórico NU1900 significa que no estuvo disponible la consulta de vulnerabilidades; no certifica ausencia de vulnerabilidades.

**REGISTRO, local-13:** 48 entradas reales de 24 documentos, seis familias, tres vueltas por ejecución. FP32 CUDA lote 1 dio alrededor de 6,90–7,10 fragmentos/s; Q8 NVIDIA caliente aproximadamente 14,88–15,37; integrada AMD aproximadamente 0,143; ruta CPU solicitada aproximadamente 0,697–0,722. La primera vuelta Q8 NVIDIA fue 2,64 fragmentos/s y se conserva. FP32 con lote 4 fue aproximadamente 4,49–4,53, más lento que lote 1 en esa muestra. No hubo qrels humanos ni energía medida. La ejecución CPU histórica conservaba `-ngl 99` junto a `--device none`; su clasificación no demuestra cero offload y debe repetirse con el runner corregido si ese criterio importa.

**REGISTRO, microbenchmark local-15:** 50.000 productos escalares: mediana escalar 65,079 ms y SIMD 15,061 ms; 200.000: 256,578 y 65,999 ms. Son operaciones sobre un pool sintético caliente de 2 MiB y dimensión 256, no vectores distintos de una biblioteca ni aceleración de indexación. El gráfico del maestro conserva este alcance. La ganancia del modelo, de la caché, de la consulta y del sistema completo son mediciones diferentes.

## 3. Decisiones de arquitectura que gobiernan la evolución

1. **Conservar la base útil.** Evolución de .NET/SQLite/FTS y fachada de embeddings. Rust se introduce solo si un componente medido lo justifica. No sustituir la UI ni el motor entero para imitar otra aplicación.
2. **Separar identidad, ubicación, contenido, extracción e inferencia.** Una ruta no identifica contenido; un hash de archivo no identifica el input del modelo; un ordinal no identifica un segmento estable.
3. **Trabajo incremental por dependencias.** Cambios de metadatos actualizan metadatos. Cambios del extractor invalidan sus artefactos afectados. Cambios del encoder abren un perfil nuevo. Un algoritmo de ranking nuevo no obliga a regenerar embeddings.
4. **Compatibilidad explícita.** Modelo, revisión, tokenizer, pooling, dimensión, normalización, prefijos, modalidad, precisión y política de cobertura forman un contrato versionado. No mezclar espacios vectoriales por parecido de nombre.
5. **Durabilidad antes de velocidad.** Los commits de trabajos, checkpoints y resultados deben sobrevivir a cierre abrupto. Los eventos del sistema ayudan a recuperar cambios, no son la única fuente de verdad.
6. **Cobertura visible.** Estados no soportado, parcial, protegido, corrupto, sin texto, omitido por política y pendiente tienen significados distintos. La interfaz no debe llamar «indexado» a todo lo que solo tiene nombre.
7. **Consulta prioritaria y procesamiento acotado.** Colas y memoria con límites, backpressure, degradación local y mediciones de p95 mientras se indexa.
8. **Privacidad local por defecto.** No subir originales, consultas, embeddings ni muestras a servicios externos. Google sigue siendo una acción web explícita y separada; no un backend silencioso del índice privado.
9. **Calidad por archivo y evidencia.** Deduplicar cómputo no debe ocultar copias independientes. Cada resultado conserva ruta vigente y página, tiempo o región de la evidencia.
10. **Medir con interrupciones reales.** No exigir terminar la indexación para saber si mejora. Medir ventanas activas, tareas completadas, trabajo perdido y latencia bajo carga.


## 4. Spotlight macOS/iOS: documentación e ingeniería inversa

**V-FUENTE:** Core Spotlight permite a una aplicación donar contenido a un índice local y privado, mantenerlo y consultarlo. Esa privacidad se refiere a ese índice; no describe todas las sugerencias web o servicios de Siri. Los importadores de metadatos de macOS son un mecanismo distinto de `CSImportExtension`; esta última API no aporta funcionalidad de importación en macOS según Apple. En iOS, el sandbox y las donaciones de cada aplicación impiden equiparar la API a escanear libremente todo el dispositivo. [S01] [S02] [S03]

WWDC24 documenta búsqueda semántica con Core Spotlight, contenido textual y recursos visuales, ranking, señales de interacción y actualización por lotes con estado cliente. Los modelos se ejecutan localmente dentro del alcance documentado, pero Apple no publica allí el encoder, todos los índices ni la fórmula de ranking. Las donaciones de imágenes/video no demuestran que una aplicación pueda inspeccionar todos los datos del dispositivo. [S04] [S05]

FSEvents aporta historial y notificaciones agrupadas. Eventos perdidos y banderas como `MustScanSubDirs` requieren reconciliación; un historial no sustituye un inventario verificable. La guía archivada sirve para entender el contrato histórico, no para negar opciones posteriores de eventos por archivo. La transferencia útil para Scout es cursor durable más reconciliación y extracción por tipo, no intentar utilizar Spotlight en Windows. [S06] [S07]

La ingeniería inversa ofrece evidencia complementaria: Atwal, Scanlon y Le-Khac estudiaron recuperación de metadatos eliminados en bases Spotlight; `ydkhatri/spotlight_parser` contiene código para `store.db`/`.store.db`, atributos tipados, identidades de inode/padre y variantes de almacenamiento. El parser declara versión 1.0.4 y GPL-3.0. Es evidencia de formatos observados y capacidades de la herramienta; no una ABI Apple, un esquema actual garantizado ni código abierto de todo Spotlight. Se leyó el archivo Python público, sin ejecutar extracción de bases Apple. El artículo editorial adicional de Khatri (2018) no pudo abrirse íntegramente y no se utiliza como prueba de detalles inaccesibles. [S08] [S09]

**HIPÓTESIS útil:** separar catálogo, relaciones padre/nombre, atributos y extractores favorece actualizaciones localizadas. **NO VERIFICADO:** ANN exacto de Spotlight actual, modelo privado, pesos del ranking, planificación GPU y formato idéntico en todas las versiones macOS/iOS. Debe rechazarse cualquier afirmación de que «Spotlight usa HNSW», «usa EmbeddingGemma» o comparte automáticamente toda su búsqueda con apps sin fuente concreta.

**PROPUESTA para Scout:** índice propio con contratos de extracción, mantenimiento incremental, estado cliente/checkpoints, privacidad local y resultados con evidencia. El estudio forense también advierte que borrar una referencia lógica no asegura borrado físico inmediato de SQLite/WAL/cachés/copias. La política de eliminación de derivados debe describirse con precisión, sin prometer borrado forense de SSD.

## 5. Raycast macOS/Windows, Rust y escaneo NTFS

**V-FUENTE:** el artículo técnico oficial de Raycast 2.0 beta, del 14 de mayo de 2026, describe un indexador propio en Rust, ejecutado como proceso separado, con escaneo directo y mantenimiento por eventos. En Windows documenta lectura directa de MFT. La búsqueda de archivos v1 utilizaba metadatos Spotlight. Es una afirmación verificable del fabricante, aunque no se dispone del código del indexador propietario ni de un benchmark independiente comparable con Scout. [S10]

El manual actual distingue ese índice de nombres de Content Search, que consulta Spotlight en macOS y Windows Search en Windows. Por tanto, «Raycast tiene índice propio» y «su búsqueda de contenido aún usa el índice del SO» no son necesariamente afirmaciones contradictorias: describen canales diferentes. El changelog Windows 0.29, de agosto de 2025, ya documentaba un escáner rápido configurable para NTFS local y un flujo que requiere administrador. No debe atribuirse automáticamente a todas las unidades o plataformas. [S11] [S12]

No se confirmó en las fuentes consultadas que Raycast use USN específicamente. MFT describe la tabla/estructura de archivos y USN un journal de cambios; son mecanismos distintos. `raycast/extensions` es el ecosistema de extensiones, no el código fuente del scanner o del ranking central. Tampoco está documentada aquí una estrategia Raycast de deduplicación de embeddings. [S13]

**PROPUESTA:** tomar de Raycast la separación de procesos y los contratos tipados, y evaluar un proveedor NTFS opcional. Conservar un proveedor de enumeración Win32 ordinaria para usuarios sin privilegios, unidades no NTFS, redes y medios extraíbles. El contenido de Scout seguirá extrayéndose por sus propios workers, cumpliendo la restricción de funcionar con Windows Search detenido. No adoptar el stack de UI de otra aplicación como requisito de rendimiento.

## 6. DigUp y EmbeddingGemma 2: nombres y código contrastados

El proyecto correcto es `ARahim3/DigUp`, no el paquete homónimo de comprobación de archivos. Su repositorio publica un núcleo Swift y una envoltura Tauri para la beta Windows/Linux. No debe confundirse el Rust de Tauri con el motor de indexación. `Package.swift` define módulos `DigUpKit` y `LlamaRuntime`, FTS5 y lectores portables; el soporte de OCR y ciertos formatos difiere por plataforma. No se ejecutó DigUp en esta investigación. [S14] [S15]

**V-FUENTE:** EmbeddingGemma 2 fue anunciado el 6 de octubre de 2026; la ficha oficial distingue esta generación multimodal del EmbeddingGemma original textual. La nueva ficha declara 740 M parámetros modulares, salida de 768 dimensiones con reducciones MRL y contexto de 8192 tokens. No se deduce de ello que un adaptador textual cargue visión o audio. Los límites por modalidad comparten presupuesto y dependen de la configuración del procesador. [S16] [S17] [S18]

La ficha del editor y su guía de uso especifican prefijos de tarea, preparación documental y normalización tras reducir dimensiones; advierten evitar FP16 para este modelo. BF16/FP32 de inferencia, cuantización Q8 de pesos y almacenamiento float16 de vectores son decisiones distintas. El código público de Transformers implementa la arquitectura `embedding_gemma2`; pesos y código de inferencia públicos no garantizan reproducir el entrenamiento. [S19] [S20] [S21]

### 6.1 Qué se comprobó en el código público de DigUp

| Archivo inspeccionado | Evidencia concreta | Transferencia y límite para Scout |
|---|---|---|
| `scripts/build-llama.sh` | Build b11461, commit `4d756bc72bf00a4aacf410ae15a2d315f3db400d`, parche y backends por plataforma | Scout fija b11671; no trasladar parches sin revisar diferencias |
| `Sources/LlamaRuntime/LlamaEmbedder.swift` | Mean pooling/L2, contexto app 2048, consultas 512, audio limitado a 30 s, frames más audio para video | Son límites de implementación, no máximos del modelo |
| `Sources/DigUpKit/ModelFiles.swift` | GGUF y proyector con revisión y hashes | El GGUF textual coincide con el hash fijado en Scout; eso no equipara todo el pipeline |
| `Tests/LlamaRuntimeTests/ReferenceVectorTests.swift` | Fixtures multimodales, coseno mínimo 0,999 y versión de vector | Puede omitirse sin modelos; estabilidad numérica no sustituye qrels |
| `Sources/DigUpKit/IndexStore.swift` | SQLite/FTS, segmentos, estados parciales y localizadores | La persistencia y las coordenadas son referencias útiles |
| `Sources/DigUpKit/Indexer.swift` | Traslado por device/inode, solapamiento de lectura y commits incrementales | Tamaño/mtime no prueban igualdad fuerte ni identidad eterna |
| `Sources/DigUpKit/Extractors.swift` | Cortes 1800/200, tratamiento de páginas y OCR con alcance por plataforma | No importar esos cortes como óptimos para Scout |

Estas observaciones proceden de enlaces a `main` leídos el 18 de octubre; no son una auditoría de un release fijado ni una prueba de ejecución. Antes de reutilizar código se exige commit y SBOM. [S22] [S23] [S24] [S25] [S26] [S27] [S28]

Artefactos fijados por DigUp en la lectura:

```text
ggml-org/embeddinggemma-2-GGUF
revision: bfcd298762cc34d0357ece5ebdd31791a3a374d8
embeddinggemma-2-Q8_0.gguf: 309855456 bytes
SHA256: 2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135
mmproj-embeddinggemma-2-Q8_0.gguf: 554821024 bytes
SHA256: c4a8a52691ecef40618438928bdf9e68379b854e24166f292592353db0aab64f
```

El proyector separado y el recorrido de procesamiento multimodal son necesarios: descargar solo el GGUF textual no proporciona visión ni audio. Que DigUp y Scout compartan el hash textual tampoco demuestra equivalencia de contexto, prefijos, segmentación, versión de runtime, dimensiones o resultados.

**PROPUESTA:** preservar texto Scout 256d como baseline y abrir un perfil multimodal experimental de 512/768d si las evaluaciones justifican su coste. No usar que el modelo ofrece un espacio común como autorización para fusionar índices FP32/Q8 o procesadores distintos. La compatibilidad se demuestra por contrato y pruebas de recuperación.

## 7. Google Search y diseño de recuperación local

**V-FUENTE:** Google documenta descubrimiento/rastreo, indexación y entrega, además de familias de sistemas de comprensión, enlaces, pasajes, frescura y deduplicación. No publica una especificación completa reproducible del ranking. Los mecanismos públicos permiten aprender separación de etapas y recuperación de pasajes; no justifican reproducir PageRank en un corpus personal sin un grafo de enlaces comparable. MUM no se describe como el algoritmo general de ranking. [S29] [S30]

RRF combina posiciones y evita sumar scores incompatibles. Su publicación en un catálogo de Google Research no demuestra que Google Search lo utilice en producción. Para Scout ya es la línea base de local-16: conservar listas ordenadas de la misma granularidad, un voto por documento/fuente y evaluación de pesos con qrels reservados. La fórmula es `S(d,q) = sum_i w_i / (k + rank_i(d,q))`; una ausencia aporta cero. Los desempates deben ser deterministas. [S31]

FTS5 devuelve mejores BM25 con valores numéricamente menores; hay que ordenar correctamente antes de fusionar. El índice de contenido externo exige sincronizar sus cambios. Tantivy ofrece BM25 e indexación incremental en Rust, pero reemplazar FTS solo se justifica si el perfil demuestra un cuello de botella. Faiss incluye índices exactos y aproximados; no todos sus modos GPU son universales ni cubren cualquier iGPU Windows. Estas bibliotecas son opciones a evaluar, no nuevas dependencias ya integradas. [S32] [S33] [S34]

**PROPUESTA:** mantener búsqueda exacta como oráculo; experimentar con ANN solo cuando memoria o p95 lo exijan. Conservar los vectores canónicos aunque se regenere una vista ANN. Reconstruir ANN desde vectores persistidos no es repetir inferencia. Evaluar por separado recall de vecinos respecto al exacto y relevancia humana por archivo. Un reranker opcional necesita presupuesto, cancelación, timeout y fallback a RRF; no convertir EmbeddingGemma automáticamente en un cross-encoder o generador de respuestas.


## 8. Arquitectura propuesta y límites de los componentes

Todo este capítulo es **PROPUESTA**. Se construye encima del Scout inspeccionado, sin afirmar que los contratos nuevos estén implementados.

### 8.1 Capas y flujo de datos

La UI .NET conserva aplicaciones, comandos, visores y búsqueda por nombre. Un servicio de catálogo recibe observaciones de proveedores de archivos y resuelve identidad/ubicaciones. Una cola durable agenda lecturas, extracción, OCR/ASR, segmentación e inferencia. Workers aislados producen artefactos inmutables y manifiestos de cobertura. Un escritor confirma las referencias y genera eventos de actualización. FTS y cualquier ANN son vistas derivadas; contenido extraído y vectores persistidos permiten recuperarlas sin volver a abrir todos los originales o ejecutar el modelo.

La consulta tiene una vía rápida que no necesita modelo: aplicaciones, comandos, rutas, nombres y FTS. La vía semántica reutiliza el perfil activo, recupera candidatos elegibles y aporta evidencia al RRF existente. Si falla el modelo, se conservan resultados rápidos. La consulta cancela revisiones anteriores y ninguna tarea antigua puede sobrescribir una consulta nueva. Reranking se evalúa al final y solo sobre un conjunto acotado.

Se proponen tres fronteras de procesos, ampliables: host/UI, orquestador de catálogo/cola y workers de extracción/inferencia. No es obligatorio separar todo en tres ejecutables desde el primer cambio: comenzar con interfaces y límites de fallo, y aislar primero parsers no confiables. Un worker Rust opcional puede encargarse de metadatos NTFS o hashing; .NET continúa coordinando si eso reduce riesgo.

Los gráficos del documento LaTeX describen esta propuesta, no el cableado exacto de local-16. La guía Markdown conserva todos los contratos y la explicación, sin depender de los gráficos para poder implementarse.

### 8.2 Identidad de archivos, rutas y revisiones

Microsoft documenta `FILE_ID_INFO` con serial de volumen y FileId de 128 bits; también advierte reutilización de identificadores en ciertos contextos después del borrado. Una letra de unidad o número MFT aislado no es identidad eterna. [S35] [S36]

Definir `volume_instance_id` como una inscripción local del volumen/proveedor, con serial nativo y nonce de inscripción; detectar reformateos, clones y ambigüedad. Definir `file_instance_id` para una instancia física con FileId y encarnación; `location_id` para cada enlace/nombre; `revision_id` para una observación de versión; `content_id` para bytes completos confirmados dentro de un dominio de seguridad. Mantener FileId/serial/journal como BLOB o texto canónico, nunca como float de JSON. El INTEGER SQLite tiene signo; un ID nativo sin signo puede desbordarlo.

Un archivo con hard links tiene varias ubicaciones; compartir contenido no reduce esas ubicaciones a una sola. Un guardado atómico por reemplazo puede cambiar la instancia física en la misma ruta. Un movimiento entre volúmenes crea otra instancia y se une por hash de contenido validado. Una carpeta renombrada actualiza relaciones padre/nombre; las rutas derivadas se recomponen sin tocar vectores de los descendientes. Índices de rutas materializadas pueden actualizarse en lotes sin bloquear consultas.

Tamaño y mtime sirven para evitar lecturas cuando el historial fiable demuestra ausencia de cambios; no son prueba criptográfica. Para confirmar un contenido nuevo, abrir por handle con permisos ordinarios, comprobar identidad y revisión antes/después, calcular hash completo y rechazar una lectura inestable. Un stream vivo no garantiza snapshot atómico contra escritores adversos: cuando sea necesario, usar una copia estable autorizada o mantener estado `unstable` y reintentar. No reutilizar un vector de un archivo recreado solo porque coinciden tamaño, fecha o número de registro.

| Operación | Acción requerida | Trabajo caro permitido |
|---|---|---|
| Renombre/move en mismo volumen con identidad vigente | Actualizar enlace y señales léxicas | Cero extracción/embeddings de contenido del perfil independiente de nombre |
| Copia o move entre volúmenes | Nueva instancia, verificar acceso y hash | Lectura/hash permitidos; cero inferencias si input/perfil/scope ya existen |
| Hard link nuevo | Añadir ubicación, conservar autorización por acceso | No inferir de nuevo |
| Reemplazo atómico | Nueva revisión/instancia y comparación de contenido | Solo derivados cuyos inputs cambien |
| Editar una página o sección | Reextraer lo necesario y comparar payloads | Se permite reextraer contenedor entero; inferir solo inputs faltantes |
| Unidad offline | Marcar disponibilidad sin confirmar borrado | Ninguna purga masiva; reconciliar al volver |
| Placeholder cloud | Mantener metadatos; informar no hidratado | Hidratación solo según política explícita |
| ACL revocada/exclusión nueva | Invalidar visibilidad y trabajos aplicables | Limpieza de derivados conforme a retención |
| ID reutilizado tras borrar | Crear nueva encarnación y validar contenido | No heredar artefactos por ID aislado |

### 8.3 NTFS, MFT y USN con degradación controlada

La documentación Microsoft distingue enumeración de registros y lectura de journal mediante controles como `FSCTL_ENUM_USN_DATA` y `FSCTL_READ_USN_JOURNAL`. El journal registra razones y puede compactar o perder historial; no almacena todos los bytes ni una operación reversible de cada escritura. Deben conservarse identidad del journal y posición. Las operaciones documentadas requieren privilegios que han de comprobarse en el contexto real; no exigir ejecutar toda la UI como administrador. Los watchers también pueden desbordarse. [S37] [S38] [S39]

Proveedor NTFS opcional: capturar `(journal_id,U0)`, enumerar una generación de catálogo, reproducir desde U0 y reconciliar cada observación de forma idempotente. El cursor solo avanza en la transacción que confirma los efectos correspondientes. Verificar que U0 sigue retenido; si no, reconciliar catálogo otra vez. Tratar pares rename como indicios y resolver por identidad aunque falte uno. Si cambia journal ID, volumen o formato, o aparece un gap, registrar causa y reconciliar **metadatos**, preservando contenido, extracción y vectores que puedan volver a vincularse.

Proveedor base: enumeración ordinaria, watcher y reconciliación periódica. No afirmar que todos los archivos no vistos fueron borrados si la enumeración estuvo incompleta por acceso, red o cancelación. Cada generación registra `scan_complete`, raíces cubiertas y errores; la eliminación solo se confirma dentro de un alcance totalmente inspeccionado. MFT no autoriza leer contenido raw para eludir ACL. ADS, reparse points, nombres UTF-16, rutas largas y sensibilidad a mayúsculas necesitan una política explícita; los no soportados se declaran, no se ignoran silenciosamente.

Si se introduce Rust, `windows-rs` aporta bindings oficiales y `ColinFinck/ntfs` un parser de bajo nivel. Elegir API Win32 o parser raw según necesidad, licencia y pruebas de corrupción; ninguno aporta por sí solo un catálogo consistente con ACL. Fijar crate/commit, lockfile, flags de CPU y soporte de Windows. No prometer binarios AVX-512 universales ni trasladar números de Raycast al scanner propio. [S40] [S41]

## 9. Hashes, deduplicación y grafo de invalidación

### 9.1 Identidad de bytes frente a identidad de entrada

Conservar SHA-256 como algoritmo inicial simplifica compatibilidad con la caché actual. BLAKE3 es un candidato a medir para hashing de archivos: su implementación ofrece SIMD y paralelismo opcional; activar una dependencia Rayon no vuelve paralelas todas las llamadas. El tiempo de I/O puede dominar y usar todos los núcleos puede perjudicar la búsqueda. Registrar algoritmo y dominio, no cambiar identificadores históricos implícitamente. [S42]

Usar hashes con separación de dominios y serialización canónica de campos con longitud; no concatenar strings ambiguas. La identidad fuerte por hash es una garantía práctica bajo sus supuestos criptográficos; ante una colisión simulada o inconsistencia de bytes, tratar como miss y poner el artefacto en cuarentena. En caché textual se conservan y comparan bytes exactos como ya hace Scout. Un hash perceptual detecta similitud visual y jamás autoriza compartir contenido como si fuera idéntico ni borrar originales.

```text
content_key = H(domain, security_scope, hash_algorithm, full_bytes, byte_length)
extract_key = H(content_key, extractor_artifact, config, language_policy)
segment_key = H(payload_canonical_bytes, segment_contract, modality)
input_key   = H(prepared_input_bytes, embedding_profile_id)
vector_key  = H(security_scope, input_key, embedding_space_id)
```

Los localizadores pertenecen al vínculo entre documento y segmento, no necesariamente a la identidad del payload. Dos páginas iguales de dos archivos pueden compartir inferencia conservando dos evidencias distintas. Si se añade contexto, título o prefijo al input, sus bytes entran en la clave. El hash del archivo no sustituye a la huella del input del encoder.

### 9.2 Cortes estables y capas distintas

Los cortes fijos actuales 3000/350 se desplazan si se inserta texto al inicio. Evaluar segmentación estructural por párrafo, sección, página, símbolo de código o intervalo ASR, con presupuesto de tokens del tokenizer efectivo. Mantener cobertura y offsets; no recortar entrada para anunciar más fragmentos/s. Una ventana de agrupación por longitud puede reducir padding, pero se mide incluyendo tokenización, latencia y memoria y se compara con el ordenamiento que ya haga la biblioteca.

CDC binario, como el documentado por restic, es una capa opcional de almacenamiento/lectura; no equivale al segmento semántico. Un bloque repetido dentro de PDF/ZIP no permite actualizar arbitrariamente una extracción sin volver a parsear el contenedor. Preservar segmentos de texto después de reextraer sí puede evitar inferencias. No fijar tamaños de CDC de un sistema de backups como ventanas de modelo. [S43]

### 9.3 Invalidación mínima obligatoria

| Cambio | Invalidar | Preservar |
|---|---|---|
| Ruta, carpeta o letra de unidad | Ubicaciones y vistas de ruta | Contenido y vectores con input independiente de ruta |
| Título derivado de nombre en perfil actual | Input/documento afectado si cambia título | Otros documentos/perfiles; no prometer cero inferencias actuales |
| Bytes del original | Revisión y extracción dependiente | Derivados de otras revisiones y payloads iguales reutilizables |
| Versión/configuración de extractor | Solo extracciones que dependan de ella | Metadatos, originales y perfiles no afectados |
| Idioma OCR o modelo ASR | Canal OCR/ASR correspondiente | Embeddings visuales/acústicos independientes vigentes |
| Segmentador/contexto/prefijos | Manifiestos e inputs afectados | Vectores cuyo input exacto y perfil sigan iguales |
| Pesos/tokenizer/pooling/dimensión/normalización | Espacio de embeddings nuevo | Texto extraído, originales y espacio anterior para retorno |
| Pesos de RRF o UI | Ranking/vistas pertinentes | Todos los embeddings |
| Estructura ANN | Vista ANN de la generación | Vectores canónicos; sin inferencia |
| Gap USN | Confianza del catálogo de cambios | Contenido/extracción/vectores para reconciliar |

Se define un nuevo perfil de contenido con título constante o sin título mutable, respetando la preparación requerida por el modelo y evaluando calidad. Nombre/ruta siguen disponibles en FTS y ranking. Puede existir un vector de metadatos opcional que sí cambie tras rename, medido separadamente. El criterio «cero inferencias tras renombrar» se aplica a embeddings **de contenido** del nuevo contrato; no se falsifica manteniendo vectores antiguos bajo una entrada declarada distinta. La migración del perfil es un backfill selectivo y consentido por la política de recursos, nunca un borrado automático del índice anterior.

## 10. Contratos de servicios y esquema de datos

### 10.1 Contratos operativos versionados

| Contrato | Entrada y salida obligatorias | Garantías |
|---|---|---|
| `Discover(root,cursor)` | Observaciones con proveedor, volumen, ID opcional, padre/nombre, atributos, revisión y cobertura; próximo cursor | No abre contenido; no confunde ausencia con borrado |
| `ReadRevision(file,expected)` | Handle ordinario y revisión esperada; content ref o changed/denied/offline/unstable | No publica hash de lectura inestable |
| `Extract(content,profile)` | Contenido inmutable, perfil y cancelación; manifiesto de unidades/payloads/anchors | Declara límites, fallos y cobertura parcial |
| `Segment(manifest,contract)` | Representación con origen; segmentos e input hashes | No pierde offsets ni ejecuta contenido activo |
| `Embed(inputs,profile)` | Inputs preparados exactos y perfil; vectores y métricas | Valida count, order, dimensión, finitud, norma y perfil |
| `Commit(job,lease,expected)` | Revisión esperada y referencias durables | Transacción idempotente; rechaza lease/revisión obsoleta |
| `Search(query,principal,filters)` | Consulta, ámbito y presupuesto; hits, evidencia y cobertura | Filtra elegibilidad antes del top-k y revalida al abrir |
| `Reconcile(root,reason)` | Alcance y motivo; catálogo actualizado | Tiene prohibido vaciar todos los vectores por un gap |

En IPC, mensajes JSON UTF-8 con framing por longitud o líneas limitadas, stdout reservado al protocolo y stderr a logs saneados; versión mayor incompatible produce error explícito. Límites configurados de mensaje/payload y timeout. Los grandes binarios viajan por referencias a blobs autorizados, no base64 ilimitado. Los endpoints locales deben autenticar sesión o usar named pipes con ACL; escuchar en loopback no constituye por sí solo control de acceso. No exponer el servidor de embeddings a la red.

Ejemplo ilustrativo de unidad extraída; no contiene datos reales del usuario:

```json
{
  "protocol": "scout.extract.v1",
  "job_id": "job-demo-001",
  "revision_id": "rev-demo-001",
  "extract_profile": "pdf-text-v2",
  "payload_id": "payload-demo-001",
  "modality": "text",
  "anchor": {
    "kind": "pdf_page", "page_1based": 3,
    "bbox_normalized": [0.10, 0.15, 0.90, 0.75],
    "coordinate_origin": "top_left"
  },
  "coverage": {"state": "partial", "reason": "page_limit"},
  "quality": {"ocr": false, "confidence": null},
  "warnings": ["remaining_pages_not_processed"]
}
```

Un schema real discrimina anchors por `kind`: páginas y bbox; texto con offsets Unicode y mapa al original; código con líneas; audio/video con tiempos enteros en milisegundos y timebase/pista; imágenes con orientación y espacio de coordenadas. Precisar si offsets son bytes UTF-8, escalares Unicode o unidades UTF-16. La versión actual corta strings .NET por unidades UTF-16; un nuevo segmentador no puede asumir equivalencia con caracteres o tokens. No usar simultáneamente campos incompatibles ni fabricar timestamps desde el embedding.

`embedding_profile_id` debe ser hash canónico de pesos/revisión/SHA, tokenizer/processor, prompt templates, modalidad, pooling, dimensión, normalización, política numérica/cuantización, cobertura de tokens y runtime validado. Hardware observado se registra en métricas; cambiar dispositivo solo conserva el perfil cuando la política de compatibilidad lo admite. Un perfil heredado incompleto se marca `legacy_unknown`, no se rellena con datos supuestos.

### 10.2 Esquema lógico propuesto

El siguiente DDL es un contrato de referencia **no aplicado**. Está destinado a adaptar las tablas actuales con migraciones aditivas; no a ejecutarse indiscriminadamente sobre bases personales. Incluye las relaciones principales, pero los estados, validadores de JSON, políticas de permisos y publicación de generaciones requieren implementación y pruebas.

```sql
PRAGMA foreign_keys = ON;
CREATE TABLE volume_instance (
 id TEXT PRIMARY KEY, provider TEXT NOT NULL, fs_kind TEXT,
 native_serial BLOB, enrollment_nonce BLOB NOT NULL,
 state TEXT NOT NULL
);
CREATE TABLE file_instance (
 id TEXT PRIMARY KEY,
 volume_id TEXT NOT NULL REFERENCES volume_instance(id),
 native_id BLOB, incarnation INTEGER NOT NULL,
 state TEXT NOT NULL,
 UNIQUE(volume_id,native_id,incarnation)
);
CREATE TABLE location (
 id TEXT PRIMARY KEY,
 file_id TEXT NOT NULL REFERENCES file_instance(id),
 parent_id TEXT REFERENCES file_instance(id),
 name_utf16 BLOB NOT NULL, provider_path TEXT NOT NULL,
 security_scope TEXT NOT NULL,
 valid_from INTEGER NOT NULL, valid_to INTEGER
);
CREATE INDEX location_file ON location(file_id,valid_to);
CREATE TABLE content (
 id TEXT PRIMARY KEY, algorithm TEXT NOT NULL,
 full_hash BLOB NOT NULL, byte_length INTEGER NOT NULL,
 security_scope TEXT NOT NULL,
 UNIQUE(security_scope,algorithm,full_hash,byte_length)
);
CREATE TABLE revision (
 id TEXT PRIMARY KEY,
 file_id TEXT NOT NULL REFERENCES file_instance(id),
 content_id TEXT REFERENCES content(id),
 observed_size INTEGER NOT NULL, mtime INTEGER,
 observed_usn BLOB, observed_at INTEGER NOT NULL,
 state TEXT NOT NULL
);
CREATE INDEX revision_file ON revision(file_id,observed_at);
CREATE TABLE instance_head (
 file_id TEXT PRIMARY KEY REFERENCES file_instance(id),
 current_revision_id TEXT NOT NULL REFERENCES revision(id)
);
CREATE TABLE extraction (
 id TEXT PRIMARY KEY,
 content_id TEXT NOT NULL REFERENCES content(id),
 profile_id TEXT NOT NULL, coverage TEXT NOT NULL,
 warnings_json TEXT NOT NULL,
 UNIQUE(content_id,profile_id)
);
CREATE TABLE segment_payload (
 id TEXT PRIMARY KEY, modality TEXT NOT NULL,
 payload_hash BLOB NOT NULL, contract_id TEXT NOT NULL,
 security_scope TEXT NOT NULL, blob_ref TEXT NOT NULL,
 UNIQUE(security_scope,payload_hash,contract_id)
);
CREATE TABLE extraction_segment (
 extraction_id TEXT NOT NULL REFERENCES extraction(id),
 ordinal INTEGER NOT NULL,
 payload_id TEXT NOT NULL REFERENCES segment_payload(id),
 anchor_json TEXT NOT NULL,
 PRIMARY KEY(extraction_id,ordinal)
);
CREATE TABLE embedding_space (
 id TEXT PRIMARY KEY, contract_json TEXT NOT NULL,
 dimensions INTEGER NOT NULL CHECK(dimensions > 0),
 metric TEXT NOT NULL, normalization TEXT NOT NULL
);
CREATE TABLE vector_artifact (
 id TEXT PRIMARY KEY, security_scope TEXT NOT NULL,
 space_id TEXT NOT NULL REFERENCES embedding_space(id),
 input_hash BLOB NOT NULL, vector BLOB NOT NULL,
 checksum BLOB NOT NULL,
 UNIQUE(security_scope,space_id,input_hash)
);
CREATE TABLE payload_vector (
 payload_id TEXT NOT NULL REFERENCES segment_payload(id),
 vector_id TEXT NOT NULL REFERENCES vector_artifact(id),
 PRIMARY KEY(payload_id,vector_id)
);
CREATE TABLE embedding_claim (
 security_scope TEXT NOT NULL,
 space_id TEXT NOT NULL REFERENCES embedding_space(id),
 input_hash BLOB NOT NULL,
 state TEXT NOT NULL, lease_token TEXT, lease_until INTEGER,
 vector_id TEXT REFERENCES vector_artifact(id),
 PRIMARY KEY(security_scope,space_id,input_hash)
);
CREATE TABLE journal_cursor (
 volume_id TEXT PRIMARY KEY REFERENCES volume_instance(id),
 journal_id BLOB NOT NULL, next_usn BLOB NOT NULL,
 first_observed_usn BLOB, schema_version INTEGER NOT NULL
);
CREATE TABLE job (
 id TEXT PRIMARY KEY, dedupe_key TEXT NOT NULL UNIQUE,
 stage TEXT NOT NULL, expected_revision TEXT,
 target_profile TEXT NOT NULL, state TEXT NOT NULL,
 lease_owner TEXT, lease_epoch TEXT, lease_token TEXT,
 lease_until INTEGER, checkpoint_json TEXT,
 attempts INTEGER NOT NULL DEFAULT 0,
 next_attempt_at INTEGER, error_code TEXT
);
CREATE INDEX job_ready ON job(state,next_attempt_at);
CREATE INDEX job_lease ON job(lease_epoch,lease_until);
CREATE TABLE index_outbox (
 sequence INTEGER PRIMARY KEY,
 operation TEXT NOT NULL, entity_id TEXT NOT NULL,
 target_generation TEXT NOT NULL, payload_json TEXT NOT NULL,
 delivered_at INTEGER
);
CREATE TABLE index_generation (
 id TEXT PRIMARY KEY, kind TEXT NOT NULL,
 profile_id TEXT, source_watermark INTEGER NOT NULL,
 state TEXT NOT NULL, activated_at INTEGER
);
CREATE TABLE revision_publication (
 revision_id TEXT NOT NULL REFERENCES revision(id),
 extraction_id TEXT NOT NULL REFERENCES extraction(id),
 generation_id TEXT NOT NULL REFERENCES index_generation(id),
 state TEXT NOT NULL,
 PRIMARY KEY(revision_id,extraction_id,generation_id)
);
CREATE VIRTUAL TABLE segment_fts USING fts5(
 text, payload_id UNINDEXED, security_scope UNINDEXED
);
```

Para datos no NTFS puede faltar `native_id`; SQLite permite varios NULL en UNIQUE. Esas instancias se resuelven por el proveedor y UUID local, no por una falsa identidad universal. Un índice de unicidad de ubicaciones vigentes necesita un `name_key` calculado con la sensibilidad real del directorio; no sustituirlo por NOCASE global sin verificar. Las generaciones de catálogo y visibilidad por revisión deben integrarse con el esquema legacy antes de activar lecturas nuevas.

La validez del vector exige `length(vector)=4*dimensions` si se almacena float32 little-endian, valores finitos, norma esperada y checksum; esas comprobaciones cruzan tablas y deben ejecutarse en la capa de escritura o triggers cuidadosamente diseñados. Guardar precisión/endianness en el contrato. `payload_vector` representa el input preparado según contrato: si depende de contexto adicional, persistir también su manifiesto exacto, no asociar cualquier vector del mismo texto sin contexto. Antes de activar búsquedas, `Commit` debe verificar que instancia, revisión, contenido, extracción, payload y vector pertenecen al mismo ámbito autorizado, que el manifiesto corresponde al input exacto y que `instance_head` y `revision_publication` permiten publicar esa revisión en la generación activa. Los FK por sí solos no garantizan estas relaciones de ámbito ni que una revisión pertenezca a la instancia indicada. Las consultas filtran por ese vínculo vigente, nunca por cualquier vector asociado históricamente al payload.

FTS se actualiza transaccionalmente con su fuente o mediante outbox durable y un watermark de generación que no publique mezclas incoherentes. `security_scope UNINDEXED` no es una barrera de acceso por sí sola: toda consulta debe filtrar ámbito y permisos, y los previews revalidan el original. Si ANN está en otro almacén, outbox idempotente y generación activa coordinan commits; no hay transacción distribuida implícita.

Los blobs externos se escriben en temporal dentro del mismo volumen, se validan y hacen durables antes de publicar referencias. Un crash puede dejar un huérfano sin referencia, que GC elimina tras un periodo de seguridad. Nunca debe quedar una referencia confirmada a un blob no durable. GC por referencias incluye generaciones de retorno, jobs/checkpoints y dominios de seguridad; no borrar artefactos simplemente por antigüedad mientras están en uso.

## 11. Scheduler durable, multihilo y procesamiento heterogéneo

### 11.1 Trabajos, leases y commits

Separar estado del trabajo de disponibilidad de fuente y cobertura del resultado. La secuencia base es `pending -> leased -> running -> committed`; hay salidas `retry_wait`, `blocked`, `cancelled`, `superseded`. `paused` es una política persistida de admisión del scheduler, no una mentira de que un kernel GPU a mitad ya se detuvo. `offline`, `denied` y `unsupported` explican bloqueos; `partial` describe cobertura del artefacto. Un único conjunto de estados que mezcle todos estos conceptos se vuelve ambiguo.

`dedupe_key` incluye etapa, input revision y target profile. Un lease tiene dueño, época de proceso y token único; toda confirmación lo compara para impedir que un worker antiguo publique después de ser reemplazado. La entrega es al menos una vez: el commit debe ser idempotente para obtener un solo efecto observable. Renovar leases de trabajos largos. Exigir un único coordinador mediante bloqueo exclusivo verificable; solo recuperar inmediatamente un lease anterior cuando su dueño haya terminado de forma comprobada y se haya cercado su token. En caso de varios procesos o estado incierto, esperar vencimiento y usar fencing antes de reasignar; una época diferente por sí sola no prueba abandono. Para IPC tardío conservar versión de input esperada y token; descartar respuestas de revisiones obsoletas.

La deduplicación por revisión no evita dos inferencias simultáneas de copias diferentes. `embedding_claim` coordina un único cálculo en vuelo por `(security_scope,space_id,input_hash)`: consultar artefacto confirmado, adquirir claim transaccional con token, volver a comprobar caché y hacer que los demás consumidores esperen/reutilicen su resultado. Renovación y fencing siguen las reglas anteriores. En una ejecución sin fallos esto exige una sola llamada por input nuevo; después de un crash en la ventana entre inferencia y commit puede repetirse el cálculo, pero solo se confirma un artefacto y las llamadas repetidas se contabilizan. No prometer ejecución exactamente una vez de una operación externa sin confirmación durable.

No mantener una transacción SQLite abierta durante OCR, ASR o inferencia. Confirmar unidades pequeñas: página, segmento acústico, grupo acotado de frames o lote de inputs. Los checkpoints identifican artefactos completos; no serializan memoria GPU ni estados internos no estables del hasher. Repetir una unidad incompleta está permitido y se cuenta. La consolidación documental solo ocurre cuando el manifiesto confirma todas las unidades requeridas o declara explícitamente una cobertura parcial publicada como tal.

### 11.2 Pausa, cancelación, cierre e hibernación

Microsoft documenta un margen de aproximadamente dos segundos para atender `PBT_APMSUSPEND`; una notificación de reanudación automática no significa que el usuario esté presente. No se puede esperar al evento para guardar un documento de minutos. Persistir progreso continuamente protege también ante corte eléctrico y terminación forzada. [S44] [S45]

Al pausar: persistir la política, dejar de admitir unidades nuevas, solicitar cancelación cooperativa y cerrar el lote terminado mediante commit corto. Si una biblioteca no admite cancelación rápida, aislarla y aplicar timeout; terminar solo procesos propios tras el plazo, dejando pendiente la unidad no confirmada. No marcarla completada por haber solicitado cancelación. Consulta y prioridad interactiva también ceden trabajo en fronteras seguras.

Al suspender: persistir la información mínima ya disponible y detener admisión; no intentar drenar sin límite ni impedir hibernación por defecto. Al volver: comprobar volúmenes, vigencia del journal, reloj/época de leases y revisión de fuentes; recrear contextos GPU perdidos y reanudar unidades pendientes según la política persistida. Un equipo apagado o hibernado no procesa. Reanudar significa continuar el trabajo confirmado al despertar, no afirmar actividad física durante el apagado.

Tras cerrar/reabrir Scout, conservar la decisión del usuario: paused permanece pausado; cancelar no equivale a borrar derivados; continuar la cola puede ser una opción explícita y visible. La instalación actual requiere iniciar/reanudar semántica con su acción: cualquier cambio de ese comportamiento es una decisión de producto separada.

### 11.3 Presupuestos y política CPU/iGPU/dGPU

La ruta preferente es paralelizar **etapas**, antes de repartir un mismo modelo entre todos los dispositivos: lectura/hash y parsers en CPU, OCR/ASR donde estén validados, embeddings en el backend elegido y un escritor SQLite. Canales acotados limitan bytes preparados y lotes en vuelo; backpressure evita preparar diez videos cuando solo cabe un batch. Los límites de cola se expresan en bytes/tokens/duración, no únicamente número de archivos.

Probar hilos 1/2/4/8 y tamaños de lote representativos. Reservar margen a la UI y evitar oversubscription entre .NET, PyTorch, BLAS, OCR y FFmpeg. Un proceso por núcleo que cargue otra copia del modelo puede agotar RAM/VRAM. En un equipo híbrido, afinidad P/E-core requiere detección y pruebas; no codificar topologías de esta laptop como universales.

iGPU comparte RAM y ancho de banda, dGPU tiene transferencias y VRAM propia. Usarlas simultáneamente puede empeorar energía, temperatura y p95. Model sharding, ejecución de etapas diferentes y reparto de trabajos independientes son estrategias distintas. No sumar fragmentos/s de pruebas aisladas para anunciar el rendimiento concurrente. La selección conserva la política actual y añade capacidad validada por **modalidad**, modelo y backend, no solo «GPU encontrada».

llama.cpp ofrece CPU/CUDA/Vulkan/Metal según build; soporte de texto no certifica que ese mismo ejecutable incluya el recorrido multimodal. ONNX Runtime/WinML/OpenVINO son experimentos futuros que requieren exportación y operadores efectivos. DirectML figura en mantenimiento sostenido con restricciones de sesión; la documentación OpenVINO EP distingue la transición al Plugin EP. No tratar sus nombres como aceleración automática de EmbeddingGemma 2. [S46] [S47] [S48] [S49]

Autotuning persistido por equipo/runtime/modelo, con fecha y condiciones, mide ventanas cortas y conserva baseline. Su coste se contabiliza; no repetir una calibración cara en cada archivo. OOM reduce presupuesto, vacía temporales seguros y reintenta input idéntico bajo el mismo perfil compatible. Cambio de modelo, cuantización o cobertura no es un fallback transparente: exige otro perfil y no debe mezclarse con el índice anterior.

### 11.4 Progreso y observabilidad

Registrar tiempo calendario (inicio-fin, incluye apagados), tiempo activo despierto, tiempo en pausa, espera de cola, lectura/hash, extracción, tokenización, inferencia, commit y consulta. Las etapas solapadas no se suman para deducir wall total. Instrumentar desde cada frontera con reloj monotónico; cerrar intervalos activos al suspender y validar saltos de reloj al volver. Persistir acumulados para sesiones cortas y reinicios. La ETA usa tasas recientes por modalidad y rangos de incertidumbre; puede decir «insuficientes datos».

Contadores mínimos: archivos descubiertos, revisiones estables, bytes leídos, páginas/segundos cubiertos, inputs totales/distintos, aciertos cache global/intralote, llamadas reales al modelo, outputs rechazados por obsolescencia, unidades repetidas tras crash, jobs bloqueados por motivo, RAM del árbol de procesos, VRAM y presupuesto retenido. Energía solo cuando haya medición disponible y con alcance declarado; porcentaje de utilización no demuestra eficiencia ni atribución exclusiva a Scout.

La UI muestra una frase simple: «Nombres disponibles; 120 documentos con texto; 30 pendientes de significado; audio pausado». Los detalles técnicos quedan en diagnóstico. No ocultar errores permanentes bajo «terminado» ni presentar una suma de archivos de costos distintos como un porcentaje temporal exacto.

## 12. Extracción multimodal y evidencia navegable

### 12.1 Canales complementarios

| Entrada | Procesamiento propuesto | Evidencia y límites visibles |
|---|---|---|
| Texto/código | Decodificación, estructura/tokenización, texto completo permitido por cuota | Offsets/líneas/símbolos, idioma, límites y generados excluidos |
| PDF digital | PdfPig actual + QA; render opcional por página | Página/bbox, columnas, texto ilegible y cobertura |
| PDF escaneado | Render acotado, OCR por página y vector visual opcional | Página/bbox/confianza OCR, texto no inventado |
| Imagen/captura | Orientación EXIF, normalización, OCR y embedding visual independientes | Regiones y preprocesado; no considerar similar como idéntico |
| Audio | Decodificar PCM, VAD/ASR y embedding acústico por ventanas | Canal/pista, idioma, tiempos contra original, solape |
| Video | Frames por intervalo/escena, audio y ASR; unión temporal | Instante, cobertura muestreada, partes no analizadas |
| CAD/BIM | Plugin autorizado de metadatos/preview en fase futura | No inferir cotas, geometría o mediciones válidas desde un vector |

Embedding acústico no entrega transcripción; embedding visual no entrega texto OCR ni geometría verificada. OCR/ASR alimentan FTS para términos exactos, códigos o nombres, y embeddings como canal distinto. Conservar imagen/frame/audio de origen por referencia y evidencia trazable. Un frame cada cierto tiempo no prueba cobertura de todas las acciones de un video; audio, escenas breves y silencios se evalúan aparte.

### 12.2 Herramientas candidatas y licencias

Conservar PdfPig hasta demostrar necesidad de reemplazo. PDFium/pypdfium2 es una alternativa para render/texto, con revisión de avisos del binario. Tesseract ofrece OCR local y salidas estructuradas como TSV/hOCR bajo Apache 2.0; requiere idiomas, orientación y preprocesado adecuados. No ejecutar OCR sobre todo PDF si ya tiene texto útil: detectar por página y medir cobertura, evitando duplicaciones entre texto existente y OCR. [S50] [S51]

Whisper es una referencia ASR local multilingüe; whisper.cpp y faster-whisper son implementaciones/ejecuciones candidatas con compromisos diferentes. Seleccionar revisión, pesos y precisión por calidad ES/EN y consumo, no solo velocidad. Usar detección de voz y políticas de no-speech para reducir texto espurio. Diarización es otro módulo, no una función acreditada por instalar Whisper. Guardar timestamps y advertencias de baja confianza; no etiquetar como transcripción exacta sin evaluación. [S52] [S53] [S54]

FFmpeg/ffprobe permite decodificar y obtener información temporal. La licencia depende de la configuración: base LGPL y componentes opcionales GPL o no redistribuibles. Registrar build configuration y avisos; un proceso separado no elimina obligaciones. PDF cifrado se marca protegido y requiere flujo explícito de contraseña; HTML no ejecuta scripts ni descarga recursos remotos en extracción. [S55]

### 12.3 Límites, fallos y precisión

Cada perfil declara páginas, píxeles, caracteres, tokens, segundos, tamaño descomprimido y recursos máximos. Cambiar un límite crea otra cobertura/configuración, no borra todo el índice. `partial(page_limit)` y `empty(no_text)` son estados distintos. Si falla la nueva extracción, conservar la anterior como histórica y no publicarla como vigente; la reparación PDF actual ya aporta un patrón de no pérdida del texto previo.

Los cortes audio/video llevan solape y mapa temporal a la pista original; al fusionar resultados se colapsan pasajes superpuestos con una regla explícita y se conserva evidencia. Excluir silencio, frames casi iguales o repetidos puede ahorrar cómputo, pero esas heurísticas se evalúan para no omitir escenas o palabras breves. No declarar igualdad exacta por hash perceptual.

Para contenido científico, fórmulas y tablas, separar extracción textual, render visual y limitaciones. Una búsqueda semántica puede recuperar una página relevante sin garantizar una fórmula transcrita correctamente. Los documentos de ingeniería no deben recibir medidas, nombres de recintos o conclusiones técnicas inventadas por el pipeline.

## 13. Protección de datos, exclusiones y borrado

Índices, embeddings y transcripciones contienen información sensible. Directorios y pipes con ACL del usuario, mínimos privilegios, procesos hijos propios supervisados y red deshabilitada para extracción por defecto. No subir corpus, consultas o qrels sin una solicitud explícita. Las muestras para benchmarking permanecen locales; compartir solo agregados saneados. Logs sin texto íntegro, rutas sensibles o tokens; diagnóstico con IDs y códigos de error, con opción local explícita para ampliar detalle.

Aplicar exclusiones antes de leer y al cambiar configuración; impedir bucles y escape por symlinks/reparse points. No hidratar cloud ni cruzar límites de raíces por iniciativa de un extractor. Escanear MFT no autoriza mostrar nombres/snippets inaccesibles. Revalidar autorización al consultar y al abrir; un cache hit no concede acceso. No compartir deduplicación entre usuarios o dominios de seguridad por defecto.

Workers de PDF/Office/media son superficie de ataque: tiempo/memoria/expansión ZIP/píxeles/páginas/duración limitados, parser fijado y política de actualización. OCR/ASR temporales locales con cuota y TTL. No registrar contraseñas de documentos ni guardarlas sin un almacenamiento de secretos explícito. El cifrado de disco/BitLocker puede proteger datos en reposo según el equipo; no afirmar que SQLite estándar ya cifra por sí mismo. Si se exige cifrado de aplicación, elegir y evaluar un backend específico con gestión de claves y costes.

Al excluir/borrar: retirar visibilidad inmediatamente, cancelar jobs y quitar referencias de la revisión/ubicación. GC elimina derivados cuando no los requieren otras ubicaciones autorizadas, checkpoints o generaciones retenidas. Documentar conservación de respaldo y rollback. Borrado lógico, compactación y eliminación física en SSD/WAL/backups no son equivalentes. No ejecutar VACUUM, borrar modelos o resetear bases como paso rutinario de una optimización.


## 14. Migración incremental y plan ejecutable para Codex

Este plan no autoriza a borrar originales ni a reiniciar índices. La primera entrega es una mejora pequeña y verificable; no una reescritura total. Conservar la funcionalidad actual mientras se añaden identidades y contratos.

### 14.1 Fases, dependencias y entregables

| Fase | Trabajo concreto | Salida revisable | Puerta de avance |
|---|---|---|---|
| F0: baseline | Refijar raíz/estado/binario/perfil, inventariar esquema y tests; respaldo consistente | Manifiesto, diagrama del recorrido real, log de pruebas | Sin escrituras al índice personal durante auditoría |
| F1: observabilidad | Tiempos por etapa, tiempo activo y calendario, inferencias reales y razones de invalidación | Diagnóstico y registro reproducible | Overhead medido y sin contenido privado en logs |
| F2: identidad | Tablas aditivas de volumen/instancia/ubicación; backfill acotado | Rename/move/hard-link tests sobre fixtures | Mismo ranking legacy, sin perder filas ni vínculos |
| F3: contenido | Hashes completos bajo presupuesto, perfiles/manifiestos e inputs canónicos | Caché persistida y procedencia legacy preservada | Reutilización exacta; colisión simulada y corrupción seguras |
| F4: scheduler | Cola durable, leases, checkpoints por unidad y outbox | Pruebas de crash, pausa y reinicio | Cero pérdida de unidades confirmadas y cero publicación obsoleta |
| F5: eventos | NTFS/USN opcional y fallback; reconciliación con gaps | Comparación con inventario de referencia | Sin Windows Search, sin elevación obligatoria ni reset semántico |
| F6: contrato contenido | Perfil independiente de nombre, segmentación estable experimental | Generación paralela y calidad por archivo | Rename sin inferencias de contenido y calidad aceptable |
| F7: multimodal | PDF/OCR e imágenes primero; luego audio/ASR; video al final | Matriz por modalidad, cobertura y localizadores | Calidad, recursos, licencias y fallos validados por canal |
| F8: escalado | ANN/reranking o Rust adicional solo si el perfil lo exige | Experimento comparativo y flag reversible | Mejora de p95/calidad dentro del presupuesto |

F2–F4 pueden diseñarse conjuntamente, pero sus cambios se entregan por separado y sin mezclar migraciones de modelo con catálogo. F5 no bloquea una identidad Win32 útil. F6 tiene coste de backfill semántico real: no ejecutarlo en toda la biblioteca hasta medir una muestra y fijar la política de recursos. F7 no debe depender de F8. Se mantiene aplazado el modelo compacto para equipos modestos hasta una decisión específica; no introducirlo silenciosamente como fallback.

Cada fase incluye DDL versionado e idempotente, marcador de progreso y validación de lectura antes de activar escritura nueva. El backfill usa lotes cortos y puede pausarse; no añade una transacción que bloquee toda la biblioteca. No cambiar claves legacy sin una tabla de correspondencia durable. Conservar `legacy_unknown` cuando falte procedencia, en lugar de atribuir a todos los vectores el perfil actual.

### 14.2 Respaldo y publicación sin pérdida

Antes de cambiar datos, identificar rutas reales de cada base y sus WAL, perfil activo, aplicación y árbol de procesos. Para un respaldo activo utilizar SQLite Online Backup con el proveedor compatible; alternativamente cerrar coordinadamente la aplicación y procesos escritores y copiar una instantánea consistente con sus metadatos. Copiar solo `.sqlite` mientras hay escrituras WAL no garantiza un respaldo correcto. No abrir una instancia nueva del constructor de Scout solo para inventariar: sus constructores ejecutan migraciones. Inspeccionar con conexión `Mode=ReadOnly`/`query_only` cuando corresponda, o sobre una copia consistente.

Guardar fecha, tamaño, hashes y resultado de `integrity_check`/`foreign_key_check` en la copia. Probar restauración en otra ruta antes de declarar que hay rollback. Evitar el checkpoint/compactación/VACUUM sobre originales como método de inspección. Los hashes de bases vivas pueden cambiar legítimamente durante una lectura; no compararlos como si fueran una instantánea transaccional.

Publicar generaciones nuevas mediante puntero/manifest activo atómico o transacción coordinada. Mantener baseline legible y rutas claras para rollback. El código antiguo no debe abrir a ciegas tablas nuevas incompatibles: gate de schema version y salida segura. Una promoción no borra la generación anterior hasta cumplir la retención acordada y validar que ninguna referencia la necesita.

### 14.3 Prompt autocontenido para iniciar la implementación

El bloque siguiente se puede entregar a Codex junto con esta guía. Es una especificación de trabajo, no una indicación de que los cambios ya se hicieron.

```text
Trabaja sobre el Scout del usuario, empezando por localizar y verificar
C:\Work\active\Scout\Scout-dev. No uses un producto público llamado Scout.
Lee AGENTS.md aplicables, los cambios locales y la versión más reciente.
En el corte 2026-10-18 existía candidata local-16 con versión 0.11.1,
RRF, snapshot exacto, SIMD, caché exacta y checkpoints ya implementados.
Verifica de nuevo: el código puede haber avanzado desde este documento.

Primero completa F0/F1: inventario de fuentes/binarios/perfiles/datos,
respaldo consistente y diagnóstico de coste de extracción, inferencia,
guardado, consultas, cache hits y tiempo activo frente a calendario.
Usa fixtures o copias para pruebas. No cambies el índice personal para medir.
Después entrega F2 como un cambio acotado: identidad de instancia y
ubicación separadas, tablas aditivas y backfill reanudable, preservando
el recorrido legacy. Añade pruebas de rename/move/hard links/reemplazo.

Restricciones obligatorias:
- No depender de Windows Search ni reactivarlo para resolver búsquedas.
- No borrar/resetear índices, modelos, checkpoints o preferencias.
- No regenerar vectores por cambio de UI, RRF o ruta cuando su input
  y perfil sean idénticos. Reconoce que el perfil legacy incluye título:
  no prometas cero inferencias de rename hasta el contrato de F6.
- Separar FP32, Q8 y cualquier modelo/chunker nuevo por perfil/generación.
- No truncar contenido ni bajar dimensiones como optimización encubierta.
- No subir documentos, consultas, qrels o embeddings a servicios externos.
- Mantener apps/nombres/texto utilizables mientras se procesa semántica.
- Persistir progreso por unidades y soportar pausa, crash e hibernación.
- Respetar ACL/exclusiones y raíces offline; no convertir ausencia en borrado.
- Mantener copia de retorno y pruebas de restauración antes de promover.

Prioriza el menor cambio verificable. Rust, MFT/USN, nuevo modelo compacto,
ANN y multimodalidad son fases separadas; no implementes todo de una vez.
Cada entrega informa fuentes cambiadas, esquema, migración, pruebas,
métricas con alcance, riesgos pendientes y cómo volver al baseline.
No anuncies pruebas históricas como si las hubieras vuelto a ejecutar.
```

## 15. Benchmarks, corpus y criterios de aceptación

Todos los umbrales siguientes son **PROPUESTA de objetivos**, no resultados medidos. Se fijan sobre hardware/corpus declarados y se revisan antes de optimizar. Los resultados históricos del capítulo 2 se mantienen separados.

### 15.1 Diseño de experimentos reproducibles

Crear tres conjuntos independientes: fixtures sintéticos para invariantes, muestra real local consentida para rendimiento y corpus con qrels humanos para relevancia. Conservar hashes de originales y de cada input preparado, tamaño, tipo, idioma, estado de extracción y split tune/evaluation. Propuesta inicial de qrels: al menos 100 consultas, con categorías ES/EN, nombres exactos, frases, conceptos, código, negaciones y consultas sin respuesta. Añadir otras consultas reservadas al incorporar modalidades; no sustituir los fallos difíciles por ejemplos favorables.

Anotar relevancia por archivo y evidencia esperada por página/tiempo/región. Doble revisión de una fracción del corpus y desacuerdos documentados. Separar nombres de archivos de contenido para medir qué canal recuperó realmente la respuesta. No etiquetar como «humano» un corpus de ejemplos generados sin revisión; el evaluador existente confía en la etiqueta, no la certifica.

Usar `docs/EVALUADOR_REPRODUCIBLE.md` y sus herramientas como base. Mantener contratos de inputs y hashes de perfiles. No comparar 48 inputs de Scout con «48 archivos» de otro motor ni una vuelta caliente contra un arranque frío. No comparar cobertura completa con resúmenes/truncados. No eliminar la primera pasada lenta, los timeouts, OOM o errores; registrarlos en la fase que correspondan.

Por ejecución guardar hardware, CPU/ISA, RAM disponible, almacenamiento, driver, backend y dispositivo efectivo, build/runtime/modelo/tokenizer/prompt, alimentación, modo térmico conocido, concurrencia y orden de motores. Realizar al menos tres repeticiones comparables de consulta y varias ventanas activas de indexación; alternar o aleatorizar orden cuando sea posible. No afirmar representatividad estadística de una muestra acotada seleccionada por ruta.

Separar frío de proceso, frío de modelo y caché de SO: no son lo mismo. Registrar exactamente qué se reinició, qué cachés siguen calientes y qué no pudo controlarse. No borrar cachés productivas para fabricar una condición fría; emplear rutas/fixtures separados. La medición total incluye preparación y persistencia si se anuncia «indexación completa». Las tasas de inferencia por tokens/s o fragmentos/s se etiquetan como tales.

### 15.2 Matriz de pruebas funcionales y de interrupción

| Caso | Fixture/acción | Aceptación obligatoria |
|---|---|---|
| Sin cambios | Reabrir 3 veces el mismo corpus | Cero extracción completa e inferencias nuevas para inputs ya confirmados |
| Rename masivo | 10.000 nombres y un árbol de carpetas | Cero inferencias de contenido bajo F6; rutas vigentes sin duplicar archivos |
| Perfil legacy con título | Renombrar un documento | Reutilización solo si input exacto coincide; toda recomputación explicada |
| Cross-volume/copia | Copias idénticas y concurrentes con permisos diferentes | Hash permitido; una inferencia por input/perfil/scope en ejecución sin fallos mediante claim durable; ubicaciones independientes |
| Edición pequeña | Inicio/centro/final, PDF y DOCX | Correcta revisión; reutilizar todos los inputs exactos conservados, sin prometer un único miss |
| Timestamps engañosos | Cambiar bytes manteniendo longitud/mtime | Detección en verificación fuerte/reconciliación; no aceptar igualdad por metadatos |
| Reemplazo/ID reutilizado | Save atómico y delete/recreate | Sin heredar contenido incorrecto ni unir encarnaciones distintas |
| Gap/overflow | Journal nuevo, cursor fuera de rango y watcher overflow | Reconciliar catálogo sin reset de vectores reutilizables |
| Offline | Quitar y reconectar unidad durante scan | Sin purga masiva; disponibilidad correcta y revalidación al volver |
| Crash | Matar worker antes/después de cada commit y avance de cursor | Sin cursor adelantado; sin resultados incompletos; efecto idempotente |
| Pausa y hibernación | Ciclos antes/durante/después de lectura/inferencia/commit | Cero pérdida de unidades confirmadas; repetir solo lo no confirmado |
| Corrupción | Vector/checksum/blob/input alterado y colisión simulada | Miss/quarantine, diagnóstico y regeneración afectada, sin contaminar otros perfiles |
| Cancelación de consulta | Escribir una secuencia rápida de consultas | Solo la revisión vigente publica; resultados léxicos persisten ante fallo semántico |
| Seguridad | ACL revocada, exclusión nueva, reparse loop, cloud placeholder | Sin contenido no autorizado, escapes, hidratación implícita o bucles |
| Windows Search detenido | Ejecutar sin el servicio en fixture de equipo | Nombres, FTS y semántica propias siguen funcionando |
| No administrador/no NTFS | Denegar journal y usar exFAT/red | Fallback funcional y adaptador visible, sin elevar toda la UI |

El test de timestamps engañosos detecta una limitación real: una política que nunca relea hashes y confíe solo en size/mtime no puede garantizar detectar cualquier cambio offline. Definir auditoría de hashes por riesgo y presupuesto, y declarar ese periodo de detección. No prometer detección instantánea imposible sin observar cambios o leer bytes.

La deduplicación de llamadas se comprueba con dos consumidores concurrentes y sin fallos, además de la unicidad del artefacto. Inyectar un crash entre retorno del modelo y commit puede causar repetición legítima de cómputo; contabilizarla y exigir un solo efecto confirmado. Probar dos coordinadores, leases aún vivos y mensajes tardíos para verificar fencing. Antes de habilitar la lectura nueva, probar revisión vigente, publicación de generación y rechazo de vínculos entre ámbitos de seguridad diferentes.

### 15.3 Calidad y rendimiento

Medir Recall@20, nDCG@10 y MRR por archivo, con macro-promedio por consulta y desglose por categoría/modalidad. La familia MRR@k se usa solo si se explicita el corte; el evaluador actual calcula MRR del ranking registrado. Consultas sin respuesta se informan separadamente, sin convertir métricas nulas en ceros de relevancia. Para OCR usar CER/WER frente a texto revisado; para ASR WER por idioma/ruido y localización temporal; para visual/video recall de archivo y acierto de página/intervalo. La confianza del OCR no es exactitud validada.

La búsqueda ANN se evalúa contra el oráculo exacto del mismo perfil/generación/filtros: objetivo inicial recall de vecinos @20 al menos 0,98, con p95 y memoria mejores en el caso que justifique introducirla. Ese número no garantiza relevancia humana. Para promover backend/chunker/modelo: objetivo inicial delta de nDCG@10 no inferior a -0,01 y Recall@20 no inferior a -0,01 sobre baseline, con análisis de fallos, categorías críticas y dispersión. Un promedio no puede ocultar pérdida grave de búsquedas exactas; los umbrales y tamaño de muestra requieren revisión humana.

Objetivos iniciales de latencia: vía léxica p95 de ejecución hasta 100 ms en corpus/equipo de referencia, midiendo aparte debounce/UI; consulta híbrida caliente p95 extremo a extremo hasta 750 ms, **incluyendo** la pausa adicional de 300 ms si se mantiene. Arranque frío de modelo se reporta aparte y también como experiencia total cuando ocurra. Estos objetivos no están acreditados por los tests actuales. Prioridad interactiva aceptada si durante ingestión el p95 no empeora más de 20% respecto al baseline equivalente o se mantiene dentro del objetivo acordado. Ajustar cifras tras F1, sin cambiar silenciosamente el alcance del reloj.

Objetivo de pausa: dejar de admitir nuevo trabajo en un segundo y alcanzar un punto seguro en dos segundos para unidades cooperativas. Workers no cooperativos tienen timeout declarado y no se confunden con cumplimiento de dos segundos. Pérdida de unidades confirmadas: cero. Trabajo máximo repetible: las unidades no confirmadas en vuelo, cuyo límite y duración se registran. No hay promesa de completar indexación en una cantidad universal de horas.

Memoria: conservar presupuestos actuales por defecto hasta instrumentar el total; 64 MiB de caché de embeddings y 384 MiB de snapshot no son un límite conjunto de RAM. Propuesta inicial para nuevas colas: presupuesto configurable de 64 MiB de payload preparado y un batch de guardado en vuelo; imágenes/audio pueden exigir bajar cantidad de unidades. Medir pico del árbol, modelos, buffers, heap y VRAM. Un equipo de 4 GB requiere perfil/cobertura y pruebas propios y sigue fuera de una compatibilidad prometida.

Informar al menos estas métricas por ventana activa: documentos y bytes completos/s, tokens/s, segundos audio/video cubiertos/s, inputs nuevos/reutilizados, llamadas al modelo, bytes leídos, tiempo por etapa y solapamiento, RAM/VRAM máxima, reintentos/errores, p50/p95 de consulta y energía cuando medible. La mejora aceptable reduce coste end-to-end o mejora calidad dentro del presupuesto; aumentar uso de CPU/GPU no basta.

### 15.4 Comprobaciones actuales y reproducción acotada

Las siguientes órdenes reproducen las suites de binarios ya ejecutadas en este corte. No reconstruyen Scout y por ello no certifican correspondencia fuente/binario. Ejecutarlas desde una carpeta de pruebas con permisos para temporales. Guardar salida y exit code; comprobar ambas cosas. Para validar fuentes nuevas, compilar una copia de trabajo autorizada con SDK .NET 10 y dependencias fijadas antes de repetir suites pertinentes.

```powershell
$scoutRoot = 'C:\Work\active\Scout\Scout-dev'
dotnet "$scoutRoot\tests\Scout.Hybrid.Checks\bin\Release\net10.0\Scout.Hybrid.Checks.dll"
dotnet "$scoutRoot\tests\Scout.Retrieval.Checks\bin\Release\net10.0\Scout.Retrieval.Checks.dll"
dotnet "$scoutRoot\tests\Scout.Pdf.Content.Checks\bin\Release\net10.0\Scout.Pdf.Content.Checks.dll"
```

Las suites de identidad/scheduler/multimodalidad descritas arriba son trabajo futuro. No existen resultados de esos diseños nuevos en esta revisión. No ejecutar benchmarks sobre bases vivas ni cerrar procesos del usuario como parte de esta guía sin coordinar la operación concreta.

## 16. Riesgos, decisiones pendientes y definición de terminado

| Riesgo o incertidumbre | Impacto | Mitigación/decisión |
|---|---|---|
| Versión declarada igual para múltiples candidatas | Diagnóstico de aplicación equivocada | Manifest de build/perfil y hashes visibles |
| Estado Git no accesible por comando | No se conoce diff limpio | Refijar estado en sesión con acceso y conservar hashes del snapshot |
| Respuestas previas del chat ausentes | No puede acreditarse TODO el texto original | Matriz de contexto recuperado y límite explícito |
| Perfil legacy incluye título | Rename puede exigir inferencia | Nuevo contrato F6; no falsear igualdad de inputs |
| Identidad nativa reutilizada/clonada | Enlaces a contenido incorrecto | Encarnación, revisión, volumen inscrito y hash fuerte |
| Hashing completo caro | Lecturas/energía y latencia | Presupuesto, prioridades y auditoría de riesgo |
| No existe snapshot de archivo estable | Mezcla de bytes bajo escritura | Detectar cambios, reintentar y no publicar vigente |
| GPU detectada sin soporte de modalidad | Fallo o rendimiento peor | Smoke test por perfil/modalidad y fallback visible |
| Nuevo perfil obliga backfill real | Horas de trabajo | Conservar baseline, generación paralela y reanudación |
| Parser multimedia vulnerable o bloqueado | Proceso colgado/consumo no acotado | Aislamiento, cuotas y timeout; versiones/licencias fijadas |
| Contenido personal en derivados y backups | Fuga o retención inesperada | ACL, ámbito, logs mínimos, GC y política explícita |
| Exacto deja de caber en RAM | p95 alto o presión de memoria | Streaming actual; ANN solo con benchmark y oráculo |
| Calidad inferida desde microbenchmarks | Promesa falsa de mejora | Qrels, cobertura equivalente y medición end-to-end |

La primera implementación está terminada cuando F0/F1/F2 cuentan con manifiesto de baseline, respaldo restaurable, migraciones aditivas verificadas, pruebas de identidad y observabilidad sin regresión de consultas. Las siguientes fases se cierran individualmente. La arquitectura completa solo se considera implantada al demostrar reanudación, identidad, seguridad y cobertura por modalidad; producir este documento no acredita que Scout ya tenga esas funciones.

El próximo paso recomendado es F0/F1 sobre el estado de trabajo real y después F2. No comenzar cambiando el modelo, sustituyendo SQLite, descargando otro runtime o reconstruyendo toda la biblioteca. La arquitectura propuesta permite aprender del progreso durante sesiones cortas, conservar cada unidad confirmada y decidir con evidencia qué optimización vale la pena.



## 17. Trazabilidad del snapshot local

Las huellas siguientes identifican los archivos leídos en este corte. No certifican un árbol Git limpio ni el origen exacto de binarios históricos. Compararlas antes de continuar; si difieren, repetir el diagnóstico afectado. No se incluyen cuerpos de documentos personales ni bases privadas.

| Archivo relativo a Scout-dev | Líneas | SHA-256 |
|---|---:|---|
| `src/Scout.App/Scout.App.csproj` | 1 | `2e9580aee447d8031ffc1b8629d7595b2388777e9ea5fbbb54da9c6a34839f72` |
| `src/Scout.Core/Scout.Core.csproj` | 1 | `f36c1d575a9d20af3934a0edea938abefc75682ee2f214e9cb1bccd78c0b9a98` |
| `src/Scout.Core/IndexStore.cs` | 316 | `4ab2a0e4f53ee9f40ca6407cab6b4466939be9cfd3c4db37545998f6070367d3` |
| `src/Scout.Core/ContentReader.cs` | 69 | `5d802db77e2c1d1fd15a00001f88cef3be8ebd70c483626b8c570f64d20284a1` |
| `src/Scout.Core/HybridSearch.cs` | 100 | `75d2e259c5e4aab7fe1f1fe7b4f7dc50641a658e88ed4ec6daf9c0ef9542a1cc` |
| `src/Scout.Core/SemanticStore.cs` | 273 | `fe0ea6f69ad7145cb5a6dd1fb8055d34267be604dbe19340b9dae4cd544303e0` |
| `src/Scout.Core/SemanticEmbeddingCache.cs` | 245 | `2d61eed86137bb0e39ba6fc2e6f653649dc9e7cde4e0aaf2481b15e867a70716` |
| `src/Scout.Core/SemanticDevicePolicy.cs` | 117 | `49f36baadbf65359025a5f18441d03135a1ffa3e8a4fcfc196bdc6bb825f21d2` |
| `src/Scout.App/MainWindow.xaml.cs` | 638 | `35a573d7fed10413c630fbc8fc6cff66a55b4da56c2bd5cacf9f55144210844e` |
| `src/Scout.App/StartupIndex.cs` | 58 | `98f84eeed752b53c656e700b7996d3ea65216c821276bf1fc8e526fa40bc83ab` |
| `src/Scout.App/EmbeddingBackend.cs` | 27 | `31146ae8eb1b54275c68be7067c9525c762077cceb22b714be1ba0ca90ed766b` |
| `src/Scout.App/LlamaEmbeddingBackend.cs` | 227 | `845424f019bd1dafc9c9c37ba96f992d34faf0b2d7b0c95c6996493c518e4949` |
| `src/Scout.App/LlamaPinnedRuntime.cs` | 99 | `11226def2add5a609d91a86521ae035eab36a7afeafb56fc0bf33f8a28d59977` |
| `src/Scout.App/SemanticEngineSession.cs` | 267 | `dbd5d8483b13589670fa21104b1e46389c071077675599121a359353717ba3af` |
| `src/Scout.App/SemanticSearch.cs` | 205 | `7543eb7d68bc0863f8bb5c41706de511b8b4d8b36ab1c7792af61158dd51be84` |
| `src/Scout.App/SemanticBatchEncoder.cs` | 40 | `45c9a4e532983c8666bb19fc5d88f8f7ed6a65b81c0e80b31a6862fb13381895` |
| `src/Scout.App/SemanticBatchPipeline.cs` | 104 | `b253d0bdfccf5a2cd0c97756f900f1c96fe767a3a38d624f643acbb758311664` |
| `src/Scout.App/SemanticPower.cs` | 27 | `ee56161fe6fbb4abbdeecad33ca9478159ee5dc1866a58ed5ecb73e027e5168f` |
| `semantic/model-lock.json` | 1 | `f39c01e18ab0f95528a121e6222f179d7d85d82aaaff7f8778d42250b416719f` |
| `semantic/embedding_worker.py` | 210 | `6620becd77355fe317d92eb6c0010487a598c2d566dfe77f194e962321bf6a6a` |
| `docs/VALIDACION_BUSQUEDA_LOCAL_16.md` | 53 | `8153085e83c9b68ed30c32442f64643dba19260e9289bd84f0b8d33b9ef40f72` |
| `docs/VALIDACION_OPTIMIZACION_LOCAL_15.md` | 55 | `90da24c39ae12a3749f47cbe9308c9a8794752cd8d4d1fd6ddc168e135305361` |
| `docs/VALIDACION_MOTOR_LOCAL_13.md` | 140 | `00d4ad8c9370b6fd61bc0aedf05a0997878e6701a7dd7d83a3101ee8cfdc5d9f` |
| `docs/EVALUADOR_REPRODUCIBLE.md` | 107 | `8ea4fe000bedc81d3d0f77a2931c8cb6eb1cb2002265d7e6043ed1148e33217c` |
| `tests/Scout.Hybrid.Checks/Program.cs` | 59 | `6b0b0abeb66857ff12a6583777456ade0d15210b801ef4ccdd8ac58ba7f8ed47` |
| `tests/Scout.Retrieval.Checks/Program.cs` | 175 | `fda2a1b05b1137990673867b5ef40d7937e1945e98677ff1f80310abc5404bc8` |
| `tests/Scout.Pdf.Content.Checks/Program.cs` | 100 | `2407d0e46b83187fadabc3cfd01e717e040c63391c239e93b3c77e2c0d745bd1` |

Los logs locales de esta revisión contienen 23/23 checks Hybrid, 37/37 Retrieval y seis PASS de PDF Content. Las tres ejecuciones devolvieron código de salida cero. Los registros históricos de validación se citan por ruta en el capítulo 2 y están identificados por sus huellas anteriores. No se repitieron los ensayos de inferencia histórica.

### 17.1 Guía de lectura de fuentes y procedencia

Las referencias web se consultaron el 18 de octubre de 2026 mediante investigación paralela y lectura de páginas/código originales. Los enlaces a ramas `main`/`master` son móviles y se deben fijar a commit para incorporar código. Las fuentes de fabricante acreditan su descripción publicada; las observaciones de ingeniería inversa acreditan formatos y versiones observados, no la implementación propietaria completa. No se ejecutaron Spotlight, Raycast ni DigUp ni se inspeccionaron sus índices privados.

La investigación se dividió en tres agentes (Apple/Raycast; DigUp/modelos/multimodal; recuperación/identidad/reanudación), con integración y auditoría local por el agente principal. Se revisaron nuevamente los puntos de contratos/modelos antes de producir los entregables. No hay limitación de disponibilidad de agentes en este corte. La limitación de versión es ausencia de estado Git remoto verificable y la diferencia entre instalado, candidata y fuentes de trabajo.

### 17.2 Uso de los entregables y compilación


`SCOUT_GUIA_CODEX.md` es autocontenido: no necesita consultar el LaTeX para conocer contratos, esquema o fases. El maestro `Scout_Arquitectura/main.tex` contiene el mismo cuerpo técnico y agrega el atlas vectorial. Bibliografía y diagramas están incrustados; no requiere imágenes externas, BibTeX, shell escape ni archivos de datos privados.

Compilar el maestro con pdfLaTeX dos veces para resolver índice y citas, desde su carpeta, usando `pdflatex -interaction=nonstopmode -halt-on-error main.tex`. Requiere una distribución LaTeX con TikZ, fuentes Latin Modern, babel español y los paquetes habituales declarados en el preámbulo. Cuando PGFPlots está disponible usa ese motor para el gráfico; de lo contrario el mismo fuente selecciona una alternativa TikZ con los mismos valores. La falta de patrones de separación silábica en español puede producir un aviso de la distribución; revisar desbordamientos y páginas tras compilar. El compilador integrado de Codex también permite comprobar el proyecto. Una compilación correcta no demuestra la implementación de la arquitectura en Scout.

### 17.3 Verificación de los entregables

El maestro se comprobó con el compilador integrado y se compiló localmente con pdfLaTeX en dos pasadas tras los ajustes de portabilidad. Se revisaron las páginas renderizadas y las seis figuras a mayor resolución; se corrigieron etiquetas superpuestas. El control final no encuentra cajas de texto desbordadas ni citas sin resolver. La guía y el maestro proceden del mismo cuerpo técnico; los ejemplos JSON se parsearon y el DDL de referencia se creó en una base SQLite en memoria. Esto valida sintaxis y presentación, no demuestra que el esquema propuesto ya esté integrado o probado con datos de producción. La distribución local avisa de falta de patrones españoles de separación silábica; no se modificó su configuración ni se instalaron paquetes.

| Control | Resultado y alcance |
|---|---|
| Compilación del maestro | Fuente autocontenido; dos pasadas locales satisfactorias; sin referencias pendientes |
| Diagramas | Seis figuras vectoriales; inspección visual y corrección de etiquetas; gráfico con alternativa TikZ |
| Bibliografía | 55 referencias identificadas y citadas en el cuerpo |
| Consistencia | Markdown y LaTeX generados desde el mismo cuerpo técnico |
| Ejemplos de contratos | JSON parseado y esquema SQL creado en memoria; no migración productiva |
| Pruebas de Scout ejecutadas | Hybrid 23/23; Retrieval 37/37; PDF Content seis PASS, usando binarios existentes |
| Snapshot local | 27 archivos clave con SHA-256; comprobación posterior sin cambios respecto al manifiesto |
| Protección de datos | Sin modificación de fuentes, preferencias, modelos o índices personales de Scout |
| Límites pendientes | Sin diff Git completo ni verificación de remoto; sin benchmark nuevo de inferencia o indexación integral |

El PDF de lectura es una comodidad adicional; el archivo fuente LaTeX y la guía Markdown son los dos entregables editables. Ninguna cifra histórica ni objetivo propuesto se ha reclasificado como resultado nuevo de esta revisión.

## 18. Bibliografía y código fuente

- [S01] Apple. Core Spotlight, documentación actual. [Fuente original](https://developer.apple.com/documentation/corespotlight). Consulta: 2026-10-18.

- [S02] Apple. About Spotlight Importers, guía archivada. [Fuente original](https://developer.apple.com/library/archive/documentation/Carbon/Conceptual/MDImporters/index.html). Consulta: 2026-10-18.

- [S03] Apple. CSImportExtension. [Fuente original](https://developer.apple.com/documentation/corespotlight/csimportextension). Consulta: 2026-10-18.

- [S04] Apple. Support semantic search with Core Spotlight. WWDC24, sesión 10131. [Fuente original](https://developer.apple.com/videos/play/wwdc2024/10131/). Consulta: 2026-10-18.

- [S05] Apple. CSSearchableIndex.beginBatch, estado de cliente. [Fuente original](https://developer.apple.com/documentation/corespotlight/cssearchableindex/beginbatch()). Consulta: 2026-10-18.

- [S06] Apple. FSEvents Programming Guide: Technology Overview, guía archivada. [Fuente original](https://developer.apple.com/library/archive/documentation/Darwin/Conceptual/FSEvents_ProgGuide/TechnologyOverview/TechnologyOverview.html). Consulta: 2026-10-18.

- [S07] Apple. Using the File System Events API, reconciliación y eventos perdidos. [Fuente original](https://developer.apple.com/library/archive/documentation/Darwin/Conceptual/FSEvents_ProgGuide/UsingtheFSEventsFramework/UsingtheFSEventsFramework.html). Consulta: 2026-10-18.

- [S08] Atwal, Scanlon y Le-Khac. Shining a light on Spotlight: Leveraging Apple's desktop search utility to recover deleted file metadata on macOS. 2019. DOI 10.1016/j.diin.2019.01.019. [Fuente original](https://arxiv.org/abs/1903.07053). Consulta: 2026-10-18.

- [S09] Yogesh Khatri. spotlight_parser, repositorio y código Python público; versión declarada 1.0.4, GPL-3.0. [Fuente original](https://github.com/ydkhatri/spotlight_parser). Consulta: 2026-10-18.

- [S10] Raycast. A Technical Deep Dive Into the New Raycast. 14 mayo 2026. [Fuente original](https://www.raycast.com/blog/a-technical-deep-dive-into-the-new-raycast). Consulta: 2026-10-18.

- [S11] Raycast Manual. File Search, nombres y Content Search. [Fuente original](https://manual.raycast.com/file-search). Consulta: 2026-10-18.

- [S12] Raycast. Windows 0.29: Faster File Scanner. 25 agosto 2025. [Fuente original](https://www.raycast.com/changelog/windows/0-29). Consulta: 2026-10-18.

- [S13] Raycast. Repositorio de extensiones públicas, no motor central. [Fuente original](https://github.com/raycast/extensions). Consulta: 2026-10-18.

- [S14] ARahim3. DigUp, repositorio y README; MIT, ramas móviles consultadas al corte. [Fuente original](https://github.com/ARahim3/DigUp). Consulta: 2026-10-18.

- [S15] DigUp. Package.swift, composición de módulos y dependencias. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/Package.swift). Consulta: 2026-10-18.

- [S16] Google. Presentación de EmbeddingGemma 2. 6 octubre 2026. [Fuente original](https://blog.google/innovation-and-ai/technology/developers-tools/embeddinggemma-2/). Consulta: 2026-10-18.

- [S17] Google. EmbeddingGemma 2 model card: arquitectura, capacidades y licencia. [Fuente original](https://ai.google.dev/gemma/docs/embeddinggemma/model_card_2?hl=en). Consulta: 2026-10-18.

- [S18] Google. EmbeddingGemma original, model card; generación distinta. [Fuente original](https://ai.google.dev/gemma/docs/embeddinggemma/model_card). Consulta: 2026-10-18.

- [S19] Google. google/embeddinggemma-2, ficha del editor e instrucciones de inferencia. [Fuente original](https://huggingface.co/google/embeddinggemma-2). Consulta: 2026-10-18.

- [S20] Google. Multimodal EmbeddingGemma with Sentence Transformers. [Fuente original](https://ai.google.dev/gemma/docs/embeddinggemma/multimodal-embeddinggemma-with-sentence-transformers). Consulta: 2026-10-18.

- [S21] Hugging Face Transformers. Implementación pública embedding_gemma2. [Fuente original](https://raw.githubusercontent.com/huggingface/transformers/main/src/transformers/models/embedding_gemma2/modeling_embedding_gemma2.py). Consulta: 2026-10-18.

- [S22] DigUp. scripts/build-llama.sh, runtime y configuración. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/scripts/build-llama.sh). Consulta: 2026-10-18.

- [S23] DigUp. LlamaEmbedder.swift, implementación y límites de aplicación. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/Sources/LlamaRuntime/LlamaEmbedder.swift). Consulta: 2026-10-18.

- [S24] DigUp. ModelFiles.swift, revisión y SHA-256 de artefactos. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/Sources/DigUpKit/ModelFiles.swift). Consulta: 2026-10-18.

- [S25] DigUp. ReferenceVectorTests.swift, fixtures y criterio de estabilidad. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/Tests/LlamaRuntimeTests/ReferenceVectorTests.swift). Consulta: 2026-10-18.

- [S26] DigUp. IndexStore.swift, esquema y persistencia. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/Sources/DigUpKit/IndexStore.swift). Consulta: 2026-10-18.

- [S27] DigUp. Indexer.swift, traslados y trabajo incremental. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/Sources/DigUpKit/Indexer.swift). Consulta: 2026-10-18.

- [S28] DigUp. Extractors.swift, extracción por formato. [Fuente original](https://raw.githubusercontent.com/ARahim3/DigUp/main/Sources/DigUpKit/Extractors.swift). Consulta: 2026-10-18.

- [S29] Google Search Central. In-depth guide to how Google Search works. [Fuente original](https://developers.google.com/search/docs/fundamentals/how-search-works). Consulta: 2026-10-18.

- [S30] Google Search Central. A guide to Google Search ranking systems. [Fuente original](https://developers.google.com/search/docs/appearance/ranking-systems-guide). Consulta: 2026-10-18.

- [S31] Cormack, Clarke y Büttcher. Reciprocal rank fusion outperforms condorcet and individual rank learning methods. SIGIR 2009, pp. 758–759. PDF del autor. [Fuente original](https://plg.uwaterloo.ca/~gvcormac/cormacksigir09-rrf.pdf). Consulta: 2026-10-18.

- [S32] SQLite. FTS5 Extension: BM25 y tablas de contenido externo. [Fuente original](https://www.sqlite.org/fts5.html). Consulta: 2026-10-18.

- [S33] Quickwit. Tantivy, biblioteca Rust de recuperación textual. [Fuente original](https://github.com/quickwit-oss/tantivy). Consulta: 2026-10-18.

- [S34] Meta. Faiss, búsqueda vectorial exacta y aproximada. [Fuente original](https://github.com/facebookresearch/faiss). Consulta: 2026-10-18.

- [S35] Microsoft. FILE_ID_INFO. [Fuente original](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_info). Consulta: 2026-10-18.

- [S36] Microsoft. BY_HANDLE_FILE_INFORMATION, identidad y reutilización. [Fuente original](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/ns-fileapi-by_handle_file_information). Consulta: 2026-10-18.

- [S37] Microsoft. Change journal operations. [Fuente original](https://learn.microsoft.com/en-us/windows/win32/fileio/change-journal-operations). Consulta: 2026-10-18.

- [S38] Microsoft. Using the Change Journal Identifier. [Fuente original](https://learn.microsoft.com/en-us/windows/win32/fileio/using-the-change-journal-identifier). Consulta: 2026-10-18.

- [S39] Microsoft. ReadDirectoryChangesW, límites y desbordamiento. [Fuente original](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-readdirectorychangesw). Consulta: 2026-10-18.

- [S40] Microsoft. windows-rs, bindings Rust oficiales. [Fuente original](https://github.com/microsoft/windows-rs). Consulta: 2026-10-18.

- [S41] Colin Finck. ntfs, implementación Rust de bajo nivel. [Fuente original](https://github.com/ColinFinck/ntfs). Consulta: 2026-10-18.

- [S42] BLAKE3 Team. BLAKE3, implementación y feature Rayon opcional. [Fuente original](https://github.com/BLAKE3-team/BLAKE3). Consulta: 2026-10-18.

- [S43] restic. Design: backups, deduplication and read/write ordering. [Fuente original](https://restic.readthedocs.io/en/stable/100_references.html). Consulta: 2026-10-18.

- [S44] Microsoft. PBT_APMSUSPEND, margen para atender suspensión. [Fuente original](https://learn.microsoft.com/en-us/windows/win32/power/pbt-apmsuspend). Consulta: 2026-10-18.

- [S45] Microsoft. PBT_APMRESUMEAUTOMATIC, reanudación automática. [Fuente original](https://learn.microsoft.com/en-us/windows/win32/power/pbt-apmresumeautomatic). Consulta: 2026-10-18.

- [S46] ggml-org. llama.cpp, código, backends y licencia. [Fuente original](https://github.com/ggml-org/llama.cpp). Consulta: 2026-10-18.

- [S47] ONNX Runtime. Execution Providers, soporte por grafo y proveedor. [Fuente original](https://onnxruntime.ai/docs/execution-providers/). Consulta: 2026-10-18.

- [S48] ONNX Runtime. DirectML Execution Provider, estado y restricciones. [Fuente original](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html). Consulta: 2026-10-18.

- [S49] ONNX Runtime. OpenVINO Execution Provider y Plugin EP. [Fuente original](https://onnxruntime.ai/docs/execution-providers/OpenVINO-ExecutionProvider.html). Consulta: 2026-10-18.

- [S50] pypdfium2-team. pypdfium2, render/texto y avisos de binarios. [Fuente original](https://github.com/pypdfium2-team/pypdfium2). Consulta: 2026-10-18.

- [S51] Tesseract OCR. Código y documentación de calidad. [Fuente original](https://github.com/tesseract-ocr/tesseract). Consulta: 2026-10-18.

- [S52] OpenAI. Whisper, código y modelos ASR locales. [Fuente original](https://github.com/openai/whisper). Consulta: 2026-10-18.

- [S53] ggml-org. whisper.cpp, ejecución local ASR. [Fuente original](https://github.com/ggml-org/whisper.cpp). Consulta: 2026-10-18.

- [S54] SYSTRAN. faster-whisper, CTranslate2 y cuantización. [Fuente original](https://github.com/SYSTRAN/faster-whisper). Consulta: 2026-10-18.

- [S55] FFmpeg. Legal, licencias y configuración de redistribución. [Fuente original](https://ffmpeg.org/legal.html). Consulta: 2026-10-18.

