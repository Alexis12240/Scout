# Reanudación del 24 de octubre de 2026

La instrucción vigente es continuar únicamente con el agente principal. El PDF
sigue siendo la arquitectura objetivo; la instalación permanece pospuesta.

Se encontró una interrupción concreta: ExtractionCoordinator y PersistenceCoordinator
referenciaban OpenExtractionSource y PublishExtractionAsync inexistentes. Por eso
las fuentes del final de la sesión anterior no compilaban. Se completaron esas
fronteras en IndexStore.Extraction.cs y se conectaron al barrido real IndexAsync.

La revisión capturada incluye identidad del catálogo, revisión, epoch, tamaño,
fecha y versión del cuerpo. El lector mantiene un handle estable hasta terminar
la confirmación. Persistence comprueba que la revisión sigue vigente y confirma
cuerpo, FTS (por triggers existentes) y manifiesto juntos. Un cambio de epoch o
identidad retira la autoridad de la extracción anterior. La reparación sin texto
conserva el cuerpo histórico y registra su intento, como antes.

El barrido cede su admisión de Discovery antes de esperar al extractor y vuelve a
adquirirla después. Esto permite trabajar con presupuesto de fondo de una unidad,
sin adquirir dos permisos anidados. Hay un coordinador de extracción por barrido,
con cola acotada y cierre físico; no uno por archivo. El gobernador reserva payload
y la E/S continúa regulada. No se ejecuta el parser dentro de la transacción SQLite.

La suite Extraction añade comprobaciones del recorrido real, liberación del payload,
rechazo de una revisión cuyo epoch avanzó y captura de la configuración del lector.
La evidencia conjunta está en /workspace/scout-resume-final-validation/report.json.

Esto completa la conexión que había quedado interrumpida, no la aceptación integral
del PDF. Extraction/Persistence cubren aquí cuerpo/FTS/manifiesto; los sidecars
semánticos y multimedia conservan sus contratos anteriores. Siguen pendientes la
planificación global de todos los dominios, mantenimiento general de sidecars,
hash durable de medios extensos, mediciones con modelo/corpus y aceptación Windows.
