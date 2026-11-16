# Scout 0.5

## PowerShell

Windows PowerShell (powershell.exe) y PowerShell 7 (pwsh.exe) son aplicaciones distintas. La entrada clásica se conserva con su nombre. Si se encuentra pwsh estable, se añade PowerShell 7 y se prioriza en sugerencias/búsquedas relacionadas; también responde a pwsh. Se buscan las ubicaciones estándar, PATH y el alias de WindowsApps, evitando rutas preview. No se busca el ejecutable en el directorio de trabajo.

Abrir terminal ejecuta pwsh si está disponible, o Windows PowerShell si falta. La carpeta inicial solicitada es el perfil del usuario, no la instalación de Scout. Perfiles/scripts del usuario y accesos directos con ajustes propios pueden cambiar esa carpeta posteriormente.

## Interfaz

Acciones y Opciones ya no comparten la lista larga. El panel de Acciones contiene lo relativo al resultado y un enlace a Opciones. Los paneles tienen filtro de texto, grupos, iconos Lucide, selección con flechas, Enter para ejecutar y Escape/clic fuera para cerrar. Cancelar tarea/liberar modelo solo aparecen cuando corresponden.

Cabecera/filas más compactas, insignias de teclado en el pie, bordes redondeados del selector y animación de entrada breve del panel. Se ajusta el suavizado de la rueda; respeta la desactivación de animaciones del sistema. Se corrige la conversión SVG: cada trazado tiene su origen independiente, evitando que el segundo trazo relativo de la cruz se desplace.

Lucide es la preferencia inicial. Los nuevos iconos de menú son Lucide; el selector Lucide/Tabler se mantiene para los seis controles principales.

## Identidad y cristal

Destello ShellCyan y ShellViolet usan azul profundo, azul luminoso y acento cian/violeta inspirados en PowerShell, sin copiar su marca. SVG/PNG/ICO incluidos. Nueva instalación: Destello ShellCyan; configuraciones existentes conservan su selección. El ejecutable y accesos creados al instalar llevan el nuevo Destello ShellCyan. Cabecera, ventana y bandeja siguen el color seleccionado.

Cristal experimental es opcional y está desactivado inicialmente. Usa el fondo Acrylic del sistema DWM en Windows 11 build 22621 o posterior, con tintado oscuro y contenido opaco. El panel emergente usa su propio fondo oscuro. No se reduce la opacidad de toda la ventana ni del texto. Versiones anteriores/alto contraste/fallo de API mantienen el fondo sólido. El sistema puede limitar el efecto por sus ajustes; requiere validación en Windows.

## Continuidad

La instalación y búsqueda semántica opcional se conservan. No hay que reinstalar dependencias si ya funcionan. La firma queda para distribución. El comportamiento de Inicio propuesto fue aceptado; la interceptación de Windows sola todavía no está incluida.

Fuentes oficiales:
- https://learn.microsoft.com/powershell/scripting/install/install-powershell-on-windows
- https://learn.microsoft.com/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type
- https://github.com/lucide-icons/lucide
