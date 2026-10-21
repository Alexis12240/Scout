# Corrección del inicio automático y comprobación del perfil

El inicio de sesión de Windows apuntaba a `candidates/local-7/Scout.exe --background`. Por autorización del usuario se sustituyó únicamente el valor Scout de HKCU Run por `"C:\Work\active\Scout\Scout-dev\candidates\core01\Scout.exe" --background`.

El perfil habitual permanece en `%LOCALAPPDATA%\Scout`. La candidata aislada de `tools/Start-Core01.ps1` sigue siendo una herramienta explícita de pruebas; no se mezclaron sus índices o preferencias con el perfil habitual. No se alteraron los modelos ni se ordenó una reconstrucción de índices.

Se respaldaron el valor anterior del inicio automático, las preferencias y WindowPolicy.cs en `.evaluation/repair-startup-2026-10-21/`. La apariencia y las raíces de búsqueda conservaron los valores guardados antes de la reparación.

Correcciones de código:

- El comando de inicio conserva `--data-directory` cuando se configura desde un perfil alternativo, incluyendo espacios y barras finales en las rutas.
- Desactivar el inicio de un perfil solo elimina su propio comando; no elimina el del perfil habitual desde una prueba aislada.
- El diagnóstico muestra la versión real del ensamblado, el ejecutable y la carpeta del perfil, en lugar de una etiqueta antigua fija.

Verificación física: CORE01 arrancó con el perfil habitual; el diagnóstico abrió el índice guardado y mostró `Acrylic aceptado · DWM tipo 3 · composición NC 1 · tinte 31%`. Se conservan `UseBackdrop=true`, `UseWindowsKey=true` y `StartWithWindows=true`. El servicio NTFS está en ejecución y configurado como automático. Esta comprobación confirma el estado de DWM, no la intensidad visual percibida de la transparencia en todas las condiciones de Windows.

La aplicación se compila/publica en la misma candidata y se regenera el instalador. El siguiente inicio de sesión usará el registro corregido; no se reinició ni se cerró la sesión del usuario para verificarlo.
