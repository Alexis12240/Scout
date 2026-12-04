# Rendimiento, fiabilidad y producto

Lo que no es la búsqueda en sí: el sistema completo, el equipo donde corre y si alguien lo quiere usar. Se amplían los mecanismos que ya existen (`ResourceGovernor`, `BackendOrchestrator`, scheduler DAG, coordinadores); no se duplican.

## 1. Medición

- Medir el tiempo hasta abrir el archivo correcto, no solo la latencia del motor.
- Separar primer resultado y resultado estable (p50/p95/p99), arranque en frío y en caliente, indexador concurrente, corriente y batería, ventana visible y oculta.
- Herramientas: WPR/WPA, EventSource y contadores de los workers.
- Cerrar los huecos de `SearchTelemetry`: `FirstMs`, `Launcher`, debounce y persistencia.
- El uso de CPU no equivale a energía; medirla con un contador compatible o un medidor externo.

## 2. Adaptación al equipo

Una sola aplicación con perfiles de capacidad, no ediciones distintas.

- Detectar CPU e ISA, RAM, GPU/NPU y driver, tipo de disco, alimentación y versión de Windows. Que haya hardware no significa que el backend esté validado.
- El perfil se guarda por dispositivo y por versión de runtime, driver y modelo. Un microbenchmark corto y opcional estima tiempo, energía y memoria por acción.
- Si cambian los recursos, se puede ajustar hilos, lotes o prioridad, pero nunca el modelo, las dimensiones o el espacio vectorial.
- NPU solo con modelos y operadores compatibles (Windows ML / ONNX); GGUF no migra solo. Se mantienen CPU y Vulkan.

## 3. Planificación y autoajuste

- **Interactivo:** plazos blandos (EDF), reserva de capacidad para la consulta y cancelación de generaciones obsoletas.
- **Fondo:** camino crítico y envejecimiento de prioridad para que nada quede sin servicio. Colas acotadas por bytes y trabajo estimado, no por número de archivos.
- **Lotes:** un lote que ocupa un recurso durante B ms puede retrasar una consulta hasta B ms (B/2 en promedio). El tamaño de lote se elige con latencias medidas.
- **Control:** EWMA, AIMD e histéresis con límites. Respetar la histéresis vigente de 10/30 s.
- **EcoQoS:** solo en workers de fondo, nunca en la UI ni en la consulta.
- **Autoajuste:** comparar reglas fijas, modelos de coste y búsqueda por coordenadas antes de bandits u optimización bayesiana. Sin exploración en tareas que el usuario espera, con versión anterior y rollback, y desactivable. Vale la pena si `N > C/Δ` (costo de calibrar entre ahorro por tarea).

## 4. Memoria, caché y cómputo incremental

- **Caché por valor:** `Vᵢ = pᵢ · costo_de_recalcularᵢ / bytesᵢ`, comparada con LRU y TinyLFU. Separar caché efímera, índices reconstruibles y datos del usuario.
- **Invalidación mínima** al estilo rustc red-green: un renombre actualiza ruta y permisos sin recalcular embeddings si contenido, extractor, perfil y acceso coinciden. Separar metadatos, contenido, unidades extraídas y vectores.
- **Deduplicación** por hash y versión de extractor y modelo, conservando todas las rutas y permisos.
- **Indexar con prioridad:** no todo a máxima resolución. Ordenar por tipo, recencia, carpetas importantes y uso (opt-in), con envejecimiento para archivos antiguos. Siempre mostrar cuánto falta por cubrir.
- Medir escritura amplificada, p95 concurrente y tiempo de reconstrucción.

## 5. Código nativo y compilación

Perfilar antes de reescribir. Probar PGO dinámico de .NET, ReadyToRun selectivo, PGO y LTO de Rust en los kernels existentes. Dispatch por CPU en tiempo de ejecución con respaldo. Detalle en [math/README.md](math/README.md#m7-código-nativo).

## 6. Interfaz y arranque

Medir inicio del proceso, primer frame y primer resultado. La ventana se abre antes de cargar modelos; las vistas previas son diferidas y las listas virtualizadas; la animación de la mascota se pausa cuando no se ve. Medir input-to-present, RAM visible y oculta, teclado, lector de pantalla, DPI y modo oscuro. Si falta capacidad, primero se reducen efectos visuales, nunca la relevancia.

## 7. Instalador y actualizaciones

Inventario de dependencias con tamaño comprimido e instalado. Comparar actualización delta contra paquete completo, siempre con la firma y el manifiesto verificados y respaldo completo. Probar interrupciones, disco lleno, rollback, Windows 10 y 11. Nada de actualizar en silencio.

## 8. Fiabilidad y regresiones

- **Invariantes:** una generación obsoleta nunca publica; un commit coincide con la revisión y los permisos de origen; las tareas terminan o se pueden recuperar; las colas están acotadas.
- **Inyección de fallos:** caída de worker, suspensión, timeout, modelo incompatible, acceso denegado, disco lleno.
- **Presupuestos por clase de equipo:** p95/p99, energía, RAM en reposo, tamaño y calidad. Corridas pareadas e intercaladas en el mismo equipo; el CI compartido sirve para diagnóstico, no para aceptación.

## 9. Verificación de integridad

Las comprobaciones se sienten lentas, pero SHA-256 no es el problema por sí mismo: con instrucciones SHA es rápido. Lo caro suele ser volver a leer los bytes. Niveles, del más barato al más caro:

1. **Reusar** la prueba existente si coinciden identidad del archivo, revisión, journal USN continuo, extractor y modelo. Tamaño y fecha nunca prueban igualdad. Si se perdió el journal, hay escrituras concurrentes, es una unidad extraíble o un placeholder de nube, se invalida o se pospone, sin hidratar el placeholder.
2. **Una sola pasada:** si hay que leer el archivo de todos modos, el hash se calcula en la misma lectura que la extracción o la copia, y se agrupan trabajos idénticos en curso.
3. **Hash rápido solo para descartar:** XXH3-128 para separar candidatos distintos o como clave de caché. Que coincida no prueba igualdad. CRC32C solo detecta corrupción accidental.
4. **Comparar** SHA-256 acelerado (`CheckpointSha256`, `SHA256.HashData`) con BLAKE3 para pruebas internas nuevas. No se migran hashes existentes ni se toca SHA-256 de modelos, feed firmado RSA-PSS ni instalador.
5. **Árboles Merkle por bloques** solo cuando se sepa qué rangos cambiaron; USN reporta cambios por archivo, no por byte.

Cota: `T ≥ max(B/R_lectura, B/R_hash)`. 100 GB a 500 MB/s tardan 200 s; si cambió el 1 % y la cobertura es confiable, unos 2 s. Con 10⁶ elementos, la probabilidad de colisión aleatoria es ~2.7·10⁻⁸ con 64 bits y ~1.5·10⁻²⁷ con 128 bits; esto no protege contra ataques.

## 10. Producto y negocio

- **Posicionamiento (hipótesis):** buscador local para Windows que encuentra archivos por contenido y por recuerdos vagos, rápido, privado y ligero. No competir por cantidad de funciones.
- **Validar con personas:** estudiantes e ingenieros, investigadores, creativos y profesionales con archivos históricos. Tareas comparables contra Windows Search, [Everything](https://www.voidtools.com/), [Raycast](https://www.raycast.com/windows) y [Listary](https://www.listary.com/pro): tiempo hasta el archivo correcto, éxito y motivo de fallo.
- **Métrica principal:** búsquedas exitosas por usuario y semana, o tiempo ahorrado (opt-in y agregado). Embudo: instalación → primer resultado correcto → retorno D7/D30 → uso recurrente → pago.
- **Modelos a probar:** gratuito con pago único por funciones avanzadas, licencia por versión, o suscripción solo si hay un servicio recurrente real. La búsqueda local nunca depende de la nube.
- **Números:** punto de equilibrio = costos fijos / margen por venta, contando horas propias, firma Authenticode, soporte, reembolsos y QA. Los modelos con pesos NC no pueden ir en un producto de pago.
- Primero un MVP estable, luego beta controlada opt-in y después marketing.
