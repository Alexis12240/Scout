# Trabajos semánticos durables — local-17

Fecha: 2026-10-18. Alcance: guía 10 y 11 / fase F4, primera integración textual.

## Implementación incorporada

- `SemanticJobStore` crea una base separada `semantic-jobs.sqlite` al iniciar una indexación semántica. No migra ni borra cuerpos, vectores, cachés o perfiles existentes.
- La unidad de trabajo es un documento con revisión esperada y perfil verificado. La clave SHA-256 incluye etapa `embed-text-v1`, ruta, revisión y perfil. Inputs idénticos dentro del trabajo siguen reutilizando el encoder/caché exacta actual; esto no constituye un servicio global de claims multimodales.
- Exclusión mediante un handle de archivo `FileShare.None`, adquirido antes de abrir la cola y retenido durante toda la pasada. Un segundo coordinador falla sin tocar el plan. La terminación del proceso libera el handle; un cambio de owner por sí solo no recupera leases vivos.
- Estados persistidos `pending`, `running`, `retry_wait`, `committed`, `superseded`; cada claim tiene owner y token nuevos, vencimiento de diez minutos y contador de intentos. Un heartbeat cada treinta segundos renueva solo un lease vigente. Las unidades abandonadas pueden reclamarse tras vencimiento. Retry soporta demora persistida.
- `IndexSemantic` encola el plan real antes de inferir, reclama cada documento y cerca los guardados `SavePending` y `Put` por token, owner, vencimiento y revisión. Una primera pasada de treinta fragmentos deja el documento en retry, conservando su checkpoint para la continuación.
- Los vectores se guardan primero y el estado de la cola después. El commit entre las dos bases no es ACID: una interrupción en esa ventana permite repetir el `Put` idempotente existente, con un solo documento observable. No se promete inferencia exactamente una vez tras un crash.
- La pausa de usuario persiste como política de admisión y se respeta al abrir una pasada nueva. `PowerModeChanged` impide admitir nuevos lotes durante suspensión; no espera indefinidamente al modelo ni bloquea la hibernación. Al volver se verifica el lease y se conserva la validación de revisión. Un lease vencido se rechaza, conserva trabajo confirmado y requiere nueva pasada.
- `SemanticDetails` presenta el resumen persistido por estado y los fragmentos confirmados. Los tiempos existentes siguen siendo métricas por etapa solapada, sin convertir su suma en wall time.

## Validación ejecutada

`dotnet run --project tests/Scout.Jobs.Checks -c Release --no-restore -p:NuGetAudit=false`: **26 comprobaciones PASS** compiladas desde las fuentes actuales. Usa exclusivamente bases temporales y elimina las fixtures al terminar.

Incluye dedupe, separación de perfil/revisión, exclusión de coordinador, pausa persistida, lease vivo, reabrir con owner distinto sin recuperar antes de vencimiento, recuperación tras expiración, fencing de token antiguo, rechazo de revisión obsoleta antes de efectos, backoff, no sobrescribir committed al cerrar sesión, rechazo de segundo commit, repetición de `SemanticStore.Put` real tras fallo inyectado entre vector y cola, y salto temporal equivalente a una suspensión larga. Un proceso hijo termina con `Environment.Exit(73)` sin Dispose; el padre verifica checkpoint durable y recuperación del handle/lease vencido.

La simulación de reloj y terminación abrupta valida el protocolo. No se suspendió ni hibernó físicamente Windows ni se ejecutó una inferencia real para esta verificación. No se abrió ninguna base personal ni se descargó motor alguno.

## Pendientes explícitos

- Reanudación tras relanzar Scout: el trabajo confirmado y la pausa son durables, pero iniciar la siguiente pasada sigue usando **Indexar por significado**. No existe todavía una política de arranque automático persistida. Tras crash, la espera conservadora de vencimiento puede aplazar unidades hasta diez minutos.
- El plan pendiente se reconcilia contra los documentos vigentes al iniciar la pasada; las unidades históricas de revisiones/perfiles anteriores no se ejecutan arbitrariamente. Falta retención/limpieza acotada de historial y una vista dedicada de trabajos.
- Falta outbox transaccional común a todos los artefactos, scheduler multimodal por etapa, prioridades y presupuestos heterogéneos, claims globales de input entre consumidores concurrentes, bloqueo clasificado por volumen/formato/permisos y retries automáticos temporizados entre pasadas.
- Falta persistir tiempos activos despiertos, pausas, esperas y calendario por sesión; no hay ETA multimodal nueva. El protocolo de suspend/resume no recrea explícitamente un contexto GPU perdido: el backend existente falla o recupera según su comportamiento actual.
- Las guardas actuales usan el snapshot de `IndexStore` y las firmas actuales; no sustituyen la futura identidad fuerte del archivo. La carrera entre el último chequeo de revisión y cambios externos sigue limitada por la exclusión del buscador de firmas obsoletas.

Esta entrega es una cola durable textual usada en producción por el camino de indexación; F4 integral permanece parcial.
