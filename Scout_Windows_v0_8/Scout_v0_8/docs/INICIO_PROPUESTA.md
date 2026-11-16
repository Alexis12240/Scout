# Comportamiento propuesto: Windows sola abre Scout

Estado: especificación para la siguiente implementación. Scout 0.4.1 no intercepta la tecla Windows; mantiene el atajo configurable de combinaciones.

La opción se llamará «Usar Windows para abrir Scout» y estará desactivada por defecto durante las pruebas.

| Acción | Resultado previsto |
| --- | --- |
| Pulsar y soltar Windows sola | Mostrar Scout; ocultarlo si ya tiene el foco |
| Usar Windows con otra tecla | Dejar funcionar la combinación de Windows; no abrir Scout |
| Mantener Windows pulsada | No alternar Scout repetidamente; decidir al soltar |
| Hacer clic en el botón Inicio de la barra de tareas | Abrir el Inicio original de Windows |
| Pulsar Ctrl + Alt + Espacio | Mantener disponible el atajo alternativo mientras se prueba |
| Desactivar la opción o salir de Scout | Restaurar inmediatamente el comportamiento normal de Windows |

No se propone reemplazar Explorer ni modificar de forma permanente el registro para cambiar Inicio. El manejo de la tecla existirá solamente mientras Scout esté ejecutándose.

Debe verificarse en Windows real el tap frente a combinaciones, repetición, teclados con Windows izquierda/derecha, cambios de foco, pantalla bloqueada y convivencia con otros remapeadores. Las pulsaciones combinadas no deben activar Scout ni producir eventos atascados. El tratamiento del teclado requiere una implementación específica; RegisterHotKey no es el mecanismo para detectar una pulsación aislada de modificador.
