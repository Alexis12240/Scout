# Lotes de GPU entre documentos (diseño, 22-nov-2026)

Estado: **implementado y verificado en suites portables** (28-nov-2026; pendiente medición final de docs/min en GPU real). Ver [`EmbeddingCoalescer.cs`](../src/Scout.Core/Semantica/EmbeddingCoalescer.cs), [`WorkPassCoordinator.cs`](../src/Scout.Core/Trabajo/WorkPassCoordinator.cs) y [`SemanticSearch.cs`](../src/Scout.App/Semantica/SemanticSearch.cs).

## Problema medido

- `SemanticDocumentProcessor.ProcessCoreAsync` solo agrupa fragmentos **del mismo
  documento** (`SemanticResourceBudget.MaxBatchInputs` = 16).
- En el perfil real hay 15.916 documentos pendientes del perfil `v2`; la mayoría tiene
  1–3 fragmentos de 1.600 caracteres. Cada `llama_decode` lleva 1–3 secuencias de un
  máximo de 16: la GPU trabaja con lotes de 6–19 % de su capacidad y cada documento paga
  la latencia completa de IPC + decode.
- El worker nativo (`NativeLlamaApi`) **ya** decodifica varias secuencias por lote y lee
  un vector por secuencia con `llama_get_embeddings_seq`. No hace falta tocar el motor,
  ni `llama-server`, ni crear procesos.

## Restricciones que el diseño conserva

1. Cada documento conserva su propio lease del grafo (`text/embedding`), su sesión de
   `SemanticJobStore`, su checkpoint por fragmento y su comprobación de revisión
   (`source.IsCurrent`) antes de cada lote y al confirmar.
2. Un fallo, cambio de revisión o cancelación de un documento no invalida los vectores
   de los otros documentos del mismo lote.
3. El turno de inferencia (`CrossDomainDispatcher`, `inference==0`) sigue siendo único: el
   lote compartido se ejecuta dentro de **un** turno de inferencia.
4. Sin cambio de modelo, dimensiones ni perfil: el texto de entrada de cada fragmento
   sigue siendo `"title: … | text: …"` y el resultado es bit a bit el mismo vector (el
   pooling es por secuencia; EmbeddingGemma no es causal, `n_ubatch = n_batch`).

## Diseño: productor-consumidor dentro de la pasada

```
WorkPassCoordinator (una pasada, un turno de inferencia)
 ├─ selecciona hasta K unidades de texto (K = 4..8, acotado por memoria del presupuesto)
 ├─ para cada unidad: TextUnitExecutor → SemanticDocumentProcessor.ProcessAsync
 │     (claims, verificación, extracción del cuerpo: igual que hoy, en paralelo acotado)
 │     host.Encode(texts) ──► EmbeddingCoalescer.SubmitAsync(texts) ──┐
 └─ EmbeddingCoalescer (un consumidor)                                 │
        junta peticiones pendientes hasta 16 entradas o hasta que      │
        todos los productores activos esperan (sin temporizador fijo)  ◄┘
        → session.Embed(lote mixto) → reparte vectores por petición
```

- **EmbeddingCoalescer** (Scout.Core, nuevo): canal acotado de peticiones
  `(string[] texts, TaskCompletionSource<float[][]>)`. Un único consumidor vacía el canal
  y forma un lote de ≤ 16 entradas sin partir una petición (si la siguiente no cabe, va
  al lote siguiente). Dispara el lote cuando está lleno **o** cuando el número de
  productores que esperan iguala el de productores activos (patrón de batching continuo
  de llama.cpp `server`: el lote se forma con lo que está listo en cada iteración, sin
  esperar a llenar). Un productor que se cancela retira su petición si aún no salió.
- **Caché de embeddings y duplicados**: `SemanticBatchEncoder.EncodeAsync` ya resuelve la
  caché y los duplicados antes de llamar al motor; el coalescer recibe solo los textos
  ausentes, así que no cambia la semántica de la caché.
- **WorkPassCoordinator**: hoy ejecuta una unidad por vez (`running`, “Host adapters must
  drain physical execution before returning”). Cambio: una ventana de K unidades en
  vuelo **solo para la ruta Text** cuando la política de recursos permite lotes
  (`SemanticResourceBudget.TextBatchSize(policy) > 1`, es decir, equipo libre). Con
  usuario activo o modo económico K = 1 y el comportamiento es el actual.
- **Rotación y equidad**: cada unidad terminada se contabiliza como hoy (`Defer`,
  `Yield`, `RecordDispatchRoute`). La rotación texto/multimedia (corregida en
  `f35bfb5`) cuenta unidades, no lotes.
- **Memoria**: la reserva por unidad (`payloadBytes`) ya existe; la ventana K se limita a
  lo que cabe en `WorkBudget.MemoryBytes` con las reservas activas.

## Riesgos y mitigaciones

| Riesgo | Mitigación |
| --- | --- |
| Una unidad lenta en verificación retiene el lote | El disparo por “todos los activos esperan” no espera a unidades que aún leen; esas entran en el lote siguiente. |
| Pérdida de equidad con multimedia | Multimedia sigue con K = 1; la ventana texto se cierra al ceder el turno de inferencia. |
| Errores cruzados | Un error de `session.Embed` falla todas las peticiones del lote; cada documento lo trata como hoy (reintento con su checkpoint). Ningún vector se publica sin la comprobación de revisión de su documento. |
| Cancelación por entrada del usuario | `ShouldYield`/`Wait` siguen por documento; el coalescer no inicia un lote nuevo tras la cancelación del token de la pasada. |

## Comprobaciones previstas (antes de activar)

1. Equivalencia: los vectores de un lote mixto son iguales (tolerancia 1e-6) a los de
   lotes por documento para un corpus fijo (necesita el worker nativo: aceptación
   Windows con GPU, no portable).
2. Portable: un `IEmbeddingEngine` falso registra el tamaño de cada lote; con 32
   documentos de 1–3 fragmentos y K = 8, el tamaño medio de lote ≥ 12 y ninguna petición
   se parte.
3. Fallo de un documento a mitad de lote: los demás publican y el fallido reintenta
   desde su checkpoint.
4. Medida: documentos/min y fragmentos por `llama_decode` en el diagnóstico, antes y
   después, con el índice `v2` real.

## Por qué no se implementó en esta sesión

El orden pedido priorizaba desbloquear `v2` (bloque 1) y las regresiones de rendimiento
encontradas por el camino (bucle de PDF grandes, plan de la cola de prioridad, informe
de trabajos). Activar una ventana concurrente en `WorkPassCoordinator` exige la prueba de
equivalencia con GPU real (punto 1), que no se puede acreditar en la compilación portable.
