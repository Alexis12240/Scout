# Scout 0.7 · Windows x64

Lanzador de Windows con barra compacta, favoritos, vista previa, Google integrado y búsqueda semántica local opcional.

## Cambios de esta versión

- Barra compacta al abrir con la consulta vacía en Todo. Al escribir se despliegan resultados. Pulsa ↓ o Enter para ver sugerencias; Escape limpia la consulta y vuelve a la barra, y otro Escape la oculta. Puedes desactivarla en Apariencia y atajo. Se conserva la altura de la vista ampliada.
- Indicador de progreso junto a la búsqueda: porcentaje de fragmentos procesados cuando existe un total medible, o etapa de preparación/carga. Pulsa el indicador para abrir detalles, estimación y controles. No representa un porcentaje de descarga del modelo.
- Apps desde Inicio, Escritorio y el catálogo shell:AppsFolder de Windows. Cambios de accesos directos se revisan tras unos segundos, al abrir Scout se vuelve a comprobar y hay revisión periódica mientras está visible. Ya no depende solo de la lista inicial. Las apps sin registro en Windows ni accesos directos pueden requerir fijarlas manualmente.
- «windows settings», «configuración de Windows» y «ajustes de Windows» muestran el catálogo de ajustes sin mezclar archivos de código.
- El cristal se aplica al guardar y permite reducir el oscurecimiento. Requiere Windows 11 22H2 o posterior, alto contraste desactivado y Efectos de transparencia activados en Windows. Conserva tu elección previa de fondo sólido/cristal.
- Incluye la corrección 0.6.1 del resultado final del instalador. La identidad/icono no cambia en esta entrega.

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
