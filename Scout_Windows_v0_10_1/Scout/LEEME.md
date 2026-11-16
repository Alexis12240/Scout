# Scout 0.10 · instalador corregido 0.10.1 · Windows x64

Revisión centrada en búsqueda, actualización incremental, PDF, interfaz e instalación. Código y ejecutables incluidos. Las pruebas automáticas están aprobadas; WPF, eventos reales del sistema, GPU e instalación interactiva necesitan validación en Windows. Consulta `docs/OBJETIVOS_0_10.md` para verificar cada punto.

## Parche del instalador

Se corrigió la detección de .NET Desktop Runtime 10 x64 desde el asistente de 32 bits. Ahora abre PowerShell nativo y comprueba el requisito real después de WinGet, incluido el caso sin actualizaciones disponibles. La aplicación y sus funciones siguen siendo Scout 0.10, sin recompilar ni cambiar sus binarios. No necesitas reinstalar manualmente .NET por el mensaje anterior. Detalle y pruebas en `docs/INSTALADOR_0_10_1.md`.

## Actualizar

1. Sal de Scout desde la bandeja. Cerrar su ventana solo lo oculta.
2. Extrae todo el ZIP y abre **ScoutSetup-0.10.1.exe**.
3. La opción inicial es **Actualizar solo Scout; conservar semántica sin cambios**. Es la adecuada si CPU/NVIDIA ya funciona. No ejecuta pip, no reinstala Python/PyTorch ni borra caché o índices.
4. Si necesitas semántica, elige CPU o NVIDIA en la misma página del wizard. Comprueba componentes y prepara lo necesario dentro del asistente, con registro por etapas. **Ya no abre el preparador VBS en el flujo normal.**
5. Cambiar explícitamente de CPU a CUDA o viceversa sustituye los paquetes PyTorch correspondientes. Las bibliotecas compatibles se conservan. Reparar componentes dañados es una opción explícita; no reinstala lo que pasa las comprobaciones.

Datos conservados en `%LOCALAPPDATA%\Scout`: ajustes, raíces, favoritos, índices, entorno Python y posiciones de PDF. La caché del modelo se conserva en la ubicación configurada de Hugging Face. El programa se instala en `%LOCALAPPDATA%\Programs\Scout`. Python y pesos del modelo no se incluyen en el ZIP; su preparación inicial puede requerir descargas grandes. El modelo se descarga/carga cuando se usa, no durante la instalación de dependencias. El wizard usa el diseño estándar de Windows y no está firmado todavía.

## Qué cambia

**Búsqueda disponible mientras la semántica trabaja.** Se quitó el bloqueo que impedía actualizar archivos con una tarea semántica activa. Un carril de eventos registra primero nombre/ubicación, incluidos formatos sin extractor. El contenido se extrae después. Renombrados y eliminados actualizan la lista. La cobertura sigue limitada a tus carpetas configuradas y exclusiones; no es una búsqueda automática de todo el disco.

**Resultados progresivos.** Apps/comandos se publican antes de esperar a los archivos, luego aparecen coincidencias de nombre y después de contenido. Debounce de 45 ms, descarte de consultas obsoletas y una consulta de contenido activa como máximo. La resolución de accesos directos se mueve fuera del hilo de escritura. Diagnóstico muestra tiempos hasta asignar la lista, incluyendo debounce cuando procede; todavía no mide el frame pintado.

**Índices persistentes.** El arranque comprueba cambios y conserva el índice disponible. Se separan metadatos y contenido pendiente, sin borrar los datos anteriores en la migración. Se corrigieron las raíces anidadas que cambiaban de firma en cada pasada. La semántica reutiliza documentos completos y fragmentos compatibles, identifica lo recuperado y evita guardar resultados bajo una firma que cambió durante el procesamiento. No arranca una generación completa del modelo por abrir Scout. La tarea semántica se inicia/reanuda desde su acción; los archivos nuevos se pueden encontrar por nombre antes de tener embeddings.

**Ctrl + K contextual.** Mantiene acciones del elemento seleccionado incluso con el diseño compacto. Información de aplicaciones y Acerca de Scout usan un panel propio. La vista previa se abre a la derecha con la lista de resultados visible a la izquierda; se actualiza al cambiar selección, con una espera breve para no abrir documentos intermedios al recorrer rápidamente la lista. Ctrl + Espacio alterna el panel, Espacio lo abre desde resultados y Escape lo cierra.

**PDF continuo corregido.** Rebobina el stream antes de decodificar, conserva solicitudes recibidas durante otro render y usa los contenedores visibles para elegir páginas. Carga la primera imagen antes de localizar evidencia textual. Incluye carga/error por página y Reintentar; no debe quedar un marcador blanco como estado final. Conserva miniaturas, marcadores internos, página concreta, zoom, ajuste al ancho y posición. Sin OCR; evidencia textual limitada a las primeras 500 páginas como antes.

**Tema y movimiento.** Recursos comunes para superficies, bordes, selección, foco, menús y progreso oscuro; transiciones breves al desplegar resultados, acciones y vista previa. No se añade una espera para ejecutar búsquedas. Los diálogos habituales usan controles propios; avisos de arranque y selectores de archivos siguen siendo del sistema.

**Mascota viva en el buscador.** Ojos redondeados de 42 unidades de alto (antes 34), parpadeo variable cada 3.2–6.8 s, mirada hacia la derecha al escribir y giro de 2 grados. Vuelve al centro tras una pausa. Se detiene al ocultar Scout y respeta movimiento reducido/alto contraste. Windows usa la versión estática, PNG transparente e ICO de 9 tamaños. La caché local del recurso usa su huella para distinguir cambios de diseño.

## Lo que se mantiene

EmbeddingGemma 2 de texto, misma revisión fijada, 256 dimensiones y perfil FP32. GPU microbatch 1; CPU hasta 4 según modo. Presupuesto del asignador PyTorch 80% de VRAM, sin controlar la memoria de otras aplicaciones. Auto informa si vuelve a CPU. No se añadió un modelo de imagen/audio/vídeo ni se promete un nuevo tiempo total de indexación.

Favoritos manuales, alias/atajos y sugerencias automáticas por uso local. Vídeo/audio local según códecs. Google dentro de Scout, con restricciones de inicio de sesión de WebView2; para tu cuenta se mantiene el navegador habitual.

Cristal de Windows 11 y marco se conservan: el borde superior, legibilidad, anclados y monitores necesitan comprobación nativa. No se afirma que esos puntos estén resueltos por compilar.

## Pruebas y desarrollo

`docs/VALIDACION_0_10.md` contiene resultados y alcance. `COMPILAR.ps1` ejecuta núcleo e indexación incremental y publica win-x64 con .NET SDK 10. `COMPILAR_INSTALADOR.ps1` usa NSIS 3. Los preparadores VBS/CMD anteriores permanecen solo como alternativa técnica; no son el camino del nuevo wizard.
