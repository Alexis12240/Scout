# Actualizaciones de Scout

Estado desde 0.13.2: canales públicos estable/preview configurados y verificados,
con metadatos firmados. Aún no hay instalador ofrecido públicamente. Ver
[CANAL_PUBLICO_2026-11-13](CANAL_PUBLICO_2026-11-13.md).

## Distribución pública y código privado

La distribución acordada separa el repositorio privado del código fuente de un
repositorio o canal público dedicado a instaladores, paquetes, notas y metadatos.
Scout instalado no necesita acceso al código privado ni credenciales de GitHub.
El código no incluye tokens, contraseñas ni una URL de producción ficticia.

En 0.13.0, `Scout.App/Updates.cs` conecta este contrato con Ajustes → General y
Acerca de Scout. `UpdateCheckMode` conserva Avisar/Manual y el último `OfferId`
notificado se guarda para no repetir el mismo aviso al reiniciar. La consulta
inicial se agenda cuando el dispatcher queda libre; no forma parte de la carga
del índice ni bloquea el atajo. El temporizador revisa cada 30 minutos si vence
el plazo de 24 horas. La página pública se abre sólo por acción del usuario.

El canal público real es `Alexis12240/Scout-releases`; el código permanece en el
repositorio privado. `PublicUpdateChannel` fija direcciones y clave pública.
Sólo los hosts de pruebas aisladas desactivan red y usan SourceNotConfigured.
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

La futura descarga se hará a una carpeta separada de la instalación. El adaptador
debe validar `Scout.Setup.Core.PackageManifest`, verificar todos los archivos y
construir `ScoutVerifiedUpdatePayload` únicamente después de esas comprobaciones.
Los hashes de un descriptor descargado prueban consistencia, pero por sí solos
no prueban quién publicó el paquete. El canal ya verifica metadatos firmados
con la clave pública fijada; falta integrar la autenticidad del instalador y
el adaptador de descarga/aplicación; `IScoutUpdateAuthenticityVerifier` es una puerta obligatoria para
preparar la aplicación, no una implementación ficticia que acepte cualquier SHA.

`ScoutUpdateApplyPlanner` exige consentimiento vigente para la oferta exacta,
autenticidad verificada, identidad de instalación válida, manifest coincidente,
ausencia de retroceso y directorios de preparación e instalación separados.
El plan resultante exige cierre normal de Scout y conserva preferencias, perfil,
índices y modelos. No aplica preferencias de primera instalación.

El adaptador debe convertir el plan al contrato existente de
`Scout.Setup.Core.TransactionalInstaller`, que ya prepara, verifica, intercambia
y revierte la instalación si falla. Inmediatamente antes del cambio debe volver
a comparar el identificador de instalación y el hash del manifest anterior con
los valores esperados. No se debe crear un segundo mecanismo de sustitución de
archivos ni interrumpir escrituras de índices. Las migraciones de datos requieren
un diseño y consentimiento propios; el plan actual las rechaza.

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
