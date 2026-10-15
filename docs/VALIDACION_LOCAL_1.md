# Candidata local 1: menú Opciones y diagnóstico

15 de octubre de 2026. Base: Scout 0.11.1. Ejecutable de prueba: `C:\Work\active\Scout\Scout-dev\app\Scout.exe`.

## Cambios

- Al abrir acciones desde la barra compacta, mantener ese estado y medir únicamente el cuerpo temporal del menú. No recuperar la altura de la lista de resultados ni sobrescribir su altura guardada.
- Usar el ancho interior de la barra para eliminar la columna vacía a la izquierda. Limitar el cuerpo del menú a 360 DIP y la lista a su espacio disponible; desplazar las acciones restantes.
- Ajustar altura al filtrar; repetir medición tras materializar las plantillas de grupos. Restaurar los límites originales al cerrar; omitir guardado de límites temporales. Cerrar también al desactivar la ventana.
- Diagnóstico con principal Windows cuando existe su manejador, alternativa con estado de registro y etiqueta de candidata local. Bandeja y estado del lanzador muestran el principal.
- Duraciones de búsqueda opcionales: un valor aún no medido aparece como pendiente, sin presentar cero como resultado.
- RAM del árbol del motor antes de RAM del lanzador, con hora de muestra. Marcar muestra parcial si falla la lectura de procesos/hijos o se alcanza el límite de recorrido.

## Verificado

- SDK .NET 10.0.402 disponible en Windows.
- 132 comprobaciones Core aprobadas.
- 33 comprobaciones incrementales aprobadas en esta ejecución; no se reutiliza el recuento histórico de la entrega.
- Comprobación de almacenamiento aprobada.
- 12 pruebas Python aprobadas.
- Publicación WPF Release win-x64 aprobada sin advertencias ni errores informados.
- Medición del XAML real fuera de pantalla: menú de 20 acciones 337,6 DIP; una acción 141,8 DIP; vacío 79,6 DIP. Altura de lista limitada y reducción al filtrar comprobadas. Render PNG inspeccionado.
- La herramienta de medición carga recursos y XAML sin eventos del código de la ventana; no inicia MainWindow, hooks, configuración ni índices. No verifica la integración de la ventana ni interacciones reales.

## Pendiente antes de actualizar la instalación

Salir del Scout instalado desde la bandeja; confirmar cierre de Scout y de sus trabajadores. Respaldar datos con procesos cerrados antes de iniciar la candidata, que usa los mismos datos. Probar Opciones con barra vacía, búsqueda del menú, Escape, clic fuera y cierre por botón; confirmar posición/tamaño originales y que la lista normal conserva su altura. Revisar atajos y diagnóstico con motor activo.

No se abrió la candidata con los datos reales. La instalación cotidiana permanece intacta. No se declara resuelto el borde blanco, Acrylic, pellizco PDF ni rendimiento GPU. No se modificaron modelos, bases, perfiles o checkpoints.

PowerShell bloqueó la ejecución directa de COMPILAR.ps1 por la política de scripts; se ejecutaron los comandos dotnet equivalentes sin cambiar esa política.
