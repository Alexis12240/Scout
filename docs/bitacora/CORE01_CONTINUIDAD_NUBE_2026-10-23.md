# CORE01: continuidad desde la entrega del 23 de octubre

## Base y objetivo

Base recibida: `Scout_CORE01_Entrega_2026-10-23.zip`, commit declarado
`9dccd3ab474cd840e1fc301725011f5868c69876`. Se verificaron las 759 entradas del
manifiesto antes de editar: ninguna discrepancia. El PDF `Scout_plan.pdf` tiene
19 páginas físicas. Se conserva el original y no se reescriben sus criterios.

El objetivo sigue siendo el conjunto de CORE01. El 60% de los documentos anteriores
es una estimación histórica; esta revisión no calcula un porcentaje nuevo. Una
compilación ni una suite aislada acreditan por sí solas el 100%.

## Cambios de esta continuación

Se implementó el descubrimiento de un paquete propio de dependencias, con rutas
relativas a sus manifiestos, compatibilidad con rutas explícitas anteriores y
rechazo de paquetes incompletos. Se extrajeron los contratos de herramientas PDF y
multimedia de MainWindow para probar su resolución sin WPF. Se añadió un contrato
versionado de artefactos, una herramienta de preparación y un runner reproducible.
Detalle y comandos: [dependencias trasladables](../CORE01_RUNTIME_PORTABLE.md).

La nueva preparación se prueba con artefactos sintéticos. Todavía no se ha generado
un paquete completo con los binarios/modelos reales. Los ejecutables de la entrega
original no se sustituyeron, no se generó otro instalador y no se modificó GitHub.
No se editaron ni se crearon índices de la biblioteca personal.

## Estado contrastado de las catorce áreas

Esta tabla conserva abiertas las brechas del plan de cierre; no confunde código
existente con aceptación nueva. Las referencias de implementación previas siguen
en `CORE01_PLAN_CIERRE.md` y los informes del 20/21 de octubre.

| Área del plan | Evidencia de esta sesión y pendiente de cierre |
|---|---|
| 1. Principios | La búsqueda híbrida y recuperación pasan con corpus sintético sin modelo. Falta la interacción completa sobre Windows y biblioteca real. |
| 2. Base estable | Pasan las suites portables seleccionadas. No se midieron latencia real, cancelación del worker bajo carga ni memoria del corpus habitual. |
| 3. Coordinadores | Se separó la carga de manifiestos de MainWindow. La coordinación general sigue parcial; este cambio no es el supervisor universal. |
| 4. Scheduler durable | El DAG existente no fue reemplazado. Siguen pendientes planificación global de costes/presupuestos y recuperación integrada de todos los dominios. |
| 5. NTFS/MFT/USN | No se ejecutaron NTFS ni el servicio en Linux. Faltan cobertura por ámbito, replay, gaps/offline y recuperación real. |
| 6. Identidad | La suite CORE01 llega a su aserción Windows de identidad fuerte y se detiene. Se repitió sobre las fuentes originales y falla igual en Linux. No se debilitó la barrera para hacerla pasar. |
| 7. Ranking | Pasan las 83 comprobaciones híbridas y 59 de recuperación. Los prefijos cortos ya están filtrados en estas fuentes. No se atribuye una reparación nueva a `cua`/`cuando` sin reproducir el caso y su intención; falta el conjunto humano reservado. |
| 8. Dimensiones/precisión | Se mantienen pesos, dimensión y normalización. No se ejecutó una comparación 256/512/768 ni una migración. |
| 9. Worker nativo | Pasan 46 comprobaciones de sesiones con adaptadores sintéticos, incluyendo precedencia de configuración. Falta inferencia real, memoria y cancelación bajo carga. |
| 10. Multimedia | La resolución trasladable PDF/FFmpeg/ASR pasa sus comprobaciones; compila el proyecto multimedia. Faltan pesos reales, corpus mixto, visor y cobertura extensa. |
| 11. Calidad/contratos | Se añadieron lectura acotada y contratos comprobables de rutas/inventarios. La mantenibilidad general del proyecto sigue siendo trabajo por dominios. |
| 12. Integración | Se conserva una única entrega fuente de continuación; no hay una release nueva. Faltan integración universal y validación del conjunto. |
| 13. Aceptación | El runner identifica fuentes, SDK, resultados y límites. Siguen pendientes la sesión de 2–3 horas, relevancia humana, frío/caliente y pruebas Windows. |
| 14. Riesgos/decisiones | No se mezclan cambios de modelo con distribución ni se limpian datos históricos. Actualización, rollback, perfiles y dependencia compartida deben comprobarse en Windows antes de promover una candidata. |

## Comprobaciones ejecutadas

Entorno: Linux x64; SDK .NET 10.0.402; Python 3.12.14. El runner guarda el hash
de las fuentes de código, versiones, logs y el estado `CORE01Accepted=false`.

| Comprobación | Resultado |
|---|---|
| Preparación de paquetes, ZIPs y deriva, Python | 9 pruebas aprobadas |
| Rutas, traslado, manifiestos y verificación, .NET | 31 comprobaciones aprobadas |
| Sesiones del motor y selección de rutas | 46 comprobaciones aprobadas |
| Fusión y admisión híbrida | 83 comprobaciones aprobadas |
| Recuperación y caché exacta | 59 comprobaciones aprobadas |
| Compilación WPF Release | Correcta; sin recompilar Rust; no ejecutada |
| Compilación de pruebas multimedia Windows | Correcta; no ejecutadas |
| Suite CORE01 completa | Se detiene en identidad fuerte en Linux; mismo resultado en el original |

Se completaron las siete comprobaciones del runner portable. El resultado se
refiere a esas comprobaciones, no a todas las pruebas del proyecto ni a su aceptación
funcional completa. Los modelos, proyectores, herramientas reales, hardware y datos
personales excluidos del ZIP siguen siendo entradas necesarias para la aceptación.

## Siguiente trabajo del conjunto

Completar coordinadores/scheduler y su gobierno de recursos; reproducir y evaluar
ranking sobre consultas humanas; preparar y verificar las dependencias reales;
validar PDF/apariencia y continuidad NTFS; ensayar instalación/actualización/rollback
preservando los perfiles; cerrar con la sesión integrada del capítulo 13. La limpieza
de archivos permanece fuera de este objetivo. Estas tareas no se marcan hechas por
haber resuelto la carga de dependencias.
