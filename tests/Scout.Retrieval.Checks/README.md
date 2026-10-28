# Scout.Retrieval.Checks

Pruebas aisladas .NET 10, sin modelos/GPU/índice personal. Crean bases SQLite temporales y las eliminan al terminar.

```powershell
dotnet run --project tests/Scout.Retrieval.Checks -c Release
$env:DOTNET_EnableHWIntrinsic='0'
dotnet tests/Scout.Retrieval.Checks/bin/Release/net10.0/Scout.Retrieval.Checks.dll
Remove-Item Env:DOTNET_EnableHWIntrinsic
```

Cubre más de veinte ganadores no elegibles, conjunto vacío/no coincidente, perfil/raíz, orden por score/ruta/ordinal, reemplazo/reentrada de fragmentos, top20 comparado con agrupación escalar completa, cancelación y diferencias numéricas SIMD. `eligiblePaths` es un snapshot del llamador: para rutas Windows usar `StringComparer.OrdinalIgnoreCase` y no modificarlo durante la consulta. La transacción de lectura mantiene coherentes vectores y extractos. No garantiza que el disco externo permanezca inmóvil.

`SemanticMath.Dot` ensancha los componentes float a double antes de multiplicar y acumular; `DotScalar` conserva la referencia anterior. Cambia el orden de reducción, por lo que no se promete identidad bit a bit para toda entrada. Prueba 1800 pares normalizados, dimensiones con colas SIMD y ranking de 1500 vectores. El kernel escalar sigue disponible automáticamente sin aceleración hardware.

## Microbenchmark reproducible de aritmética

```powershell
$env:DOTNET_TieredCompilation='0'
dotnet tests/Scout.Retrieval.Checks/bin/Release/net10.0/Scout.Retrieval.Checks.dll --benchmark .evaluation/retrieval-015-dot-no-tiering.json
Remove-Item Env:DOTNET_TieredCompilation
```

Semilla 15017, dimensión 256, 50000/200000 productos escalares, siete pares de repeticiones alternando orden. Reutiliza un conjunto de 2048 vectores (2 MiB payload) para aislar cálculo sin cargar toda una biblioteca. Los números 50k/200k son operaciones, **no vectores distintos de una base real**. Incluye warmup y checksums. TieredCompilation desactivado evita mezclar escalones del JIT; los tiempos siguen sujetos a carga del equipo.

Medición 2026-10-17, .NET10.0.13 x64, SIMD ocho floats, 16 procesadores lógicos:

| Operaciones | Mediana escalar | Mediana SIMD | Cociente |
|---|---:|---:|---:|
| 50000 | 65.0791 ms | 15.0607 ms | 4.32× |
| 200000 | 256.5775 ms | 65.9994 ms | 3.89× |

Checksums iguales en ambas rutas. JSON conserva muestras individuales y configuración. Un ensayo previo con tiering por defecto quedó en `.evaluation/retrieval-015-dot-warm.json`; muestra dispersión de JIT/carga y no es la cifra de referencia.

Estos resultados justifican probar el kernel SIMD; no miden SQLite, topk, inferencia, lectura fría, energía ni latencia total de Scout. El código productivo sigue leyendo vectores por fila con buffers reutilizados y conserva como máximo veinte documentos candidatos. No añade una matriz residente ni un índice ANN, ni acelera la indexación del modelo.


## Entrega 16: snapshot exacto acotado

`SemanticStore.Search(..., eligiblePaths = null, limit = 100)` conserva la búsqueda
exhaustiva exacta por documento, filtros y desempates. La primera consulta carga
solo vectores y metadatos compactos; las siguientes usan ese snapshot si coincide
la identidad y revisión SQLite, perfil y dimensión. Los extractos ganadores se
leen de la misma transacción SQLite que valida la revisión.

- Presupuesto por store: 384 MiB predeterminados, configurable mediante
  `new SemanticStore(path, searchCacheBytes: ...)`; cero fuerza streaming.
  Se carga todo el perfil o se usa streaming, nunca un subconjunto aproximado.
- La estimación cobra vectores, ordinales/índices, objetos/strings de documentos,
  diccionario temporal de construcción, bloques y buffer, con margen conservador.
  Es un límite de memoria retenida/cobrada, no un límite del working set de CLR
  ni una promesa de devolución inmediata de páginas al sistema operativo.
- Una sola búsqueda/construcción por store. Cancelación se comprueba al esperar,
  leer, asignar cada bloque y puntuar; nunca se publica una construcción parcial.
- Metadatos aditivos `semantic_search_revision` y triggers sobre documentos y
  fragmentos invalidan commits propios y externos. Pending y caché de embeddings
  no invalidan, pues no cambian los vectores buscables. No cambia el modelo ni
  los vectores almacenados y no requiere reindexar.
- `ClearSearchCache()` libera la referencia retenida, esperando una búsqueda
  activa si existe. `SearchCacheState` expone construcciones, bytes cobrados y hits.
  En la aplicación conviene liberar en idle sin consulta activa.
- `IndexedDocument.ContentVersion=0` conserva la firma histórica; una reparación
  con versión no cero agrega `:extract:N`, evitando checkpoints de extracción vieja.

37/37 comprobaciones sintéticas aprobadas: oráculo escalar previo, top100,
equivalencia exacta de scores/extractos/orden con streaming, límites, invalidación
entre conexiones y SQL directo, borrados, pending, liberación y versiones.
No se abrieron bases de usuario ni se midieron GPU o latencia de la aplicación.
La aceleración aritmética de la sección anterior no mide este snapshot.
