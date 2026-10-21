# Desarrollo local de Scout

> Flujo histórico del inicio del desarrollo. Para CORE01 seguir [Estado actual](ESTADO_ACTUAL.md) y el LEEME principal. Las versiones publicadas se trasladaron a `C:\Work\active\Scout\archivo\versiones-publicadas`; la candidata y los perfiles actuales difieren de este corte.

## Carpetas

- Desarrollo: `C:\Work\active\Scout\Scout-dev`.
- Entrega original conservada: `C:\Work\active\Scout\Scout_Windows_v0_11_1\Scout` y su ZIP.
- Instalación cotidiana: `C:\Users\alexis\AppData\Local\Programs\Scout`.
- Datos reales: `C:\Users\alexis\AppData\Local\Scout`.

El commit inicial de este repositorio registra las fuentes de la entrega 0.11.1. Los ejecutables publicados, bin y obj quedan fuera de Git.

## Ciclo de trabajo

1. Mantener Scout instalado abierto durante edición y compilación. Trabajar únicamente en Scout-dev y revisar el diff.
2. Ejecutar las comprobaciones pertinentes y publicar con COMPILAR.ps1. La salida está en Scout-dev\app; compilar no la inicia ni instala.
3. Para probar la candidata, salir del Scout instalado desde la bandeja. Ocultar la ventana no basta: ambas versiones usan el mismo mutex Local\Scout.Desktop.v01.
4. Confirmar cierre del proceso y del motor Python. No forzar el cierre mientras hay escrituras salvo necesidad diagnosticada.
5. Antes de probar con datos reales, hacer respaldo fechado de configuración y bases con los procesos cerrados, incluyendo archivos WAL y SHM que permanezcan. No copiar una base activa como si fuera un respaldo consistente.
6. Abrir una sola versión. La candidata usa actualmente los mismos datos de usuario; una carpeta de ejecutables distinta no aísla configuración ni índices. Una sesión aislada requerirá preparar explícitamente esa capacidad.
7. Verificar clic, teclado, Escape, cierre del menú y recuperación de barra compacta. Separar resultados automáticos de validación visual y de gestos físicos del touchpad.
8. Salir de la candidata y volver a la instalada si hay una regresión. Si cambió el formato de datos, revisar compatibilidad antes de volver a la versión anterior.
9. Actualizar la instalación cotidiana después de validar. Conservar el entorno CUDA, modelos y checkpoints existentes.

## Primer bloque previsto

Menú Opciones con altura ajustada; atajo principal y alternativo según estado real; búsqueda sin medición claramente indicada; RAM del árbol del motor. La optimización de lotes GPU requiere medición posterior.
