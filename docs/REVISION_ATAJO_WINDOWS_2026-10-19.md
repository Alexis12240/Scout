# Scout: fallo de la tecla Windows — 19 de octubre de 2026

Estado: corrección aplicada después de que el usuario salió de Scout. Los 34 archivos coinciden por SHA-256 con la publicación probada. Binario actual: A0F09A51DDB5D153. No se modificaron preferencias, índices ni modelos. Falta la prueba física de Windows sola; aplicar el binario no certifica que el incidente original esté resuelto.

## Evidencia

La captura muestra Inicio de Windows por delante de Scout. La preferencia real `UseWindowsKey` está activada y el proceso corresponde a la candidata de desarrollo. Por tanto, no se atribuye el fallo a haber desactivado esa opción o a ausencia del proceso. La captura no registra la secuencia del teclado ni la recepción del hook y no permite identificar la causa exacta.

## Defecto confirmado en el código

La captura de una pulsación aislada ejecutaba, en el mismo bloque try, el envío de una tecla auxiliar para evitar Inicio y la solicitud de mostrar/ocultar Scout. Si `SendInput` rechazaba la tecla auxiliar, una excepción impedía solicitar Scout y se ignoraba silenciosamente. Esto puede producir el síntoma, pero no hay evidencia de que ocurriera en la sesión de la captura.

La corrección separa ambas operaciones: se solicita Scout aunque falle la tecla auxiliar. Registra contadores de eventos de teclado, eventos Windows, pulsaciones aisladas y fallos por operación, sin guardar valores de las teclas, consultas ni texto. El diagnóstico ya no presenta un hilo/handle existente como certificación de recepción de eventos. No se cambia la política de ignorar entradas inyectadas ni la lógica de combinaciones Windows; todavía no se implementa una reparación automática de hooks retirados silenciosamente.

Microsoft documenta que [Windows puede retirar silenciosamente un hook que excede su plazo](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc). Esa es otra posibilidad, no una conclusión sobre esta captura. Los contadores permitirán distinguir ausencia de recepción, ausencia de pulsación aislada y fallo al solicitar la ventana. Solicitarla en el Dispatcher tampoco certifica que haya llegado al primer píxel.

## Comprobaciones

Seis PASS: tres ciclos reales de instalación/bombeo/liberación del hook en hilo dedicado (agrupados en una comprobación), fallo controlado de la tecla auxiliar sin perder activación, error de solicitud aislado/contado, y regresiones de fondo y bandeja. Se usaron delegates controlados; no se generó entrada de teclado/ratón y no se certifica aquí una pulsación física. Compilación y publicación correctas. Metadatos de vulnerabilidad NuGet no disponibles (NU1900); no se declara auditoría de dependencias completada.

El patch pasó comprobación contra la copia previa de los tres archivos. No se modificó ningún índice, modelo, instalación cotidiana o preferencia. El manifiesto distingue hashes preparados de la candidata activa.

## Prueba manual después de aplicar

Con Scout en segundo plano: pulsar Windows sola y comprobar apertura de Scout, probar de nuevo para ocultar; verificar Windows+E, Windows+D y Ctrl+Alt+Espacio. Si aparece Inicio en lugar de Scout, copiar el nuevo diagnóstico tras la pulsación para comparar contadores, evitando inferir el estado del hook solo por su hilo.
