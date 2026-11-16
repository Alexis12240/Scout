# Scout 0.4.1

## Instalación semántica

El registro del usuario termina con SyntaxError en `print(Dependencias`, después de que pip confirma instaladas las dependencias. El comando de comprobación estaba embebido en `python -c` y sus comillas internas no sobrevivieron al paso por Windows PowerShell.

La comprobación se mueve a `semantic/verify_runtime.py`, ejecutado como archivo. Comprueba PyTorch, torchvision, Sentence Transformers, Transformers, Pillow y el import del procesador EmbeddingGemma 2 sin cargar ni descargar los pesos. Los errores reales conservan el tipo y el mensaje.

`VERIFICAR_SEMANTICA.cmd` permite repetir únicamente esa comprobación usando el entorno existente. No reinstala ni elimina dependencias. El instalador también usa el mismo archivo para comprobarlas al terminar.

## Menú de bandeja

Se sustituye ContextMenuStrip de WinForms por el ContextMenu WPF con el estilo oscuro de Scout: cabecera de marca, iconos, opciones de apariencia/carpetas/índice, herramientas semánticas, versión y salida. Permite cerrar Scout, acceder a preferencias y abrir la ventana cuando está oculta.

## Inicio y SmartScreen

`INICIO_PROPUESTA.md` define la opción de Windows sola y sus límites. La interceptación no está implementada en este parche.

Scout sigue sin firma digital de editor. No se modifica ni desactiva SmartScreen. Una firma válida identifica al editor, pero no garantiza la ausencia inmediata de avisos de reputación.
