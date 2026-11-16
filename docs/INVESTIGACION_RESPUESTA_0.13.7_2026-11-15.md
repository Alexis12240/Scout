# Investigación de Scout 0.13.7 — 15 de noviembre de 2026

Alcance: investigación solicitada antes de modificar funcionamiento o diseño. No se cambió ni reinstaló la aplicación, el auxiliar, las preferencias o los índices. Sin subagentes. Se revisaron las nueve capturas aportadas, el registro nuevo de excepción, métricas locales, código productivo, accesos directos y el HTML original. Se creó únicamente evidencia de diagnóstico y este informe.

## 1. Error de búsqueda: causa reproducida

El registro de las 21:37:01 del 15 de noviembre (Cancún) sitúa ArgumentOutOfRangeException en ApplyQueryAffinityAsync, al materializar head.Concat(hits.Skip(100)).ToArray(). El aprendizaje de consultas está activado en el perfil real.

Reproducción mínima independiente en .NET 10.0.13: colecciones de 2, 6, 21, 50 y 99 elementos reproducen el mismo mensaje y la misma ruta IListSkipTakeIterator.CopyTo → Concat2Iterator.ToArray. Con 100, 101 y 200 elementos funciona. El mínimo demuestra el fallo de esa combinación incluso sin búsqueda, SQLite ni modelo. La aplicación omite esta ruta cuando el aprendizaje está desactivado o hay menos de dos resultados. Eso explica por qué las pruebas anteriores, con aprendizaje desactivado, no detectaron el problema.

Acción propuesta: devolver directamente la cabecera si no existe cola y ensamblar por copia acotada cuando sí existe; cubrir 0/1/2/99/100/101/200/245 resultados con aprendizaje activo y almacén aislado. Mantener los resultados recuperados si falla la personalización. No requiere cambiar modelo ni reindexar.

Además, RefreshResultsCore atrapa la excepción y después asigna Completed al resultado observado. Por ello las métricas pueden mostrar cero fallos pese a avisos reales. Hay que corregir esa clasificación antes de usarlas como indicador de éxito.

Fuentes: src/Scout.App/QueryAffinity.cs:30; MainWindow.xaml.cs:330 y :336. Evidencia: .evaluation/investigation-0137/repro.log y last-search-error-captured.json.

## 2. Tecla Windows: debilidades localizadas, intermitencia aún no aislada

La interfaz y el auxiliar estaban abiertos. Se observaron recibos recientes de pulsaciones correctamente atendidas; el recibo conserva sólo la última pulsación atendida y no registra las que nunca llegan. Ni la existencia del proceso, ni un recibo de éxito, demuestran ausencia de fallos intermitentes.

La vigilancia del enlace comprueba que exista la ventana/proceso del auxiliar, no que el hook siga recibiendo entrada ni que una solicitud haya sido atendida por WPF. El auxiliar conserva capture no nulo aunque Windows pudiera retirar silenciosamente un hook. La renovación preventiva ocurre cada 15 segundos, sólo tras 1,5 segundos de inactividad y sin modificadores; el uso continuo puede aplazarla. Es una hipótesis compatible, todavía no una causa físicamente demostrada.

La notificación de pulsación pasa por la cola de mensajes de WPF; una interfaz ocupada también puede demorarla. Falta distinguir pérdida de recepción y demora de atención. El usuario indicó que no ha comprobado si también se congela la interfaz durante esos episodios.

Hay otro defecto verificable del diagnóstico: ShortcutReport consulta únicamente el capturador local windowsKey. Al estar conectado el auxiliar, el capturador local es nulo de forma deliberada, y ese informe puede decir que Windows sola está desactivada/no disponible aunque el auxiliar esté activo.

Acción propuesta: salud real del enlace con contadores y marcas temporales de recepción/envío/atención, sin registrar teclas escritas; recuperación supervisada y prueba física con carga y aplicaciones elevadas. Conservar separación de privilegios. No considerar suficiente que ambos procesos estén vivos ni usar pulsaciones simuladas como aceptación.

Fuentes: KeyBridgeIntegration.cs:37; Scout.KeyBridge/Program.cs:75; WindowsKey.cs:57; Diagnostics.cs:97.

## 3. Rendimiento: colas largas observadas y riesgo de bloqueo en Estado

Métricas capturadas: nombres p50 15,25 ms y p95 1569,91 ms; texto p50 63,19 ms y p95 328,10 ms; búsqueda interactiva registrada como completa p50 221,29 ms y p95 6222,40 ms. La única consulta semántica completada registrada duró 8086,29 ms: una sola muestra no permite generalizar. Las cancelaciones al seguir escribiendo no prueban un fallo.

En muestreos breves durante actividad, el proceso principal usó aproximadamente 0,77–1,80 núcleos de CPU en un equipo con 16 procesadores lógicos. Se observaron ráfagas elevadas de E/S lógica del proceso. Estos contadores incluyen acceso a caché y no representan por sí solos tráfico físico del SSD. No se midió aún la latencia de cada pulsación ni se trazaron las pilas del episodio problemático.

Hallazgo de código: Estado reconstruye el informe técnico completo cada segundo incluso con el desplegable cerrado. Ese informe llama a SearchObservabilityReport, que consulta RetainedRepairCount mediante SQLite sin salir del hilo de interfaz. Es una ruta concreta que puede demorar atención de entrada si la consulta tarda; falta medir su contribución en un episodio real. Las muestras principales de estado sí están parcialmente desplazadas a tareas de fondo.

Acción propuesta: snapshots de diagnóstico en segundo plano y texto técnico bajo demanda; medir latencia de dispatcher y atajo junto con carga de catálogo/extracción/inferencia. Evitar imponer una nueva reindexación para probar interfaz.

Fuentes: Diagnostics.cs:175 y :181; SearchObservability.cs; IndexStore.RepairAttempts.cs:14. Evidencia: process-samples.json y search-metrics-captured.json. Limitación: el registro actual contabiliza incorrectamente algunos fallos como completados.

## 4. Pantalla principal e icono de Arduino

Favoritos automáticos procede de historial, frecuencia y recencia de aperturas (SmartSuggestions). Sugerencias procede del catálogo de aplicaciones, ordenado mediante reglas, recencia y uso. Ambos incorporan personalización; los nombres actuales no expresan bien su diferencia. Los favoritos fijados manualmente constituyen otro grupo distinto.

El historial real de Arduino IDE apunta a C:/Users/alexis/Desktop/Arduino IDE.lnk, que ya no existe. Sí existe el acceso de C:/ProgramData/Microsoft/Windows/Start Menu/Programs/Arduino IDE.lnk y apunta a C:/Program Files/Arduino IDE/Arduino IDE.exe. La sugerencia frecuente conserva una ubicación antigua, por lo que el icono termina en el genérico. Esto exige reconciliar identidad/destino de las entradas frecuentes con el catálogo; dibujar otro icono sólo ocultaría la referencia obsoleta.

Propuesta visual posterior: distinguir Fijados y Frecuentes, y presentar el resto como Aplicaciones, con menos grupos redundantes y una selección clara. Mantener recuentos/estado técnico fuera del cuerpo principal.

## 5. Aro recortado y panel de estado

El encabezado reserva 34 píxeles para el contenedor del personaje y coloca dentro un ActivityHalo de 38 píxeles. El desajuste concuerda con el recorte de las capturas. La geometría del aro deja margen interno para el trazo: el primer problema está en el espacio de layout, no en aumentar el tamaño de su trazo.

Estado mezcla archivos, índice textual del motor elegido, multimedia, continuación PDF y mantenimiento en párrafos largos. El cero de documentos textuales y el recuento multimedia corresponden a almacenes distintos: la captura por sí sola no demuestra pérdida de datos, pero la presentación induce a interpretarlos como contradictorios.

Propuesta posterior: resumen breve de actividad y disponibilidad de búsqueda, progreso separado por canal y detalles técnicos desplegables. Distinguir comprobación, extracción, indexación y consulta, conservando sus cifras y su alcance real. Corregir primero las lecturas de SQLite que siguen en WPF.

Fuentes: MainWindow.xaml:4–5; ActivityHalo.cs; StatusView.xaml; Diagnostics.cs.

## 6. HTML del comportamiento de Scout

Se localizó y leyó C:/Users/alexis/Downloads/Scout_Mascota_Viva.html. Define ocho estados: reposo, saludo, escritura, búsqueda, encontrado, sin resultados, selección y apertura. Incluye deformación del cuerpo, inclinación, respiración, mirada, parpadeo y ojos distintos para éxito/curiosidad. Sus resultados de búsqueda son ilustrativos y no se adoptan como lógica de búsqueda real.

La aplicación actual implementa parpadeo, atención, exploración, encontrado, actualización, vacío y error, pero no reproduce íntegramente ese contrato. Escritura se vincula a saludo/atención; selección y apertura no tienen reacciones dedicadas. El gesto de vacío actual tampoco equivale al de curiosidad del HTML. Debe elaborarse un mapeo explícito de eventos reales y estados visuales, sin iniciar una reacción por cada repintado o publicación parcial. Respetar movimiento reducido.

## 7. Búsqueda de desinstaladores e idioma

La captura de búsqueda muestra también Desinstalar.exe de una instalación archivada como documento ejecutable. Conviene distinguir esos archivos de la acción oficial de administrar/desinstalar aplicaciones, para que no parezcan equivalentes. La captura no demuestra que ese resultado concreto causara el diálogo siguiente.

El desinstalador actual elige idioma mediante CurrentUICulture de Windows y no mediante el idioma de Scout, lo que explica que pueda aparecer en inglés aunque la interfaz de Scout esté en español. No se ejecutó ninguna desinstalación durante esta investigación.

## Orden recomendado

1. Corregir la excepción reproducida y su contabilización; validar con aprendizaje activo.
2. Instrumentar y medir el atajo y la disponibilidad de WPF durante el episodio intermitente; corregir recuperación con prueba física.
3. Retirar consultas de diagnóstico del hilo de interfaz y medir latencias con carga real.
4. Reconciliar entradas frecuentes/iconos y resolver el aro recortado.
5. Pulir pantalla principal, Estado y correspondencia con el HTML de la mascota.

Esta investigación no declara resuelta la intermitencia de Windows, un rendimiento global aceptado ni CORE01 terminado. La aplicación instalada sigue en 0.13.7.
