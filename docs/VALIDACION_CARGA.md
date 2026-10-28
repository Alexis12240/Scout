# Respuesta y recursos bajo carga real

18 de octubre de 2026. Desarrollo principal, sin agentes. El motor de aceptación es **llama.cpp**, con el modelo GGUF Q8_0 y su perfil nativo experimental, seleccionado también en las preferencias habituales. Esta validación no establece equivalencia de calidad con FP32. Python conserva protecciones como backend alternativo; estas pruebas de inferencia no usan PyTorch. Los ensayos emplean perfiles aislados y documentos sintéticos.

## Protección aplicada al motor nativo

El proceso de llama.cpp pertenece a un Job Object de Windows con límite de memoria comprometida de **2 GiB**, tanto individual como total del job. La cuota máxima de CPU es 20% con hasta dos hilos configurados y 50% con más hilos. El lanzador WPF queda fuera de ese job. Cerrar el job termina los procesos que contiene.

La memoria comprometida no equivale al working set ni a los archivos mapeados residentes. Por eso se supervisan además el working set del árbol del modelo (2 GiB), la memoria privada del lanzador (1 GiB) y la suma GPU dedicada y compartida del motor (1536 MiB). Al exceder un presupuesto supervisado se detiene la admisión, se descarga el modelo y se conservan los checkpoints para continuar. El muestreo se reutiliza durante dos segundos y se comprueba en fronteras de trabajo: **no es un límite duro del asignador GPU ni impide todo pico transitorio**. Un contador inaccesible se informa como desconocido.

El backend Python alternativo tiene job de 4 GiB, working set supervisado de 4 GiB y GPU de 3 GiB; comparte el presupuesto del lanzador y las cuotas de CPU. Su arranque y cierre no bloquean el dispatcher. Una barrera impide crear el siguiente modelo antes de terminar el cierre anterior; disponer una sesión impide que un arranque pendiente cree un proceso después.

Configuración: SCOUT_NATIVE_JOB_BYTES, SCOUT_HOST_PRIVATE_BYTES, SCOUT_MODEL_WORKING_SET_BYTES y SCOUT_GPU_BYTES; valores entre 64 MiB y 8 GiB. El primero afecta al job nativo; los demás son presupuestos supervisados. La medición incluye descendientes del modelo, también cuando un wrapper Python crea hijos.

Fundamento de Windows: [cuota dura de CPU](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_cpu_rate_control_information), [memoria comprometida del job](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_extended_limit_information) y [flags de límites](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_basic_limit_information).

## Verificación de límites y continuidad

- Job nativo: 10 comprobaciones. Un hijo real bajo un job de 128 MiB recibió rechazo de Windows al intentar comprometer más memoria, tras asignar 96 MiB en bloques. Las cuotas consultadas al sistema fueron 2000 y 5000 (20% y 50%).
- Protección WPF con modelo real: 23 comprobaciones. Una asignación controlada de 96 MiB obliga a exceder el presupuesto de prueba del host; también se provocan excesos de working set y GPU NVIDIA. Se verifica descarga, conservación del índice léxico y de vectores, checkpoint parcial y continuación al restaurar el presupuesto.
- Protocolo llama.cpp: 54 comprobaciones; protocolo Python alternativo: 13; sesiones de motor: 42; Device: 36; Scheduling: 26. No se suman repeticiones como pruebas distintas. Engine emitió NU1900 al no poder consultar vulnerabilidades NuGet; sus 42 comprobaciones terminaron con exit 0.

Los primeros intentos de disparar el presupuesto del host suponían incorrectamente que el proceso superaría 64 MiB privados. Se conservan como fallidos; la prueba corregida mantiene una asignación explícita que garantiza el exceso.

## Respuesta visible y resistencia

El protocolo mantiene indexación real, búsquedas de nombres/contenido, consultas semánticas repetidas, heartbeat del dispatcher y muestreo de recursos durante diez minutos por dispositivo. Usa un documento semilla previamente indexado y ocho documentos que cambian entre ciclos. Los tiempos internos no incluyen teclado ni debounce.

La entrada física se verificó con ayuda del usuario, quien confirmó «La veo y ambas búsquedas funcionan» para scoutprobe-03 y galaxia. Se conservaron los eventos de CompositionTarget.Rendering: primeras publicaciones de esas entradas entre 46 y 85 ms; resultados completos entre 1,51 y 3,38 s. Es aceptación visual humana acompañada de eventos WPF; no es una captura automática ni una medición óptica del primer píxel. [Confirmación](qa-section1-current/manual-input.json).

El ensayo CPU duró 604,4 s y calculó 140 entradas nuevas; 1408 consultas internas, 1359 coincidentes con actividad del modelo, p95 UI 35,48 ms y p95 dispatcher 139,22 ms. Working set máximo WPF 253,8 MiB y modelo 485,5 MiB. Su runner original terminó con exit 1 porque exigía que la ventana siguiera visible exactamente al final, aunque ya se habían observado las entradas físicas y cientos de frames visibles. Ese resultado original **permanece fallido**. La auditoría independiente aplica el criterio corregido de visibilidad durante el intervalo y aprueba sus 19 criterios: [dictamen CPU](qa-section1-current/endurance-cpu-verdict.json). No se presenta como una ejecución originalmente aprobada.

La primera ejecución Auto tuvo el mismo defecto de aserción final y se conserva en .evaluation/startup-402dd5eda16b4c34b596752e506c54b8. El harness exige ahora frames visibles durante la prueba y evidencia física previa; ocultar la ventana después no invalida lo ya observado. Una repetición en .evaluation/startup-fbf04db70e824c68af3ee3eb886f16f8 calculó 2235 entradas en 600,2 s, con 18 ciclos, p95 UI 35,21 ms y dispatcher 77,77 ms; también quedó fallida porque solo registró dos frames visibles. Sus datos de carga se conservan, pero no se cuentan como aceptación visual aprobada. Se añadió una comprobación explícita de ventana visible después de cargar la semilla y antes de iniciar el cronómetro. La ejecución final en .evaluation/startup-ec62cb827f6e4012ad62f5ef971904e4 terminó con exit 0 y **27 comprobaciones aprobadas**, incluidos frames visibles y descarga del motor. Su auditoría independiente aprobó los 17 criterios: [dictamen Auto](qa-section1-current/endurance-auto-verdict.json).

Los working sets pueden compartir páginas y no deben sumarse como RAM exclusiva. CPU se normaliza por los 16 procesadores lógicos; GPU se mide para procesos propios y no demuestra utilización total de la tarjeta ni consumo eléctrico. El harness y WMI aportan coste. Las muestras por dispositivo tienen distinto trabajo y no constituyen una comparación de velocidad equivalente.


## Mediciones finales

| Medida | llama.cpp CPU | llama.cpp Auto / RTX 3060 |
|---|---:|---:|
| Intervalo efectivo (s) | 604,4 | 600,3 |
| Entradas nuevas calculadas | 140 | 2235 |
| Consultas internas / con modelo activo | 1408 / 1359 | 1811 / 985 |
| Consulta interna p95 (ms) | 35,48 | 30,71 |
| Dispatcher p95 / máximo (ms) | 139,22 / 622,26 | 46,18 / 226,25 |
| Working set máximo WPF (MiB) | 253,8 | 239,5 |
| Working set máximo modelo (MiB) | 485,5 | 567,9 |
| GPU dedicada / compartida, picos separados (MiB) | 6,3 / 5,4 | 941,8 / 147,0 |
| CPU WPF / modelo p95 (% del equipo) | 3,28 / 12,65 | 5,82 / 1,54 |

Los picos GPU de las dos columnas de memoria pueden ocurrir en instantes distintos; la auditoría comprueba la suma de cada muestra. En CPU esos contadores pequeños no acreditan cálculo GPU. Auto completó 18 ciclos; CPU avanzó una pasada parcial. No se interpreta su cociente como aceleración equivalente.

Evidencia íntegra: [CPU](qa-section1-current/endurance-cpu.json), [Auto](qa-section1-current/endurance-auto.json), [disparo y recuperación](qa-section1-current/budget-trip.json), [rechazo de memoria del job](qa-section1-current/native-budget.json). Los fixtures originales y los intentos fallidos permanecen en .evaluation.

Publicación terminada sobre **app/Scout.exe**, sin otra candidata. Compilación Release sin errores; Scout.exe, Scout.dll, Scout.Core.dll y scout_identity.dll coinciden por SHA-256 con el build: [manifiesto](qa-section1-current/published-artifacts.json). La modificación posterior del harness solo afecta a las pruebas; el código productivo publicado es el validado. No queda un motor de prueba ejecutándose.

## Reproducción y alcance

Desde Scout-dev: ./tools/Validate-ScoutResources.ps1. Ejecuta límites, protocolos, recuperación y dos intervalos de diez minutos; requiere introducir las dos consultas en la fase CPU. El script pasó validación sintáctica; en esta sesión se ejecutaron sus pasos individualmente. tools/verify_resource_acceptance.py audita los JSON originales sin modificarlos.

La aceptación cubre este protocolo finito, el cierre asíncrono y las protecciones descritas. No acredita varias horas, corpus personal completo, medición energética, asignación heterogénea general ni aceptación multimodal. La sección 1 conserva esos pendientes explícitos.

Los JSON históricos pueden conservar un texto de alcance que menciona 45 segundos. En las ejecuciones --visible-endurance, duration_ms y endurance_seconds documentan el intervalo efectivo de 600 segundos. Ese texto fijo del harness se corrigió para futuras ejecuciones; no se alteran los originales.


## Corrección del panel y comprobación del índice habitual

Se corrigió el encabezado que ignoraba indexingBusy: ahora representa barrido de archivos, cambios incrementales, semántica y consultas, incluidas actividades simultáneas. El barrido tiene cronómetro propio e indicador indeterminado; los tiempos semánticos indican si pertenecen a la última tarea. El panel explica por qué las acciones esperan al barrido. La comprobación de una cobertura nativa aún no verificada ya no se describe como ausencia de documentos.

La acción «Verificar motor» inicializa llama.cpp, verifica su perfil, abre únicamente el índice correspondiente y descarga el modelo sin generar embeddings. También bloquea el inicio de otra indexación semántica mientras verifica. Prueba WPF aislada con modelo real: **22 comprobaciones aprobadas**, incluidas las transiciones del panel, cero embeddings y retiro del modelo: [resultado](qa-section1-current/status-panel.json).

Una inspección independiente resolvió las rutas con la misma base app/ del ejecutable habitual y verificó el perfil real con la RTX 3060; no abrió bases personales: [perfil](qa-section1-current/personal-native-profile.json). Un primer intento del inspector desde la carpeta profunda de tests no descubrió las rutas vacías; se corrigió su base para reproducir la del ejecutable canónico, sin cambiar las preferencias personales.

La lectura posterior de SQLite se hizo con mode=ro y query_only, incluyendo el WAL visible. El índice nativo contenía 19 094 documentos completos y 295 776 fragmentos; cero fragmentos parciales. Todos los documentos completos tienen el perfil verificado. Frente a 19 449 documentos con texto del catálogo, 18 316 conservan la firma registrada vigente y 1133 no tienen esa firma vigente; 778 filas semánticas almacenadas no son actuales en ese catálogo. El alcance seleccionado es Todo. Son snapshots de metadatos registrados, no una nueva lectura física de cada archivo, ni una medida de relevancia. El índice PyTorch separado se conserva: [cobertura](qa-section1-current/personal-native-coverage.json).

Se publicó sobre el mismo app/Scout.exe después de que el usuario cerrara Scout. Los cuatro hashes del manifiesto se actualizaron y coinciden con Release. No se ejecutó una reconstrucción ni se generaron embeddings personales durante estas comprobaciones. La siguiente tarea normal podrá reutilizar lo vigente y admitir los documentos pendientes con sus comprobaciones habituales de acceso y revisión.

## Aceptación posterior con Computer Use en la aplicación habitual

Se reinició el proceso canónico a petición del usuario. El primer reinicio sin --background seguía sin exponer su ventana en Computer Use. Se añadió la opción de arranque --show-in-taskbar, que establece ShowInTaskbar antes de mostrar la ventana; el modo normal conserva su comportamiento previo. Tras compilar y publicar sobre app/Scout.exe, el reinicio con esa opción hizo seleccionable la ventana real. El cierre se realizó terminando el proceso confirmado por su ruta, porque la ventana principal no era seleccionable por Computer Use; no fue el comando normal Salir de la bandeja. No había un proceso llama-server activo antes de esos reinicios.

Con @oai/sky se observaron capturas y controles reales de la aplicación habitual: encabezado de barrido activo, cronómetro de archivos separado, indicador de actividad y explicación de los botones semánticos deshabilitados. Tras una consulta, el panel mostró llama.cpp con RTX 3060 y el índice nativo de 19 094 documentos y 295 776 fragmentos. En ese snapshot mostraba 18 316/19 446 documentos vigentes y 1130 pendientes; es un estado vivo posterior al inventario de solo lectura anterior, no una cifra fija del corpus.

Dos consultas introducidas por Computer Use, sin lanzar archivos ni enviar búsquedas web:

- IGNIS: tras completarse la consulta semántica, los primeros resultados seguían dominados por múltiples ignis_protocol.h/.c. No se acepta esta muestra como calidad satisfactoria para recuperar documentación del proyecto. La diversidad de resultados y la intención de la consulta requieren trabajo; no se ocultaron archivos ni se alteró el ranking durante esta verificación.
- transferencia de calor: primer resultado IGNIS_Poster_03_Caracterizacion_A0_V3.pdf; vista previa interna con miniatura y extracto legible que incluye el término. Otras posiciones incluyen PDFs repetidos y archivos de código, de modo que esta muestra positiva no acredita relevancia global ni deduplicación completa. La vista previa señala texto heredado sin cobertura registrada.

Evidencia de controles y dictamen por punto: [Computer Use real](../.evaluation/section1-relevance-current/computer-use-visible-before.json). Las capturas se inspeccionaron directamente en la herramienta; no se guardaron ni reprocesaron sus payloads. Se deja Scout abierto en el panel de estado, con el barrido en curso; no se inició una tarea de embeddings de documentos durante esta inspección. La siguiente corrección funcional debe abordar los resultados repetidos y la búsqueda de proyectos, con estas consultas como evidencia reproducible.

