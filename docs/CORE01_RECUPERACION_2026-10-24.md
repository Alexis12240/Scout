# Recuperación de materializaciones y recibos — 24 de octubre de 2026

Requisitos PDF: capítulos 3 (Maintenance/Persistence), 4 (leases, checkpoints,
recuperación) y 11 (propiedad de estado y pruebas reproducibles).

WorkRecoveryCoordinator inspecciona hasta 128 bindings de un perfil por llamada;
el cursor se guarda en SQLite después de cada inspección/recuperación terminada.
Un reinicio continúa el recorrido. Un fallo antes de guardar cursor repite la
unidad; un barrido completo vuelve al inicio para detectar pérdidas posteriores.
No se borran bindings, índices o preferencias. Cada perfil tiene su propio cursor.
Las fuentes que se añadan antes del cursor se revisan en el siguiente barrido.

La inspección del almacén ocurre fuera de las transacciones del grafo. Si existen
los derivados, el grafo recupera sus recibos bajo claims de etapa y comprueba la
fuente vigente al confirmar. Si falta la materialización, reabre solamente esa
etapa y sus dependientes terminados, manteniendo el trabajo previo. No reserva
un permiso exterior que bloquearía la reclamación real con presupuesto uno.

Se corrigió además InvalidateMaterialization: ahora comprueba dentro de la misma
transacción si existe un lease vivo entre la etapa y sus dependientes. En ese caso
conserva nodos y outbox. Esto evita retirar confirmaciones bajo un publicador vivo.

Conexión productiva: SemanticDocumentProcessor.ReconcilePublished usa el barrido
acotado, verifica revisión, perfil y digest del cuerpo antes de recuperar o reabrir.
DerivedWorkSession.ReconcilePublished usa el mismo protocolo para recibos multimedia
que el llamador acaba de comprobar en su sidecar. El recorrido de medios aún se
selecciona desde su preparación de catálogo; no se presenta como barrido universal.

Scout.Recovery.Checks prueba recuperación tras commit, reapertura del grafo/cursor,
pérdida de materialización, conservación de observe, propietario vivo, reconciliación
idempotente, fuente obsoleta, cancelación, límite del lote y repetición tras fallo.
El runner integrado incorpora esta suite y conserva hashes de inicio y final.
La indexación solicita otra pasada automática si el lote no terminó el barrido,
respetando pausa y preferencias existentes. Evidencia final:
`/workspace/scout-recovery-confirmed-validation/report.json`.

Pendiente para cierre del PDF: selección global de todos los dominios, supervisión
de los trabajos de mantenimiento como parte del DAG común, renovación independiente
de leases textuales durante llamadas largas del modelo, cobertura completa de
sidecars y pruebas Windows/modelo/corpus. El bloque no cambia perfiles ni instala.
