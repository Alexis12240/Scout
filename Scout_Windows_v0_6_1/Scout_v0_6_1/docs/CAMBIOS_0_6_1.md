# Scout 0.6.1 · Parche del instalador

La captura mostraba la etapa «Scout instalado» seguida de un mensaje de error sin motivo. El asistente consultaba directamente Process.ExitCode después de Start-Process; un valor no disponible se trataba como fallo.

- Cada operación escribe ahora su resultado de forma atómica en un archivo único junto a los registros.
- El asistente comprueba la operación y el código confirmado, completa la barra en caso de éxito y muestra el motivo en caso de error.
- Un resultado ausente, dañado o perteneciente a otra operación nunca se considera éxito.
- Los tres scripts declaran explícitamente el código de salida al terminar correctamente.
- Se conserva la aplicación 0.6 y todos sus binarios sin cambios. No es necesario reinstalar dependencias semánticas por este parche.

Validación: 21 comprobaciones ejecutadas con PowerShell 7.4.6 en Linux: análisis sintáctico de los seis scripts de la raíz, nueve ejecuciones aisladas del coordinador (tres operaciones con éxito/error/excepción) y seis casos del callback del asistente con controles simulados. Incluye rutas con espacios. La interfaz WPF y Windows PowerShell 5.1 no se han ejecutado en Windows en este entorno.
