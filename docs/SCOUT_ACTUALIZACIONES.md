# Actualizaciones de Scout

Canales públicos `Stable` y `Preview` configurados y verificados con metadatos firmados RSA-PSS (`v0.13.12-alpha.20261116` publicada en Preview). Ver [CANAL_PUBLICO_2026-11-13.md](CANAL_PUBLICO_2026-11-13.md).

## Distribución pública y código privado

La distribución acordada separa el repositorio privado del código fuente de un
repositorio o canal público dedicado a instaladores, paquetes, notas y metadatos.
Scout instalado no necesita acceso al código privado ni credenciales de GitHub.
El código no incluye tokens, contraseñas ni una URL de producción ficticia.

En 0.13.0+, `Scout.App/Descargas/Updates.cs` conecta este contrato con Ajustes → General y
Acerca de Scout. `UpdateCheckMode` conserva Avisar/Manual y `UpdateChannel`
(`UpdateChannels.All` predeterminado o `UpdateChannels.Stable`) permite detectar
cualquier versión firmada más reciente publicada tanto en `channels/preview.json`
(alfa, beta, RC) como en `channels/stable.json` (estable), eligiendo la versión
SemVer más alta sin requerir compilación manual. El último `OfferId` notificado se
guarda para no repetir el mismo aviso al reiniciar. La consulta inicial se agenda
cuando el dispatcher queda libre; no forma parte de la carga del índice ni bloquea
el atajo. El temporizador revisa cada 30 minutos y verifica contra el canal público
con cadencia horaria (1 h) cuando está en modo Avisar. La página pública se abre
sólo por acción del usuario.

El canal público de binarios es `Alexis12240/Scout-releases` y el repositorio de
código fuente `Alexis12240/Scout` (abierto bajo licencia Apache 2.0). `PublicUpdateChannel`
fija direcciones y clave pública; los hosts de pruebas aisladas desactivan red y usan SourceNotConfigured.
Compilar o ejecutar las comprobaciones no publica artefactos ni instala nada.

Antes de publicar: revisar licencias de redistribución de componentes y modelos,
retirar símbolos/evidencias/configuración personal del artefacto de distribución,
firmar el instalador y preparar los metadatos autenticados. El canal público
contendrá únicamente artefactos aprobados, notas y metadatos; no una copia del
repositorio privado, historiales de desarrollo, perfiles o credenciales.

## Avisar y pedir actualizar

La política elegida por el usuario es comprobar y avisar, con aceptación explícita
para actualizar. `ScoutUpdateChecker` consulta metadatos fuera del hilo de la
interfaz, agrupa llamadas simultáneas y separa el aviso de la instalación.
Su intervalo predeterminado es de 24 horas, con reintento tras 30 minutos si falla.
La consulta manual permite comprobar antes del siguiente plazo. El modo manual
no inicia consultas automáticas. El host es responsable del temporizador, de
persistir la política y de mostrar el aviso sin bloquear el buscador.

Una oferta no se vuelve a notificar dentro de la misma instancia del comprobador.
El host puede guardar el `OfferId` para recordar un aviso descartado entre
arranques. Aceptar una oferta solo autoriza esa identidad concreta, durante un
máximo de 24 horas; no autoriza futuras versiones ni una sustitución del paquete.
No existe aplicación automática, silenciosa ni descarga de archivos en el Core.

## Transporte y descriptor

`ScoutHttpsUpdateFeed` implementa `IScoutUpdateFeed` para consultar un descriptor
público. El constructor de producción crea un transporte HTTPS sin credenciales,
cookies ni redirecciones automáticas. Rechaza todas las respuestas de redirección,
incluso hacia otro host permitido. La dirección del descriptor debe devolver el
contenido directamente. La cancelación del comprobador limita la consulta a
10 segundos de forma predeterminada y llega a la petición y la lectura del cuerpo.
El transporte también limita la conexión a 10 segundos.

La lectura admite como máximo 64 KiB de JSON y un byte adicional para detectar
exceso; no confía en `Content-Length`. Un encabezado que ya anuncie exceso se
rechaza antes de leer el cuerpo. Una respuesta 204 significa que el canal no
ofrece una versión. Una respuesta fallida se muestra como fallo, no como versión
actualizada. No se usa el transporte para descargar paquetes. Los futuros
descargadores deberán establecer sus propias reglas de hosts, tamaño y
redirecciones para los archivos públicos.

El descriptor usa los nombres de propiedades de `ScoutUpdateRelease`:

| Campo | Contrato |
| --- | --- |
| `SchemaVersion` | `1` |
| `Product` / `Platform` | `Scout` / `win-x64` |
| `Version` | SemVer estricto; permite identificadores preliminares como `alpha.1` |
| `ArchiveUri` | HTTPS, sin credenciales ni fragmento, host permitido |
| `ArchiveBytes` | Entre 1 byte y 8 GiB |
| `ArchiveSha256` / `ManifestSha256` | SHA-256 de 64 caracteres hexadecimales |
| `ReleasePage` | HTTPS, sin credenciales ni fragmento, host permitido |
| `PublishedAt` | Fecha no vacía; el comprobador rechaza más de un día en el futuro |
| `Notes` | Texto de hasta 16 000 caracteres; mostrar como texto, no ejecutar ni interpretar |
| `MinimumInstalledVersion` | Versión mínima compatible; predeterminado `0.0.0` |
| `RequiresDataMigration` | Predeterminado `false`; si es `true`, la aplicación queda bloqueada hasta disponer de un flujo explícito de migración |

El canal estable omite versiones preliminares. El canal de vista previa las
permite. Ambos omiten la misma versión y versiones anteriores; los metadatos de
compilación SemVer no convierten una versión idéntica en una actualización.
La fuente configurada apunta a un descriptor concreto; seleccionar la fuente
correspondiente a cada canal es responsabilidad del host o del servicio público.

## Integración con el instalador

Cuando el canal firmado ofrece una versión nueva, `UpdaterWindow` enseña lo nuevo y no descarga nada hasta que el usuario pulsa **«Actualizar»**. La descarga vive en `UpdateDownload.cs`, no en la ventana: se puede cerrar y seguir usando Scout. Si falla, «Reintentar» empieza de nuevo; todavía no continúa desde donde se cortó.

1. `ScoutUpdateDownloader` (`Updates.Download.cs`) descarga el paquete a una carpeta temporal limpia en `%TEMP%\Scout-Update-<id>` siguiendo solo redirecciones hacia hosts permitidos, verificando longitud exacta, `ArchiveSha256`, extracción acotada dentro de la carpeta temporal y `ManifestSha256`.
2. La autenticidad proviene de la firma RSA-PSS del descriptor del feed (clave pública fijada en `PublicUpdateChannel`). No sustituye una firma Authenticode de Windows en el ejecutable.
3. Solo cuando el paquete está completo y verificado aparece **«Reiniciar»**, que lanza el `Scout.Setup.exe` descargado con `--payload <dir> --update` y ejecuta el cierre normal drenado de Scout (`exitScout`). **«Al cerrar Scout»** guarda esa elección y lo lanza con `--stay-closed` cuando el usuario cierra Scout; entonces no vuelve a abrirse. Cerrar la ventana no elige nada, y al apagar Windows no se instala. **No existe descarga ni aplicación silenciosa en segundo plano.**
4. El instalador ejecuta `Scout.Setup.Core.TransactionalInstaller`, vuelve a verificar todos los hashes del payload y del destino, conserva preferencias/índices/modelos y reabre Scout al terminar, salvo con `--stay-closed`.

Además, `ScoutUpdateApplyPlanner` conserva el contrato de validación por identidad de instalación, ausencia de retroceso y rechazo de migraciones de datos no autorizadas (`RequiresDataMigration`).

## Verificación disponible

Ejecutar desde la raíz del código fuente:

```powershell
dotnet run --project tests/Scout.Updates.Checks -c Release -p:ScoutNativeEnabled=false
```

Las comprobaciones usan metadatos y handlers HTTP simulados, sin red real,
descargas de instalador, registro de Windows, procesos ni perfil personal.
Cubren SemVer, descriptor, cancelación, consulta compartida, política de avisos,
redirecciones, límite físico de lectura, consentimiento, autenticidad, identidad,
retroceso y conservación del perfil en el contrato del plan. No equivalen a una
aceptación de publicación, firma o actualización real sobre una instalación.
