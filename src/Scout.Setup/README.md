# Scout Setup integrado

Proyecto WPF .NET 10 derivado del diseño nativo aportado en el ZIP v3.5. El recorrido
productivo no incluye el sandbox ni el actualizador de demostración. Conserva Inter
con su licencia, geometrías/colores de Scout, animación, layout adaptable, PerMonitorV2 y
ajuste de texto accesible. Instalador y desinstalador son siempre oscuros, también con
Windows en claro; en contraste alto todos los colores vienen de Windows. Lo que comparten
(botones, tarjetas, interruptores) está en `SetupStyles.xaml` y sus colores en
`VisualComponents.cs`. Los únicos timers son tema/accesibilidad y animación; progreso proviene del motor, coalescido a un callback de UI pendiente.

Abrir `Scout.Setup.exe` directamente (detecta automáticamente `.\payload` o `..\payload`), o ejecutar:

```text
Scout.Setup.exe --payload C:\paquete\payload
Scout.Setup.exe --payload C:\paquete\payload\scout-package.json --destination C:\Users\usuario\AppData\Local\Programs\Scout
```

El manifiesto debe existir antes de instalar. El motor `Scout.Setup.Core` verifica los
archivos contra él, prepara staging, confirma y recupera operaciones interrumpidas.
El manifiesto aporta integridad relativa al paquete, no firma de editor autenticada.
Destino por usuario, separado de `%LOCALAPPDATA%\Scout` (datos/modelos). Un destino
legado no administrado se conserva: se propone `Programs\Scout.Native` si procede.

El panel mantiene mutex de la UI estándar, rechaza Scout/worker activos y no los mata.
Conserva ajustes existentes; sólo crea las preferencias de una instalación nueva.
Los accesos directos se publican sin reemplazar enlaces existentes. Inicio automático
se configura conforme a la preferencia guardada y no pisa entradas ajenas. Son pasos
posteriores al commit; un fallo de integración de Windows queda visible como pendiente,
no se disfraza como reversión del payload ya confirmado.

El núcleo NTFS se prepara tras verificar/confirmar el payload, ejecutando el modo
`Scout.exe --install-ntfs`; sólo ese modo solicita UAC para su servicio. Cancelar UAC
conserva la aplicación y muestra preparación pendiente. Tras retorno 0/1223 se publica
el recibo `ntfs-preparation.json` separado de preferencias; no prueba acceso al journal,
sólo evita repetir un intento automático. Scout verifica el journal al abrir.

El panel no descarga ejecutables, runtime ni modelos. Cada requisito pendiente sale en su
tarjeta, y «Ver detalles» abre dentro de la misma ventana los enlaces oficiales a
.NET Desktop Runtime y WebView2. Una distribución
self-contained de Scout no necesita un .NET Desktop Runtime global.

Cierre/cancelación drenan copia/rollback y preparación elevada. No se mata el proceso
privilegiado mientras modifica el servicio. La respuesta UAC depende del usuario y
no se promete cierre instantáneo con ese diálogo abierto.

La compilación cruzada comprueba C#/referencias, no una sesión gráfica WPF, COM .lnk,
Registro, elevación, DPI entre monitores ni instalación real Windows. Esas pruebas
requieren el equipo de aceptación y una copia separada de los datos.
# Reparación de producto — 12 de noviembre de 2026

El panel permite cambiar color e inicio también cuando ya hay preferencias. Sólo
guarda esos dos campos elegidos; conserva el resto del JSON y falla si está
ilegible o bloqueado. Los accesos directos equivalentes se reutilizan.

El paquete actual incluye `uninstall/Scout.Setup.exe`, registrado por usuario en
Aplicaciones instaladas después del commit. El desinstalador pide confirmación,
verifica identidad, rutas y hashes antes de retirar binarios, y rechaza archivos
ajenos o modificados. Conserva siempre el perfil y modelos personales, documentos
y servicio NTFS externo. No ofrece todavía eliminación opcional del perfil.

Para liberar los binarios en uso se ejecuta una copia temporal verificada. Esta
versión conserva esa copia en `%TEMP%/Scout-Uninstall-<id>` para recuperación y
registra `uninstall-result.json` con `CleanupDeferred=true`; el mensaje final
muestra la ubicación. La limpieza automática de esa copia está pendiente y no se
afirma que la desinstalación libere todos los temporales. Un fallo conserva además
la entrada Windows apuntando a la copia para reintentar. No usar ese temporal
para instalar otra versión ni borrar carpetas temporales por nombre solamente.

Validación específica: `Scout.Setup.Checks` prueba el motor con archivos temporales;
`Scout.Setup.Ui.Checks` comprueba ES/EN, controles, acceso directo real COM en una
carpeta de prueba y renders con áreas DIP/escala de texto simuladas 100/125/150%.
No equivale a cambiar el DPI del escritorio o desinstalar la instalación habitual.
