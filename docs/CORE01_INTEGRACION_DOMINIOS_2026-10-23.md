# CORE01: integración de dominios contra el PDF

El objetivo vigente es integrar el alcance funcional de `Scout_plan.pdf` como base
de Scout. Se trabaja con multiagentes, se preservan modelos/perfiles/datos y la
instalación se aborda después. No se declara el 100 % por contar clases o pruebas.
La matriz `CORE01_MATRIZ_PDF.md` mantiene los requisitos y sus condiciones de cierre.

## Recorridos modificados

### Selección durable entre texto y medios — capítulos 3 y 4

La indexación prepara candidatos en el grafo y consulta al dispatcher antes de cada
unidad de ejecución. Desaparece la pasada obligatoria de todos los medios antes del
texto. El dispatcher selecciona; el procesador reclama sus etapas dentro de la
transacción que ya protege la publicación. La selección no introduce un segundo
lease ni una reserva exterior que bloquearía un presupuesto de una sola unidad.

El turno textual limita trabajo nuevo incluso al continuar un documento. PDF y
timeline conservan checkpoints por página e intervalo. Las prioridades corresponden
a la unidad que realmente se ejecuta; un nodo de observación barato no permite
adelantar implícitamente todo un documento con una prioridad artificialmente mayor.
La equidad entre texto y medios se persiste junto al orden de las continuaciones.

### Catálogo y mantenimiento — capítulos 3, 5 y 11

`CatalogCoordinator` posee dos buzones acotados: descubrimiento y metadatos. La
segunda vía permite incorporar eventos mientras un barrido está activo. Posee
también el polling USN, el reintento del proveedor y la continuación MFT. Sembrar
una raíz MFT conserva el conjunto de raíces autorizado al aplicar los metadatos.

Cada ámbito tiene generación y cancelación. Un cambio explícito de raíces o
exclusiones espera el fin físico del ámbito anterior antes de aplicar la nueva
política. El cierre espera las operaciones del catálogo antes de cerrar el diario.

`MaintenanceCoordinator` ejecuta captura del outbox → barrido → comprobación de
recibos → confirmación dentro del turno del catálogo. Un identificador persistido
de intento de barrido reemplaza la comparación por reloj. Solo un intento nuevo,
completo y sin errores confirma eventos de la generación capturada. Los eventos
posteriores permanecen pendientes. Una raíz offline, incompleta o cancelada no
autoriza esa confirmación.

El diario y el catálogo siguen siendo almacenes distintos. Si el catálogo confirma
y el proceso falla antes de confirmar el diario, se repite la reconciliación. Esta
frontera conserva el outbox; no se presenta como transacción distribuida atómica.

### Inferencia — capítulos 3, 9 y 11

`SemanticEngineSession` delega las solicitudes a `InferenceCoordinator`. Este posee
mensajes tipados, perfil verificado, copias de entradas, capacidad de cola, presupuesto
de payload en admisión, cancelación, salud y retiro del adaptador. Las solicitudes
entran una sola vez al supervisor; se conserva la prioridad interactiva y la exclusión
del runtime nativo. El cierre espera las solicitudes antes de liberar el adaptador.

Se validan vectores y perfiles tanto de texto como de medios. Un fallo local del
modelo no se interpreta automáticamente como cancelación del usuario ni detiene
sin motivo toda la pasada de archivos.

### Pruebas de contenido y confirmación — capítulos 4, 6 y 11

Antes se podía calcular un hash de hasta 2 GiB dentro del callback que guardaba un
checkpoint multimedia, reteniendo el bloqueo utilizado por la renovación del job.
Ahora la preparación recibe un token y se ejecuta fuera de ese bloqueo y fuera de
la transacción. La publicación recibe una prueba inmutable ligada a ruta, tamaño,
fecha y epoch, y confirma prueba, unidades y progreso en la misma transacción.

La ausencia de prueba no inventa identidad fuerte ni permite reutilización tras un
movimiento. Los consumidores directos de `PdfPageTextStore.Commit`,
`MultimodalStore.PublishPdfPage` y `PublishTimeline` que necesiten esa reutilización
deben preparar y pasar la prueba explícitamente; sus valores predeterminados no
abren el archivo durante el guardado. Las filas existentes siguen siendo compatibles.

## Evidencia y límites

La evidencia de este bloque se completará después de congelar las fuentes y ejecutar
el runner integrado. Las pruebas dirigidas durante el desarrollo no sustituyen ese
resultado. El runner conserva hash inicial/final y `CORE01Accepted=false`.

La compilación Windows desde Linux no ejecuta WPF, NTFS/USN ni el modelo. Siguen
pendientes los experimentos de relevancia/dimensiones con corpus y juicios humanos,
la medición del worker real, la revisión visual y la sesión de uso Windows del PDF.
Las fronteras de extracción/persistencia y su alcance se documentan al integrar sus
pruebas; ni el catálogo ni el dispatcher implican por sí solos que esos dominios
estén completos. La planificación global de todos los dominios, el mantenimiento
general de sidecars y el hash durable de medios extensos requieren cierre explícito
en la matriz.
