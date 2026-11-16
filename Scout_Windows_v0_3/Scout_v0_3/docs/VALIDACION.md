# Validación de Scout 0.3

## Entorno y alcance

Construido el 14 de octubre de 2026 con .NET SDK 10.0.402 sobre Linux x64. Destino `net10.0-windows`, publicación `win-x64`, dependiente de .NET Desktop Runtime 10.

La compilación incluye recursos XAML, iconos y ejecutable Windows. **No se ejecuta WPF en este entorno**: no hay validación visual del rediseño ni prueba real de audio, brillo, apagado, cierres de apps, atajo o visor. No se afirma paridad completa con Raycast.

## Pruebas automatizadas

35 comprobaciones aprobadas. Incluyen las 18 de la versión inicial (indexación, extracción, persistencia, filtros, renombres, borrados, cancelación y consulta web) y:

- MATLAB antes que sus utilidades de activación/desactivación.
- Coincidencias exactas antes que prefijos.
- Ranking sin distinguir acentos.
- Exclusión de apps sin coincidencia.
- Frecuencia de uso en sugerencias.
- Alias en inglés para comandos.
- IDs del catálogo únicos y cobertura superior a 40 comandos.
- Confirmación declarada en comandos que cierran sesión/ventanas o reinician/apagan.
- Lectura de ajustes de Scout 0.1 conservando raíces y agregando campos nuevos por defecto.

Las pruebas del catálogo verifican las decisiones del software, no los efectos físicos de las APIs de Windows.

## Verificación de actualización

La ubicación y esquema del índice se conservan. El nuevo modelo acepta el JSON de configuración anterior sin borrar raíces. El instalador exige que Scout esté cerrado, actualiza el mismo directorio del perfil y renueva los iconos de los accesos.

## Primera prueba en Windows

1. Salir de Scout 0.1 desde la bandeja y ejecutar el instalador nuevo.
2. Confirmar el icono propio, fondo oscuro completo y filas compactas.
3. Buscar `matlab`: comprobar prioridad y apertura de MATLAB frente a utilidades.
4. Buscar un archivo ya indexado; confirmar que las raíces anteriores siguen presentes.
5. Probar Ctrl+K, copiar ruta y mostrar ubicación.
6. Buscar `web: controlador PID`: debe cambiar el panel dentro de la misma ventana.
7. Volver con «← Scout» y comprobar que conserva consulta y resultados.
8. Probar volumen, silencio y Mostrar escritorio; brillo solo en hardware compatible.
9. Invocar desde una app de prueba y verificar solicitud de cierre de la ventana anterior, sin usar documentos sin guardar.

El bloqueo de inicio de sesión Google lo confirmó el usuario en la versión 0.1. Esta actualización no lo sortea. «Mi navegador» abre la página afuera por decisión explícita; no autentica el visor.

Logs completos: `PRUEBAS.txt` y `COMPILACION.txt`.

## Comprobaciones adicionales de 0.3

Se verificó la consulta por extensión sin coincidencias de contenido y respetando la carpeta raíz, el mapeo de modificadores de atajos, el rechazo de Windows sola/F12 y la compatibilidad del JSON anterior con los ajustes nuevos.

El paquete incluye tres TTF estáticas de Inter y su licencia; los recursos se compilan en la aplicación. La inspección de capturas corresponde a la versión que proporcionó el usuario, no a una ejecución de 0.3.

Pendiente en Windows: extracción a 48 px sin overlay en cada proveedor de iconos, animación con ratón/trackpad, DPI mixto de varios monitores, arrastre, registro de atajos y controles nuevos de WebView2. No se ha probado ninguna sustitución de la tecla Windows sola, pues no está implementada.
