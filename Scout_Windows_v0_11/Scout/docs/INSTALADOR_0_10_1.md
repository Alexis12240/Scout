# Parche del instalador 0.10.1

El asistente de Scout 0.10 podía abrir PowerShell de 32 bits desde NSIS x86 y consultar ProgramFiles del proceso, omitiendo la instalación x64 de .NET. Al intentar instalarla, WinGet encontraba el paquete ya instalado y devolvía que no había actualizaciones. El script interpretaba el código no cero como fallo sin comprobar de nuevo el requisito.

Correcciones:

- El wizard y su desinstalador invocan PowerShell nativo mediante Sysnative.
- La detección consulta ProgramW6432, DOTNET_ROOT_X64 y el registro x64, además de la ruta estándar.
- Comprueba la arquitectura AMD64 del host dotnet y su lista real de runtimes: .NETCore o x86 por sí solos no satisfacen WPF x64.
- Después de WinGet vuelve a comprobar el estado. Un código no cero no bloquea si el requisito ya está disponible; un código cero tampoco se acepta si sigue faltando.
- WebView2 consulta explícitamente ambas vistas del registro y también se comprueba de nuevo después de instalar.
- No se fuerzan actualizaciones ni reinstalaciones cuando los requisitos ya están disponibles.

Verificación: 14 pruebas nuevas de detección/decisión aprobadas y 35 comprobaciones del instalador aprobadas. NSIS compila con advertencias tratadas como error. La prueba simula el retorno sin actualizaciones y verifica tanto x86 como x64 a partir de cabeceras PE; no ejecuta Windows ni WinGet en este entorno Linux. La ejecución nativa del instalador sigue pendiente.

La aplicación y todos los archivos de app/ son idénticos al paquete Scout 0.10 anterior (comparación SHA256 aprobada). Solo se cambia el instalador y su código/pruebas/documentación. Windows muestra la versión de aplicación 0.10.0; el archivo ScoutSetup-0.10.1.exe identifica el parche del asistente.

Uso: cerrar Scout desde la bandeja, extraer el paquete completo y ejecutar ScoutSetup-0.10.1.exe. Mantener «Actualizar solo Scout; conservar semántica sin cambios» si CUDA ya funciona. Los datos y el entorno semántico se conservan.
