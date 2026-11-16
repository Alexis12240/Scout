# Scout 0.6 · alcance integrado

## Uso diario

Favoritos: modo propio y grupo prioritario en Todo. Fijar o editar desde Acciones; quitar desde Acciones o gestionar desde Opciones/bandeja. Gestor para añadir archivos, carpetas y comandos, cambiar nombre/alias/atajo, reordenar y eliminar. Los alias exactos se priorizan y sus prefijos se reconocen; no distinguen mayúsculas ni acentos. Se comprueban destinos repetidos y conflictos de alias/atajos. Un registro de atajo rechazado conserva la configuración anterior. Guardado de ajustes atómico; si falla, se intenta restaurar la asignación anterior. Los comandos de sesión/energía conservan sus confirmaciones también en favoritos.

Vista previa integrada: Ctrl+Espacio, Espacio con foco en los resultados o Acciones → Vista previa. Escape o Volver cierra; Enter desde los resultados abre con la aplicación habitual. Texto/código: lectura limitada; imágenes: vista adaptada; PDF/DOCX/ODT: texto previamente extraído en el índice. En resultados semánticos se incluye el fragmento coincidente. No hay renderizado visual de páginas PDF ni ejecución de HTML/scripts. Vídeo/audio local con reproducir/pausar, buscar posición, silenciar y tiempo; no reproduce automáticamente. Los formatos dependen de los códecs de Windows; un MKV/WebM/MOV puede no reproducirse. Cerrar/ocultar Scout cierra la previsualización y detiene el medio.

Navegador: Atrás solo recorre páginas y queda desactivado si no hay historial. Volver a Scout conserva su función independiente. Los dos controles ya no comparten el retorno al lanzador.

46 entradas nuevas de Configuración de Windows con sinónimos español/inglés y coincidencia aproximada acotada (por ejemplo, tras para transparencia): personalización, accesibilidad, dispositivos, red, energía, almacenamiento, cuentas, privacidad y actualizaciones. Se identifican como Configuración. Son accesos a páginas, no cambios silenciosos de ajustes; disponibilidad según Windows/hardware. Se mantienen los comandos anteriores para compatibilidad con favoritos, ocultando seis accesos duplicados del listado normal.

## Semántica y procesos Python

El panel Progreso y diagnóstico está disponible en Opciones y bandeja; doble clic en el pie también lo abre. Muestra archivos elegibles, fragmentos, etapa, transcurrido, ETA cuando hay mediciones, velocidad aproximada, errores, última actividad, proceso propio y un muestreo de sus hijos/PID/rutas/memoria. La consulta de procesos es de solo lectura y se limita al árbol iniciado por Scout.

El estado ya no se sobrescribe por refrescos de resultados; permanece también en el visor. La primera preparación/descarga y carga del modelo se notifican como etapas sin porcentaje inventado. El modelo se descarga mediante las bibliotecas oficiales; la información fina de descarga aparece en el último mensaje de diagnóstico, no hay una barra global de bytes del modelo.

Pausar: espera al terminar el lote actual. Reanudar: continúa la tarea en memoria. Detener: cancela el trabajo, conserva documentos completos y fragmentos persistidos. Volver a Indexar por significado retoma esos fragmentos si no cambiaron el archivo ni el perfil del modelo. Los documentos incompletos no se publican en resultados. Una consulta puede usar los documentos ya completos mientras la indexación cede entre lotes; no interrumpe un lote que ya está ejecutándose.

Económico: dos hilos PyTorch, lotes de uno y una espera breve. Equilibrado: hasta cuatro hilos y lotes de cuatro. El modo se aplica a los hilos al volver a cargar el proceso. No impone un límite duro de RAM. El proceso se libera tras inactividad y también mientras la tarea está pausada si no tiene una petición activa. Un vigilante dentro del propio worker intenta terminarlo si desaparece su proceso Scout propietario. No se terminan procesos Python ajenos.

La ETA se basa en lotes observados, excluyendo el primero para evitar mezclar descarga/carga inicial. Puede variar; no es un tiempo garantizado. Semántica sigue siendo texto/código extraído: no analiza el contenido audiovisual de los vídeos que se previsualizan.

## Integración de Windows e interfaz

Windows sola: opción experimental, desactivada inicialmente. Detecta pulsación aislada al soltar, ignora repeticiones, modificadores y combinaciones de teclado/ratón. No intercepta el clic del botón Inicio. El atajo configurable sigue disponible. Desactivar/salir retira los hooks. Se debe probar con el reemplazo de Inicio de Raycast desactivado para evitar que ambos reaccionen. No se cambia el registro para remapear la tecla.

Inicio automático opcional en el perfil del usuario; tamaño/posición guardados y selección de monitor (cursor, principal o anterior), con recuperación de límites. Requiere validar DPI/varios monitores en Windows.

Se ajusta la extensión de cristal de WindowChrome, se reduce el tintado opaco y se consulta si Windows tiene desactivada la transparencia. Diagnóstico informa de fondo sólido o efecto solicitado; una API exitosa no prueba por sí sola la apariencia real. Fallback sólido con incompatibilidad/alto contraste. Confirmaciones propias oscuras y tratamiento de la barra de título de los diálogos.

Carpetas excluidas configurables en el gestor. Se amplían exclusiones de generados/entornos y se distingue la carpeta inmediata en los archivos. Las exclusiones eliminan registros del índice, no los archivos originales.

Identidad: tres propuestas propias seleccionables (Duo, Orbita, Nodo), colores planos y SVG fuente. No se fuerza una elección a configuraciones anteriores ni se fija la identidad del ejecutable antes de elegir. Se conserva provisionalmente el icono de instalación previo.

## Instalación gráfica

Entrada recomendada: Instalar_Scout.vbs. Ventana gráfica con instalar/actualizar Scout, preparar semántica y comprobar semántica. Los CMD habituales ahora abren esa interfaz; puede aparecer brevemente su ventana de arranque, pero no muestran los registros de pip durante el recorrido normal. Si se inicia por VBS no se abre CMD.

Barra por seis etapas reales, estado y detalles desplegables con registros en %LOCALAPPDATA%\Scout\setup-logs. La barra no representa el porcentaje de cada descarga. Las operaciones de dependencias no se cancelan por la fuerza; la ventana espera a que terminen. WinGet puede mostrar sus autorizaciones normales. Conserva índices/ajustes/entorno ya instalado. Hay INSTALAR_TECNICO.cmd como alternativa explícita de diagnóstico si el sistema no permite Windows Script Host.

No es todavía un MSI/MSIX ni un ejecutable de instalación firmado. La firma sigue reservada para distribución.
