# Scout 0.12: revisión e integración selectiva

Fecha: 19 de octubre de 2026, America/Cancun.

**Sí: se incorporaron aportes útiles del paquete a la misma candidata de Scout.** No se ejecutó su script de aplicación ni se superpuso el ZIP completo sobre el repositorio con cambios locales. Los scripts y las instrucciones contenidos en el paquete se trataron como documentación del autor; la autorización provino de tu petición de revisar y aprovechar aportes compatibles.

## Origen e integridad

Archivo: `C:\Users\alexis\Downloads\Scout_0_12_integracion_revisable.zip`.

SHA-256: `81EC19AE3DA0ED98E2D4D45BE3C227C39B63547141C27FB585405B731CFF6DEE`.

Los hashes de los 23 archivos del overlay, del ZIP interno y del parche coinciden con sus manifiestos. El propio paquete declara que no se compiló en Windows. Sus archivos de código parten del snapshot que ya teníamos; parte de ellos diverge por las mejoras de nuestro hito anterior. Los hashes verifican el contenido recibido, no el comportamiento.

## Aportes integrados y probados

1. **Iconos:** caché LRU de 512 claves, cargas compartidas por clave sin distinguir mayúsculas, reintento después de resultado nulo o fallo y protección contra una solicitud antigua que termina después de su reemplazo. Prueba con 1.700 rutas; se mantienen dos lecturas del shell simultáneas.
2. **Texto:** lectura en bloques de 16 Ki caracteres con buffer reutilizable, comprobación de cancelación y detección de binarios por bloque. Se conservan BOM, cuota de 500.000 caracteres, cobertura y protección del par UTF-16 en el límite de extracción.
3. **Multimedia:** lectura única del BLOB y puntuación por span de floats. Se retrasa la deserialización completa de JSON hasta los resultados admitidos. Se conservaron filtros por raíz/perfil, selección de canal textual o multimedia, coordenadas, cancelación y rechazo de vectores truncados. La propuesta literal de dos llamadas `GetBytes` no daba una reducción útil en esta muestra; se adaptó.
4. **Normalización:** validación y acumulación en un recorrido, con salida separada y conservación de vectores finitos de gran magnitud. Modelo, dimensión y segmentación de embeddings permanecen iguales.
5. **Regresiones:** ráfaga de 150 eventos durables, generaciones distintas y búsqueda con más de 100 candidatos excluidos. Se mejoró la prueba para demostrar que los excluidos realmente anteceden al archivo admisible. Se usó una base aislada: al colocar esos PDF en la biblioteca de la prueba original, el límite de 80 ocultaba el PDF esperado por la prueba de migración posterior.

## Comparación con la candidata del hito anterior

| Muestra multimedia | Antes de tomar el ZIP | Integración adaptada |
|---|---:|---:|
| Mediana de consulta | 40.8 ms | 20.8 ms |
| p95 | 66.6 ms | 44.0 ms |
| Asignación administrada acumulada, 15 consultas | 230.9 MB | 84.3 MB |

La mediana mejoró 1.97 veces y la asignación acumulada se redujo 63.5%. Son 4.000 vectores sintéticos en 200 documentos, con una preparación y 15 muestras por versión. Ambos usaron identidad Rust. No hubo inferencia del modelo ni corpus personal, y la carga de fondo del PC no se controló completamente. La asignación acumulada no representa RAM máxima. Los resultados de texto/indexación se conservan en los JSON; las pequeñas variaciones de esos recorridos no se presentan como nuevas mejoras acreditadas del ZIP.

Se ensayó además diferir cada vista previa léxica a una segunda consulta SQL: la mediana textual pasó de 29,5 a 36,2 ms en esa medición. Se conservó la búsqueda previa con autorización posterior al ranking. El primer ensayo de buffers multimedia propuesto dio 41,4 ms y 228,3 MB acumulados; la versión adaptada de la tabla eliminó esa falta de ganancia. Estos ensayos no prueban que sean peores en todos los corpus, pero no justificaban sustituir el recorrido ya medido.

## Cambios que se conservaron o quedaron fuera

- Cancelación de llama.cpp, journal por lotes, PDF sincronizado, ranking lineal y manejo de errores de iconos ya estaban resueltos. Se retuvieron nuestros avances de orquestación, contratos y Rust MFT/USN.
- No se importó la imposición de `LlamaCpp` sobre preferencias previas: podría seleccionar un índice distinto sin una decisión explícita. La publicación actual ya omite el worker Python.
- En la primera integración se aplazaron los cortes Unicode porque `Pending` reutilizaba vectores por ordinal sin verificar la entrada. En la continuación del backend se reparó ese consumidor con `PendingVerified`, se persistió el plan exacto de entradas y se activaron cortes que respetan pares UTF-16 tanto en extremos como en solapamientos. Se probaron las posiciones 2.649 y 2.999; los cortes ASCII y los documentos completos sin cambios se conservan. No se aplicó literalmente la prueba del ZIP, que no ejercitaba ese límite.
- No se añadieron la versión de release no validada, manifiestos del snapshot antiguo, reglas globales de finales de línea ni otro directorio de publicación.

## Entrega y alcance

La misma carpeta `outputs\Scout-Backend` se actualizó, sin otro instalador ni copias de modelos/índices personales. `VALIDACION_BACKEND.json` y `evidencia-backend` contienen las pruebas y las huellas actualizadas. `Scout-backend.patch` conserva el delta acumulado desde las fuentes locales iniciales; `Scout-integracion-012.patch` muestra únicamente esta integración sobre la candidata anterior. La copia previa de los archivos tocados está en `work/scout012-review/before`.

La aceptación con biblioteca personal y uso prolongado sigue abierta. El acceso físico al journal/MFT sigue limitado por los permisos ya registrados. Durante la continuación se detectó la candidata anterior abierta por el usuario; la publicación nueva se prepara sin reemplazar sus archivos en uso. El estado actualizado de aplicación y validación está en `AVANCE_BACKEND_2026-10-19.md` y `VALIDACION_BACKEND.json`.

La decisión individual sobre los 23 archivos está en `REVISION_SCOUT_0_12.json`.
