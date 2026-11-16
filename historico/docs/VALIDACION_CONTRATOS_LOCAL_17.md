# Contratos e inferencia concurrente: local-17

Fecha: 18 de octubre de 2026. Guía maestra: secciones 9 (igualdad exacta), 10.1 (contrato Embed) y 15 (pruebas reproducibles). Ámbito F3/F6, sin activación de un perfil nuevo.

## Comportamiento incorporado

`SemanticBatchEncoder.EncodeAsync`, que ya consume el recorrido productivo, coordina inferencia activa por tupla `(base de caché, perfil, dimensión, input preparado completo)`. La comparación del input es ordinal, no solo por hash. Varias instancias de `SemanticEmbeddingCache` sobre la misma ruta absoluta comparten ámbito; bases diferentes se aíslan. Windows normaliza mayúsculas de la ruta del ámbito. Alias físicos de una base (por ejemplo enlaces con rutas diferentes) pueden perder reutilización, pero no fusionan bibliotecas por su contenido.

Los inputs propios de una llamada se envían juntos al backend, en orden y con el límite existente de ocho inputs. Un consumidor concurrente espera los inputs ya reclamados y solamente infiere sus faltantes. Se conserva orden y cantidad de salida, y se clonan los vectores para que un consumidor o posición no pueda mutar la salida de otro. `EncodedInputs` cuenta los inputs nuevos de esa llamada; `DuplicateHits` incluye reutilización concurrente además de duplicados internos.

Cancelar un consumidor retira su interés. Mientras quede otro consumidor del lote, su token no cancela al backend. Cuando se retira el último, se cancelan cooperativamente las operaciones del lote y se liberan las claves para reintento. Fallos del backend llegan a todos los interesados y liberan las claves. Se observa el fallo interno aunque ya no queden interesados.

La caché SQLite conserva sus verificaciones existentes de bytes exactos y checksum; este cambio no agrega escrituras de inferencia ni un segundo escritor. La publicación sigue perteneciendo al checkpoint existente. No cambia el modelo, la preparación legacy, sus IDs de perfil ni el índice.

## Contrato aditivo e implementación experimental

`EmbeddingContractDescriptor` define `scout.embedding.v1`, con identidad SHA-256 sobre un array JSON ordenado de campos explícitos: modelo, revisión, pesos, tokenizer/processor, templates document/query, modalidad, pooling, dimensión, normalización, política numérica, cobertura, runtime y codificación vectorial. Los hashes de pesos y runtime deben ser SHA-256 completos. Metadatos incompletos se rechazan; no se rellenan perfiles legacy con supuestos. No modifica los perfiles legacy existentes.

`ContentEmbeddingExperiment` ofrece únicamente un constructor de contrato/input optativo, con título constante y política `scout.content.v1`. Su ID difiere del baseline. No hay selector productivo, indexación, migración, backfill ni cambio de configuración que lo active. Su calidad de recuperación no ha sido evaluada: no se promete cero inferencias para renombrados del perfil legacy.

## Verificación ejecutada

Comando desde `Scout-dev`:

```powershell
dotnet run --project tests/Scout.Batch.Checks -c Release --no-restore
```

Resultado: **exit code 0; 27 comprobaciones PASS**. Pruebas recompiladas con backends sintéticos, SQLite aislado en `.evaluation/batch-checks-<GUID>`, sin modelos grandes ni corpus personal.

Cobertura: las once comprobaciones anteriores de caché/checkpoint; dos consumidores con lotes solapados y wrappers distintos; conservación de lote y orden; cancelación del propietario y del consumidor secundario; cancelación de todos; reintentos tras cancelación/fallo; propagación de fallos a ambos consumidores; aislamiento por perfil, dimensión, base y texto exacto; independencia de arrays; ausencia de nuevas escrituras; identidad determinista; invalidación por cada campo del contrato; metadatos y hashes inválidos; experimento inactivo con perfil distinto.

El comando emite NU1900 porque la consulta de vulnerabilidades de NuGet no estuvo disponible. No se interpreta como auditoría de dependencias aprobada.

## Límites explícitos

- La coordinación vive dentro del proceso. No es un claim SQLite durable, una exclusión entre procesos ni una garantía exactly-once tras crash.
- Si la inferencia termina antes de que el checkpoint escriba la caché, una petición posterior puede repetir el cómputo. Ese intervalo conserva al escritor único y no se oculta como garantía durable.
- Se requiere un backend que atienda su token de cancelación. Ningún wrapper de Task puede detener por la fuerza un backend que ignore el token; su finalización real depende del supervisor/backend existente. Las pruebas sí verifican detención del backend cooperativo.
- Si un lote contiene varios inputs, basta un interesado en cualquiera de ellos para mantener el lote completo. No se fragmenta una petición ya enviada al modelo.
- El perfil completo nuevo es aditivo y no describe retroactivamente contratos legacy incompletos. No demuestra compatibilidad entre FP32 y Q8, entre runtimes o entre modalidades.
- No se midió rendimiento sobre corpus real, GPU, consumo energético ni relevancia humana. Estas comprobaciones prueban coordinación y contratos, no recuperación semántica multimodal ni aceptación de calidad de F6.
