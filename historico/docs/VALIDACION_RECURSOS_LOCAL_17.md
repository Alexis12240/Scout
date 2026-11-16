# Recursos y relojes durables — local-17

Fecha: 2026-10-18. Guía 11.3/11.4. Integración textual, sin ejecutar modelos ni abrir bases personales.

## Contabilidad por sesión

`SemanticSessionClock` utiliza `TimeProvider.GetTimestamp/GetElapsedTime` para intervalos de trabajo, pausa de admisión y espera por consultas. El calendario procede de UTC. Los intervalos son exclusivos y las métricas existentes de lectura, carga, inferencia y guardado conservan su carácter solapado: no se suman para fabricar tiempo total.

La sesión persiste como JSON versionado por la estructura de snapshot en la tabla aditiva `semantic_session` de `semantic-jobs.sqlite`. Guarda inicio, última observación, estado, calendario, activo observado, pausa, suspensión, espera de consulta/cola, intervalo sin observar, anomalías de reloj y máximos de payloads. Un timer de cinco segundos persiste acumulados aun mientras el modelo está ocupado; también se guarda en cada transición y al cerrar. Repetir el mismo estado en la espera de 150 ms no genera escrituras. No contiene consultas, texto, nombres ni rutas de documentos.

Al recibir suspensión se cierra el intervalo anterior. La duración suspendida usa diferencia UTC al volver, porque el reloj monotónico puede excluir el sueño. Un reloj civil que retrocede no resta trabajo ni produce duraciones negativas. Se cuentan discrepancias significativas de reloj fuera de la suspensión; el calendario no disminuye. Un hueco de muestreo mayor de treinta segundos, sin una suspensión declarada, se clasifica como **sin observar**; no se atribuye automáticamente a actividad.

Al iniciar otra pasada bajo el coordinador exclusivo, las sesiones sin cierre se marcan `Interrupted`; el hueco desde la última observación se conserva en calendario y se añade a **sin observar**. Ese intervalo puede corresponder a cierre, apagado, hibernación o tiempo antes de volver a indexar: el sistema no inventa cuál ocurrió. Los contadores activos ya confirmados permanecen intactos. Una sesión nueva recibe identidad propia.

`SemanticDetails` muestra las medidas de la sesión actual o la última cerrada. `SemanticJobStore.Sessions()` permite consultar los últimos cien snapshots durables. El conteo de espera aquí es tiempo en que esta pasada cede a una consulta; no es la suma de espera individual de todos los documentos pendientes. La pausa mide la política de admisión: no certifica que un kernel ya enviado se haya detenido instantáneamente. Activo observado es tiempo de la pasada admitiendo trabajo, no utilización CPU/GPU ni consumo energético.

## Presupuestos incorporados

| Payload o cola | Límite aplicado | Comportamiento |
|---|---:|---|
| Cuerpo actual | 500000 unidades UTF-16 / 1000000 bytes | Rechaza cuerpos mayores sin truncar ni cambiar perfil |
| Cuerpo actual + una lectura adelantada | 2000000 bytes estimados conservadoramente | No crea el adelanto cuando no cabe |
| Entrada preparada de lote | 65536 bytes UTF-16 por defecto | Reduce el número de inputs; si uno solo no cabe, rechaza intacto |
| Inputs por lote | 1 a 8 | Mantiene modo económico y máximo existentes |
| Vectores por lote | Hasta 8192 bytes, 8 × 256 × float32 | No reduce dimensión ni cambia normalización |
| Guardados concurrentes del pipeline | 1 | Conserva el pipeline existente |

`SCOUT_SEMANTIC_BATCH_BYTES` configura el presupuesto preparado entre 8192 y 1048576 bytes. Un valor inválido detiene la preparación con mensaje explícito; no restaura silenciosamente otro valor. La selección de lote mide exactamente `title: ... | text: ...` en UTF-16 antes del encoder, incluyendo títulos. Reutilización local y lotes nuevos aplican el mismo presupuesto. El diagnóstico presenta máximos observados de cuerpo, lote preparado y vectores por lote.

SQLite `length(body)` cuenta puntos de código, por lo que una longitud puede ocupar el doble de unidades UTF-16. La admisión de lectura adelantada usa cuatro bytes por punto de código como cota conservadora. El cuerpo real se vuelve a comprobar al recibirlo. `DocumentBodySnapshot` sigue materializando una cadena completa antes de esa comprobación: el límite de admisión no garantiza impedir una asignación inicial sobredimensionada en bases heredadas o anómalas.

Estos límites se refieren a payloads propiedad de Scout; no son un techo de RAM/VRAM del proceso, caches, listas de fragmentos, arrays ya reutilizados, serialización HTTP o modelo. No hay medición nueva de energía ni autotuning nuevo. Se conserva el preflight exacto de tokens del backend nativo y sus límites de contexto/batch; una estimación por caracteres no sustituye al tokenizador. No se fuerza concurrencia CPU+iGPU+dGPU, no se descargan motores ni se cambian perfiles.

## Validación ejecutada

- `dotnet run --project tests/Scout.Scheduling.Checks -c Release -p:NuGetAudit=false`: **26 PASS**. Fixtures de `TimeProvider`, sin esperas físicas: activo, pausa, cola, sueño con monotónico detenido, salto UTC negativo, hueco no observado, cierre, máximos de bytes, persistencia/reinicio y presupuestos con Unicode suplementario.
- `dotnet run --project tests/Scout.Jobs.Checks -c Release --no-restore -p:NuGetAudit=false`: **27 PASS**. Añade aislamiento de la nueva revisión fuerte `RevisionEpoch` a la clave de trabajo, además de las pruebas de cola anteriores.
- `dotnet build src/Scout.App/Scout.App.csproj -c Release --no-restore -p:NuGetAudit=false`: **0 errores, 0 advertencias**.

Las bases utilizadas son fixtures temporales que se eliminan al finalizar. No se suspendió físicamente Windows, no se midió inferencia/energía real y no se activó ejecución al arranque.

## Límites pendientes

La cola continúa siendo textual con una pasada por invocación. Faltan budgets por modalidad/etapa sobre asignaciones reales de workers, tokens exactos expuestos para el backend Python, contabilidad energética y planificación por prioridades, retención del historial de sesiones y métricas de espera por unidad. Un crash puede perder hasta la última observación de cinco segundos; una pérdida de energía o almacenamiento lento puede ampliar esa ventana. El hueco se marca sin observar al volver. La clasificación de pausa no equivale a instrumentación interna de kernels.

Propuesta para la siguiente problemática, sin implementarla aquí: un claim de input exacto por `(security_scope, profile/space, prepared_input_hash)` debe volver a consultar la caché tras adquirir token, renovar/fencear el claim y publicar caché durable antes de despertar consumidores. Hay que conservar la igualdad exacta y el perfil, y probar dos consumidores con una sola llamada sin fallos; tras crash entre cómputo y publicación puede repetirse la inferencia. El claim y la cancelación de un consumidor no deben cancelar el trabajo requerido por otros.
