# Validación de Scout 0.1

Fecha: 14 de octubre de 2026 UTC (13 de octubre en Cancún).

## Compilación

- SDK: .NET 10.0.402 sobre Linux x64.
- Destino: `net10.0-windows`, publicación `win-x64`, dependiente de .NET Desktop Runtime 10.
- Compilación final: **0 errores, 0 advertencias**.
- Se generó `app/Scout.exe`, un ejecutable Windows GUI x64, junto a sus bibliotecas.
- XAML y proyectos XML validados; compilación WPF de los recursos completada.
- La restauración de paquetes no informó advertencias de vulnerabilidades tras actualizar SQLitePCLRaw.

## Pruebas ejecutadas

18 comprobaciones funcionales del núcleo, todas aprobadas:

1. Omisión de dependencias y archivos ocultos.
2. Búsqueda de contenido sin distinguir acentos.
3. Consulta por prefijos de código.
4. Filtro por proyecto.
5. Conversión segura de puntuación a consultas FTS.
6. Persistencia al reabrir el índice.
7. Archivos sin cambios no se vuelven a extraer.
8. Actualización elimina contenido viejo del índice de búsqueda.
9. Reconciliación de archivos renombrados.
10. Retiro del índice de archivos eliminados.
11. Cancelación de indexación.
12. Quitar una carpeta del índice no modifica sus archivos.
13. Extracción DOCX.
14. Un documento ilegible sigue disponible por nombre.
15. Una carpeta temporalmente desconectada conserva el índice.
16. Extracción de texto PDF.
17. Codificación de consultas de Google.
18. Permitir solo HTTP/HTTPS en navegación web.

La prueba de rendimiento añade una comprobación más: la consulta encuentra el archivo esperado entre 2.000 archivos.

## Medición local ilustrativa

Colección sintética: 2.000 archivos Python pequeños, almacenamiento local del entorno de construcción, sin PDF extensos ni OCR.

| Operación | Tiempo |
|---|---:|
| Primer índice | 1.483 s |
| Recorrido de metadatos sin cambios | 0.058 s |
| Consulta de un identificador | 0.651 ms |

Estas cifras **no predicen el rendimiento de la laptop del usuario**. Documentos largos, HDD, antivirus y discos de red pueden cambiar sustancialmente los tiempos. No se midió consumo de memoria en Windows.

## Pendiente de validación en Windows

Este entorno no permite ejecutar WPF. No se han verificado visualmente la interfaz, el instalador PowerShell, el icono de bandeja, el atajo global, la apertura de aplicaciones ni el visor real. La compilación y las pruebas del núcleo no sustituyen esa validación.

Tampoco se ejecutaron apagados/reinicios. Las acciones están implementadas con confirmación y sin forzar el cierre de aplicaciones, pero no se probaron en este entorno.

El inicio de sesión Google dentro del visor es una posibilidad a comprobar, no una función garantizada. No se falsea el agente del navegador ni se trasladan cookies del navegador externo.

## Primera prueba recomendada

1. Instalar con `INSTALAR.cmd` y comprobar que abre la ventana.
2. Añadir una carpeta pequeña real de IGNIS y dejar terminar el índice.
3. Buscar un nombre de archivo y luego un identificador que exista en el código.
4. Verificar el filtro por proyecto y Mostrar ubicación.
5. Abrir una aplicación y comprobar Ctrl+Alt+Espacio.
6. Buscar `web: controlador PID` y comprobar navegación integrada.
7. Cerrar y reabrir Scout; confirmar que conserva carpetas e índice.
8. Modificar un archivo de prueba y verificar su actualización automática.

Los resultados completos de las pruebas y compilación se adjuntan en esta carpeta.
