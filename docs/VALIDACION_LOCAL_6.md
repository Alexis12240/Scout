# Candidata local 6 — icono, cristal y tecla Windows

## Evidencia y cambios

- La candidata 5 en ejecución (PID 27312) devolvió DWM backdrop tipo 3 con resultado 0, pero composición de área no cliente 0. Ajustes vivos: UseBackdrop=true, BackdropTint=30, EnableTransparency=1. No era una preferencia de cristal desactivada.
- WindowMaterial habilita explícitamente la composición NC (DWMNCRP_ENABLED), limpia el destino WPF antes de extender el cristal y aplicar Acrylic. No fuerza un recálculo de marco después de aplicar el efecto. Comparte el tratamiento con los diálogos y registra el tipo real solicitado/aceptado y composición NC. Windows sigue controlando sus condiciones de degradación visual.
- La bandeja usa una ventana WPF normal sin botón de tarea, con las mismas acciones y estilo de elementos. Sustituye el Popup por capas, que no admite este tratamiento DWM. Cierra con Escape, clic fuera o acción; se acota al área de trabajo junto al cursor.
- La identidad de tarea se asigna después de sus metadatos de relanzamiento, como exige Shell. Los iconos nativos se vuelven a aplicar después de la inicialización WPF. Se actualizan los accesos que apuntan al ejecutable actual o a la ruta oficial instalada conocida; no se cambia su destino. Antes de modificar un icono se conserva la primera copia del acceso en datos/brand/shortcut-backups. No se borra la caché global ni se reinicia Explorer. Funciona para todos los colores de los recursos.
- WindowsKey instala teclado/ratón y su ciclo de mensajes en un hilo dedicado. El hilo de interfaz solo recibe la acción de mostrar/ocultar. Cambios de sesión reinician el estado y reinstalan los hooks; Dispose termina y libera el hilo. Un fallo inicial no desactiva permanentemente la preferencia del usuario. El atajo alternativo continúa disponible.

## Verificación

- 145 comprobaciones generales aprobadas.
- Comprobaciones WPF de menú, arrastre, estado, halo y conservación de lista agrupada aprobadas.
- Nueva prueba nativa: tres ciclos de instalación, bombeo de mensajes sin bombear el hilo creador y liberación de hooks; no se generan entradas de teclado o ratón.
- Nueva prueba nativa en ventana oculta sin marco: activar/desactivar/reactivar Acrylic aprobado; al final DWM tipo 3 y composición NC 1.
- Publicación Release win-x64 de local-6 aprobada. La publicación elevada terminó sin advertencias; una ejecución previa encontró NU1900 en la consulta de vulnerabilidades de NuGet.
- tools/Inspect-ScoutWindow.ps1 consulta en modo lectura los valores nativos y los identificadores de icono para comparar la ventana ejecutada.
- Respaldo verificado antes del arranque: C:\Work\active\Scout\backups\2026-10-15_222356. Candidata 6 en ejecución, PID 14072. Consulta de su HWND (incluso oculto): backdrop 3, composición NC 1, ambas llamadas resultado 0 e iconos nativos pequeño/grande presentes. Los accesos de Escritorio e Inicio usan Scout-ShellViolet-E47B3C555A0E.ico y mantienen C:\Users\alexis\AppData\Local\Programs\Scout\Scout.exe como destino.

Los valores nativos y las pruebas fuera de pantalla no sustituyen la aceptación visual en la laptop. Falta comprobar barra de tareas con cambios de color, cristal en ventana activa/inactiva y modal, navegación del menú de bandeja y estabilidad de Windows sola durante indexación y tras bloqueo/desbloqueo. No se cambia el motor semántico ni se migra la instalación cotidiana en esta tanda.

Referencias: [Microsoft Shell AppUserModelID](https://learn.microsoft.com/en-us/windows/win32/shell/appids), [LowLevelKeyboardProc](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/legacy/ms644985(v=vs.85)), [implementación WPF de fondo nativo](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Appearance/WindowBackdropManager.cs).
