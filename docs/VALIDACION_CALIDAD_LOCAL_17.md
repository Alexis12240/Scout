# Validación local de calidad y latencia: local-17

Fecha: 18 de octubre de 2026, America/Cancun.

## Protocolo y alcance

`tests/Scout.Quality.Checks` incorpora una evaluación explícita sobre copias del backup completo `backups/2026-10-18_113536`. Comprueba SHA-256 contra el manifiesto antes de copiar y vuelve a comprobar los originales del backup al terminar. Los constructores de SQLite y sus migraciones se ejecutan exclusivamente sobre las copias en `.evaluation/quality-local17-host`; no se abren los índices cotidianos mediante constructores.

Se conservan motor nativo Q8, artefactos fijados, perfil, preferencia de dispositivo, raíces, exclusiones y alcance del backup. Las únicas entradas al modelo son las dos consultas autorizadas: «un error» y «contraseña de ignis». Cada consulta tiene una primera pasada y una repetición con su vector en memoria: dos embeddings en total, cero embeddings de documentos y cero reindexaciones.

Se utilizan las fuentes reales `SearchNames`, `SearchContent`, `SemanticStore.Search` y `HybridSearch.Fuse`, con `CurrentPaths`, comprobación de acceso/vigencia de candidatos competitivos y postfiltro igual que en `FindSemanticHits`. El tiempo de elegibilidad se muestra separado del recorrido vectorial. Se registran posiciones por fuente y fusión solamente para `Reporte_Practica_01_Mamdani.pdf` y `2da versión PDS II Unidad1.pdf`. La consulta de credenciales no tiene etiquetas de relevancia inventadas; no se registra ni revela ninguna contraseña.

## Evidencia y límites

El reporte local contiene cantidades, tiempos, perfil y posiciones conocidas; no serializa extractos, títulos arbitrarios ni rutas de documentos. Las bases copiadas contienen datos privados y quedan en almacenamiento local ignorado por Git. La finalización del protocolo no significa aprobación de relevancia.

La primera carga incluye comprobación de artefactos y arranque del modelo; la segunda consulta aprovecha ese modelo ya cargado. «Caliente» significa reutilización del vector de consulta y de los recursos que la aplicación conserve dentro de su presupuesto; no garantiza que el sistema operativo estuviera completamente frío en la primera pasada. No se miden debounce, espera semántica de la interfaz, renderizado, apertura de PDF ni interacción humana. Dos consultas y una repetición por consulta no permiten afirmar percentiles, rendimiento general ni calidad de todo el corpus.

El primer intento dentro del sandbox se canceló antes de abrir los constructores de las copias o producir resultados. La visibilidad de procesos aislada impedía comprobar el guard contra procesos del host. La ejecución autorizada fuera del sandbox conserva el mismo motor y protocolo; no se sustituyó el backend. La compilación emitió `NU1900` por la consulta de auditoría de vulnerabilidades de NuGet sin red; la compilación sí produjo el ejecutable.

## Resultado observado

El protocolo terminó con código 0, dos embeddings de consulta y cero de documentos. El proceso nativo propio terminó y las huellas del backup se conservaron. La carga del modelo con verificación de artefactos tardó 13,21 s, con `Auto` eligiendo NVIDIA GeForce RTX 3060 Laptop GPU y el mismo perfil Q8 de 256 dimensiones del índice respaldado.

Se observaron 39.653 archivos en el catálogo, 19.094 documentos/295.776 fragmentos semánticos y cero checkpoints pendientes. El filtro de firma/perfil admitió 18.902 documentos semánticos. Estas cifras describen la copia y no prueban cobertura o relevancia completa.

| Consulta y pasada | Nombres | Texto | Embedding | Elegibilidad | Vectores y filtros | Total |
|---|---:|---:|---:|---:|---:|---:|
| un error, primera | 0,108 s | 73,663 s | 0,116 s | 9,222 s | 28,358 s | 111,479 s |
| un error, caliente | 0,127 s | 2,573 s | reutilizado | 1,848 s | 6,360 s | 10,915 s |
| contraseña de ignis, primera | 0,177 s | 0,050 s | 0,047 s | 1,968 s | 6,543 s | 8,787 s |
| contraseña de ignis, caliente | 0,050 s | 0,010 s | reutilizado | 2,152 s | 6,071 s | 8,287 s |

El total no incluye los 13,21 s de carga inicial. La fusión consumió entre 1,8 y 8,3 ms. Se creó un snapshot residente de 323.609.732 bytes y se reutilizó tres veces. No se ejecutaron muestras adicionales.

Para «un error» hubo 5 candidatos de nombre, 100 de texto y 100 semánticos; la fusión devolvió 100. `Reporte_Practica_01_Mamdani.pdf` estuvo ausente de las listas acotadas en ambas pasadas. Sí aparece en el catálogo de contenido lexical, pero no en el conjunto semántico con firma/perfil vigente. Esto impide atribuir el fallo exclusivamente a los pesos de fusión. No se diagnosticó si falta indexación, cambió su firma o existe otra causa; no se reindexó.

**Limitación del segundo PDF:** el runner de esta pasada comparó el nombre `2da versión PDS II Unidad1.pdf`; la comprobación posterior de metadatos mediante SQLite de solo lectura confirmó `2da versión PDS II Unidad 1.pdf`. Las posiciones nulas del alias incorrecto no son una medición de ese documento. Se corrigió el literal del runner para futuras ejecuciones, pero no se repitieron embeddings. Su posición real queda sin medir en esta pasada.

Para la consulta de credenciales hubo 0 candidatos de nombre, 10 de texto y 100 semánticos, con 100 fusionados. No se inspeccionaron ni registraron los fragmentos sensibles para validar una respuesta; esos conteos y tiempos no acreditan relevancia.

El reporte saneado queda local en `.evaluation/quality-local17-host/quality-report.json`. El resultado demuestra funcionamiento del protocolo y reproducción de un problema de calidad/latencia; **no demuestra una mejora del ranking ni la resolución de la búsqueda del usuario**. La fase de texto de la primera consulta y los filtros de recuperación calientes requieren atención antes de afirmar una experiencia rápida. Se midió la etapa completa, sin atribuir todavía el coste exclusivamente a SQLite, ACL o lectura de disco.
