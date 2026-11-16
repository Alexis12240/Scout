# Scout 0.9 · Windows x64

Esta versión reúne cambios de interfaz, identidad, PDF y estabilidad. Las pruebas automáticas están aprobadas; la validación visual y del sistema en Windows sigue pendiente. El detalle de cada meta está en `docs/OBJETIVOS_0_9.md`.

## Instalar o actualizar

1. Sal de Scout desde su icono de bandeja. Cerrar la ventana solo lo oculta.
2. Extrae todo el ZIP y abre **ScoutSetup-0.9.0.exe**.
3. El asistente NSIS instala Scout para tu usuario, crea el acceso de Inicio y permite añadir uno al escritorio. Comprueba .NET Desktop Runtime 10 x64 y WebView2, y usa WinGet para instalarlos únicamente si faltan. Necesita internet para esas descargas; una dependencia puede pedir autorización de Windows.
4. Al terminar elige **Abrir Scout**. Si quieres preparar CPU o NVIDIA, deja Scout cerrado y marca **Preparar semántica opcional**. Puedes abrir ese preparador después desde `Programs/Scout/Setup/Instalar_Scout.vbs` en tu carpeta LocalAppData, o desde `Instalar_Scout.vbs` del ZIP.

La actualización y desinstalación conservan `%LOCALAPPDATA%\Scout`: carpetas, preferencias, favoritos, índices, posición de PDF, entorno Python y caché. La desinstalación retira el programa y sus accesos; no elimina esos datos. No incluye firma de editor todavía. No necesitas reinstalar semántica para actualizar Scout si ya funciona. El preparador ahora comprueba versiones y backend antes de reutilizarlos.

Alternativas: `Instalar_Scout.vbs` abre el preparador gráfico anterior; `INSTALAR_TECNICO.cmd` permite instalar desde consola. La interfaz habitual de instalación es el nuevo `.exe`.

## Cambios principales

- **Mascota A:** destello azul con dos ojos, sin recuadro. Vector en el buscador, PNG transparente de 512 px e ICO con 9 tamaños hasta 256 px. Se mantienen colores alternativos y las formas anteriores como opciones.
- **Identidad de Windows:** ID estable de aplicación, iconos de ventana/bandeja, propiedades de relanzamiento y actualización de accesos de Scout, incluidos los anclados que se encuentren. El resultado de la caché de la barra de tareas requiere prueba nativa.
- **Acciones:** las opciones generales también aparecen al seleccionar un resultado; puedes buscar Preferencias/Apariencia sin perder las acciones de ese resultado. Se conserva el filtro por palabras y acentos y el manejo de flechas/Enter/Escape.
- **Preferencias por pestañas:** General, Apariencia, Semántica e Identidad, con pie fijo para guardar/cancelar y contenido desplazable. Tema común y barras tanto verticales como horizontales.
- **PDF integrado continuo:** desplazamiento, página concreta, miniaturas, marcadores internos si existen, zoom y ajuste al ancho. Guarda página, fracción, zoom y panel lateral para los últimos 100 PDF, mientras el archivo no cambie. Renderiza un grupo acotado de páginas próximas; no conserva todo el PDF en imágenes.
- **Coincidencias PDF:** localiza el fragmento del resultado cuando es posible; distingue evidencia de palabras de consulta. Abrir un resultado por `.pdf` muestra el documento sin un falso aviso de coincidencia perdida. Los PDF escaneados sin texto se pueden visualizar; no se añadió OCR. La localización de evidencia conserva el límite previo de 500 páginas.
- **Semántica:** mismo EmbeddingGemma 2, revisión fijada, 256 dimensiones y perfil FP32. GPU codifica un texto por microbatch; CPU conserva hasta cuatro según modo. Se solicita al asignador PyTorch un presupuesto del 80% de VRAM: no es un límite de toda la GPU ni de otros procesos. Auto puede volver a CPU y lo informa; CUDA explícita muestra error.
- **Recuperación:** los fragmentos guardados permiten reanudar. Guardar el documento completo limpia sus puntos pendientes en la misma transacción. El worker se descarta tras fallos de protocolo, error, cancelación o desconexión y vuelve a iniciarse en el siguiente intento.
- **Memoria y diagnóstico:** descarga el worker al terminar/detener el índice; tras consultas inactivas a los 60 s, o pausa a los 30 s. El diagnóstico separa índice guardado y tarea activa, muestra memoria reportada por PyTorch y desactiva botones que no correspondan. No atribuye todos los procesos Python ni la RAM global a Scout.
- **Preferencias recuperables:** respaldo al guardar, recuperación de JSON dañado y copia del original inválido. La nueva identidad se migra sin borrar carpetas ni color elegido.

## Usar Scout

- Atajo inicial **Ctrl + Alt + Espacio**; configurable en Preferencias. Windows sola continúa como opción experimental; evita tener otro remapeador activo al probarla.
- **Enter** abre; **Ctrl + Espacio** previsualiza. Espacio también previsualiza con el foco en resultados. **Escape** vuelve; **Ctrl + K** abre acciones.
- **Favoritos:** fijar, editar, alias y atajos; sugerencias locales por frecuencia/recencia de lo abierto desde Scout, a partir de dos usos. Puedes ocultarlas, fijarlas o desactivarlas. No vigila toda la actividad de Windows ni asigna atajos automáticamente.
- **Vídeo/audio:** vista previa local con controles y sin reproducción automática, según códecs de Windows. No se añadió indexación semántica de contenido audiovisual.
- **Internet:** `web: consulta` o modo Internet abre Google dentro de la misma ventana. La sesión Google puede bloquearse en WebView2; el botón de navegador habitual permite usar tu cuenta allí. No se elude esa restricción.
- **Progreso y diagnóstico** permite copiar estado, pausar, detener, reanudar o cancelar consulta según la tarea. La ETA se calcula con lotes posteriores al primero y conserva los días.

Windows 10 build 19041 o posterior, x64. Desktop Acrylic requiere Windows 11 build 22621 o posterior, transparencia del sistema activa y sin alto contraste. Fondo sólido disponible. El borde superior, legibilidad del cristal, anclados, DPI, multimonitor y GPU real están pendientes de comprobar en tu Windows; no se dan por resueltos solo porque compilen.

## Desarrollo y pruebas

Código en `src`, pruebas en `tests`, compilación con .NET SDK 10 y `COMPILAR.ps1`. `COMPILAR_INSTALADOR.ps1` necesita NSIS 3 y genera el instalador desde `installer/Scout.nsi`. `tools/build_brand.py` genera los recursos desde el vector aprobado (CairoSVG y Pillow).

Resultados y pruebas manuales: `docs/VALIDACION_0_9.md`. Los documentos CAMBIOS de versiones anteriores se conservan como historial.
