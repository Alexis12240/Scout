# Scout 0.8 · Windows x64

## Qué cambia

- PDF integrado por páginas mediante Windows.Data.Pdf, sin abrir navegador. Enter sobre un PDF o Ctrl+Espacio abre el visor. Anterior/Siguiente e Ir a coincidencia navegan el documento. El resaltado localiza el fragmento del resultado cuando es posible; si solo se encuentran palabras de la consulta se etiqueta de esa forma. PDF escaneados sin texto siguen mostrándose, pero no tienen resaltado por OCR. Se busca evidencia en las primeras 500 páginas, igual que en la extracción actual.
- GPU NVIDIA opcional: el asistente incorpora Preparar GPU NVIDIA. Instala PyTorch CUDA 13.0 en el entorno propio de Scout y ejecuta un cálculo real de comprobación. No instala controladores ni afecta otros entornos de Python. CUDA necesita una NVIDIA y un controlador/arquitectura compatibles. AMD/Intel no están aceleradas por esta ruta. Auto usa CUDA cuando está disponible; CPU fuerza el procesador; CUDA exige la GPU y muestra error si no está disponible. Auto puede volver a CPU tras un error de carga/codificación en GPU.
- Se conserva el modelo/revisión/dimensión/FP32 y el índice existente; no se cambió a un modelo más pequeño o cuantizado. No hay benchmark ni validación de resultados en GPU en este entorno.
- ETA corregida: muestra días cuando corresponde, en lugar de ocultarlos y dejar solo las horas dentro del día. El porcentaje muestra dos decimales para que el avance inicial sea visible. El indicador tiene un tooltip corto y el diagnóstico completo se abre al pulsarlo.
- Alcance semántico configurable: Todo conserva la selección anterior; Documentos omite archivos de código/datos del plan nuevo. Cambia el alcance tras detener la tarea y vuelve a Indexar por significado. Los fragmentos guardados se reutilizan; no borra tus archivos ni índices completados.
- Favoritos automáticos por frecuencia y recencia de aperturas hechas desde Scout, después de al menos dos usos. Usa también los contadores previos para apps. No observa todo lo que haces en Windows. Aprende localmente, sin LLM adicional; no asigna atajos por sí solo ni incluye comandos de energía. Puedes ocultar una sugerencia desde Acciones, fijarla manualmente o desactivar la opción en Apariencia y atajo. Los favoritos fijados se conservan.
- Acciones: foco diferido en el buscador, aislamiento del teclado del lanzador y filtro por palabras/acento, incluyendo palabras en distinto orden. Indica cuando no hay coincidencias.
- Marco: se retiró WindowChrome del lanzador y el color de título que aplicaba el tema global a la ventana sin bordes. Ahora se usa área cliente completa con redimensionamiento por los bordes y una sola línea WPF. El cristal conserva texto/controles opacos y usa oscurecimiento 30–85% (50% para ajustes nuevos), con fondo sólido en sistemas incompatibles.

## Actualización y GPU

1. Sal de Scout desde la bandeja, extrae el ZIP completo y abre Instalar_Scout.vbs.
2. Instala/actualiza Scout. Si tienes una NVIDIA compatible, con Scout todavía cerrado pulsa Preparar GPU NVIDIA. Puede descargar varios GB y tarda según tu conexión.
3. Abre Scout. En Apariencia y atajo elige Auto y, si quieres omitir código, el alcance Documentos.
4. Ejecuta Indexar por significado para continuar. En Progreso y diagnóstico se muestra el dispositivo elegido por el worker y las tarjetas que detecta Windows. Un dispositivo CPU no se presenta como GPU activa.

No necesitas reinstalar la semántica si vas a seguir en CPU. Para volver de CUDA a los paquetes CPU, usa Preparar semantica. Si falla CUDA, la comprobación y el registro indican el problema; no garantiza compatibilidad con todas las NVIDIA.

Requiere Windows 10 build 19041 o posterior, x64; el cristal necesita Windows 11 build 22621 o posterior y Efectos de transparencia activados. El icono no cambia en esta entrega.

## Comprobación

81 comprobaciones del núcleo, 25 del instalador y 8 de política/fallback de dispositivo con capacidades simuladas. Integración real del modelo en CPU aprobada otra vez. El marco, WPF, el renderizador PDF de Windows, teclado del popup y GPU real necesitan prueba nativa en Windows. No se presenta la compilación como verificación visual.

## Guía anterior (0.7)

## Actualizar / instalar

1. Sal de Scout desde su bandeja. Cerrar la ventana solo lo oculta.
2. Extrae el ZIP completo en una carpeta nueva.
3. Abre **Instalar_Scout.vbs** y elige **Instalar / actualizar Scout**. El asistente muestra etapas y detalles desplegables, sin una consola CMD como interfaz normal.
4. Al finalizar, pulsa **Abrir Scout**. Ajustes, carpetas, favoritos, índices y caché se conservan en `%LOCALAPPDATA%\Scout`.

Los CMD habituales también abren el asistente. Si Windows Script Host está deshabilitado en tu equipo, `INSTALAR_TECNICO.cmd` conserva una alternativa con registro en consola. El paquete sigue siendo una versión de desarrollo sin firma; la ventana gráfica no elimina avisos SmartScreen. El asistente no es todavía un MSI/MSIX firmado.

La instalación normal prepara .NET Desktop Runtime 10 x64 y WebView2 mediante WinGet si faltan. Windows puede pedir autorización para esas dependencias. Los registros quedan en `%LOCALAPPDATA%\Scout\setup-logs`. No cierres instaladores de dependencias por la fuerza.

## Favoritos y navegación

- **Ctrl + Alt + Espacio** abre/oculta Scout por defecto; puedes elegir otra combinación.
- **Todo / Favoritos / Apps / Archivos / Sistema / Internet / Semántica** filtra los resultados.
- Selecciona un resultado y abre **Acciones / Ctrl K → Fijar en favoritos**. Allí podrás editarlo o quitarlo posteriormente.
- **Opciones → Gestionar favoritos** permite añadir archivos, carpetas y comandos, renombrar, asignar alias o atajo global, reordenar y eliminar. Los alias exactos tienen prioridad; sus prefijos también se reconocen. Los atajos ocupados se rechazan y se conserva la asignación anterior.
- **Enter** abre o ejecuta el resultado; las acciones destructivas mantienen confirmación.
- **Ctrl + Espacio** abre/cierra la vista previa. **Espacio** también sirve cuando el foco está en la lista de resultados; dentro del buscador sigue escribiendo un espacio. También está en Acciones.
- **Escape / Volver** cierra la vista previa. Mostrar un archivo no ejecuta su código.

## Vista previa, incluido vídeo

Texto y código de lectura limitada, imágenes y texto previamente extraído de PDF/DOCX/ODT. En resultados semánticos se añade el fragmento coincidente. La previsualización de documentos no es todavía un visor visual de páginas PDF.

Vídeo/audio local con reproducción/pausa, búsqueda de posición, tiempo y silencio. No se reproduce automáticamente. Los formatos disponibles dependen de los códecs de Windows; MKV/WebM/MOV no están garantizados. Ocultar/cerrar Scout detiene la vista previa. La vista previa de vídeo **no implica búsqueda semántica dentro del vídeo**: el modelo sigue trabajando solo sobre texto/código extraído.

## Semántica: progreso y Python

Si ya instalaste el módulo y funciona, no necesitas reinstalarlo. Si falta, usa **Preparar semántica** en el asistente; después actívalo en **Apariencia y atajo** y usa **Indexar por significado**. La primera tarea descarga el modelo fijado en `semantic/model-lock.json`; no lo carga la instalación normal.

**Opciones / bandeja → Progreso y diagnóstico** o doble clic en el texto del pie muestra etapa, archivos elegibles, fragmentos, transcurrido, velocidad y restante estimado cuando hay mediciones. El primer lote no se usa para estimar porque puede incluir descarga y carga. No se inventa un porcentaje de descarga del modelo. El último mensaje técnico puede mostrar actividad de sus bibliotecas.

**Pausar** espera al límite del lote; **Reanudar** continúa; **Detener** conserva documentos completos y fragmentos guardados. Tras cerrar Scout, **Indexar por significado** retoma lo pendiente si no cambió el documento/modelo. Las consultas pueden usar documentos terminados mientras el índice cede entre lotes. Los incompletos no aparecen hasta guardarse completos.

Modos **Economico / Equilibrado**: dos/cuatro hilos CPU y lotes uno/cuatro. El ajuste de hilos se aplica al volver a cargar el modelo. No es un límite duro de RAM. Tras inactividad se libera el modelo; también al salir. No se suben tus documentos para inferencia.

Scout usa Python para el módulo semántico. Windows puede mostrar intérprete/arrancador como procesos separados. Diagnóstico identifica el PID iniciado por Scout y consulta su árbol de hijos, rutas y memoria; eso permite contrastarlo con el Administrador de tareas. No atribuyas todos los procesos Python a Scout ni los cierres en conjunto.

## Windows, apariencia y carpetas

- 46 accesos adicionales a páginas de Windows: busca transparencia, barra de tareas, micrófono, actualizaciones, etc. No todas las páginas existen en todos los equipos/versiones. Los accesos abren ajustes; no cambian silenciosamente su valor.
- **Usar Windows sola para abrir Scout** es experimental y está desactivado inicialmente. Mantiene el atajo habitual, las combinaciones y el clic en Inicio. Para probarlo, desactiva primero el reemplazo de Inicio de Raycast u otro remapeador. Desactivar la opción/salir retira el manejo de Scout. Requiere prueba en Windows.
- **Iniciar con Windows**, monitor de apertura y tamaño/posición recordados son configurables.
- **Cristal experimental** respeta transparencia del sistema/alto contraste y usa fondo sólido si no es compatible. Se ajustó WindowChrome para conservar el efecto y se redujo la capa oscura. Diagnóstico indica el estado solicitado; hace falta comprobar el aspecto en tu Windows real.
- **Carpetas de proyectos** tiene pestañas para raíces y exclusiones. Excluir no borra los archivos. Las dependencias, compilaciones, ocultos y enlaces se omiten según reglas del índice.
- **Duo / Orbita / Nodo** son propuestas de identidad propias y seleccionables junto a las anteriores. Los SVG están incluidos. No se impone una elección ni se fija otra identidad del ejecutable antes de elegir.

## Google integrado

`web: consulta` o modo Internet. Volver a Scout y Atrás son acciones distintas; Atrás queda desactivado sin historial. Google puede bloquear el acceso a cuentas dentro de WebView2; usa el botón de navegador habitual si necesitas tu sesión. No se copian cookies de Chrome/Edge ni se intenta evitar ese bloqueo.

## Validación y desarrollo

Lee `docs/VALIDACION.md` y `docs/CAMBIOS_0_6.md`: distinguen comprobaciones ejecutadas de pruebas pendientes en Windows. Ejecutable dependiente de Desktop Runtime 10: `app/Scout.exe`. Código en `src`; compilación con SDK 10 y `COMPILAR.ps1`. Pruebas del núcleo y prueba de inferencia real incluidas.
