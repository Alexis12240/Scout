# Cambios de Scout 0.2

A partir de las capturas que proporcionó el usuario:

1. **Lanzador Scout — jerarquía anterior deficiente.** La captura muestra botones de indexación sobre la búsqueda, filas muy altas y fondo blanco. El rediseño coloca la búsqueda primero, usa filas de 46 unidades y mueve la indexación al engrane. Aplica explícitamente el estilo a las ventanas derivadas de WPF para corregir el fondo.
2. **Resultados — prioridad anterior incorrecta.** «Activate MATLAB» aparece antes que MATLAB. El ranking ahora pondera coincidencia exacta/prefijo y penaliza utilidades de mantenimiento; las pruebas comprueban que MATLAB gana a Activate y Deactivate. Se incorporan iconos de Windows y frecuencia de uso.
3. **Acciones del sistema — cobertura anterior reducida.** Se amplía el catálogo a 45 comandos, incluyendo volumen por nivel, multimedia, escritorio, cierres solicitados y brillo compatible con WMI.
4. **Navegación — flujo anterior fragmentado.** La captura muestra dos ventanas Scout. Se elimina WebWindow y el visor pasa a un panel dentro de MainWindow. Volver restaura el lanzador sin descartar sus resultados.
5. **Autenticación — bloqueo confirmado por el usuario.** No se anuncia acceso a cuentas como compatible. Se ofrece abrir la página en el navegador habitual por elección explícita, sin trasladar su sesión al visor.
6. **Identidad — icono genérico anterior.** Se añade icono Scout propio al ejecutable, interfaz, bandeja y accesos; además se muestra el favicon del sitio en el visor.

Estos cambios están implementados y compilados. No son una afirmación de que se haya verificado visualmente el nuevo WPF en Windows. La inspección se basó en las capturas proporcionadas; el entorno de construcción es Linux.
