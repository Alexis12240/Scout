# CORE01: coordinación, reanudación y búsqueda

## Acuerdo vigente y alcance del bloque

El usuario decidió trabajar las implementaciones a fondo mediante multiagentes y
posponer el proceso de instalación hasta integrar las capacidades acordadas. Se
registró en `AGENTS.md`. Este bloque modifica el núcleo y sus recorridos reales;
no genera instaladores, no promueve una release y no declara CORE01 terminado.

Se distribuyeron scheduler durable, admisión de recursos y coordinación de búsqueda
entre tres agentes. El agente principal integró texto/inferencia/diagnóstico, corrigió
los fallos de reanudación y ejecutó la validación conjunta. Hubo revisión cruzada:
un agente reprodujo independientemente una carrera encontrada en el trabajo de otro
y confirmó su corrección antes de cerrar este bloque.

## Comportamiento implementado

### Trabajo durable y recuperación

`DurableWorkGraph` conserva los IDs, leases, fencing, checkpoints y recibos anteriores.
Añade metadatos persistidos de familia, prioridad, antigüedad y costes. La admisión
comprueba dependencias, fecha de reintento y suma de reservas dentro de la misma
transacción SQLite. Una predicción nueva no cambia la reserva de un dueño vigente.

La migración del catálogo de planificación hace una sola pasada; cada nuevo nodo
añade su fila en la transacción de creación. La selección de candidatos se consume
progresivamente. Se evitó introducir una pasada sobre todo el grafo por cada documento.

Las sesiones multimedia y el procesador de documentos usan la admisión del grafo.
Las pausas normales y cancelaciones ceden el trabajo con reanudación inmediata;
los fallos conservan la espera de reintento. Se corrigió el fallo reproducido en la
suite de documentos: la espera fija de cinco segundos impedía la continuación que
la aplicación solicitaba inmediatamente tras guardar los primeros fragmentos.

Si se pierden vectores pero queda el recibo, se reabre esa frontera de materialización
y se reconstruye bajo un propietario válido. Si cambió la fuente, no se publica el
resultado anterior. Los datos de recuperación de una nueva versión de extractor se
actualizan sin cambiar el ID únicamente cuando no existe un dueño vigente; no se
puede reasignar el mismo binding a otra identidad o perfil.

Las estimaciones de tiempo usan métricas del backend al existir inferencia real;
las esperas del usuario y el tiempo de cola no se presentan como coste del modelo.
Las cifras de bytes son reservas de payload suministradas, no RAM física instrumentada.

### Admisión y salud de dominios

`BackendOrchestrator` mantiene una cola acotada también durante las demoras de
recursos. Conserva exclusión de inferencia y proporciona carriles para consultas y
metadatos, sin bloquear estos últimos detrás de todo un barrido de descubrimiento.
Texto, medios y descubrimiento respetan la cuota de trabajo de fondo. Todos comparten
reservas incrementales de memoria y E/S. La política se vuelve a consultar mientras
existan tareas esperando; no requiere una terminación ajena para volver a admitirlas.

La prioridad interactiva tiene equidad entre unidades y aging. La cancelación de
una petición no libera la reserva de otra; el cierre drena los trabajos admitidos.
Se registran espera, ejecución, cancelaciones, rechazos y clase de fallo por dominio,
sin conservar mensajes que puedan contener consultas privadas. El diagnóstico
muestra estos estados. `Completed` cuenta scopes terminados; los fallos y cancelaciones
activas son subconjuntos de ese contador, no aprobaciones funcionales.

La sesión semántica declara el payload adicional de texto/medios y comunica sus
fallos al supervisor. No se suma otra vez la memoria residente del modelo. La VRAM
desconocida no se inventa: el límite del asignador y la observación del proceso siguen
siendo contratos distintos de las reservas de admisión.

### Búsqueda coordinada

`SearchCoordinator`, sin dependencia WPF, posee generaciones, cancelación, admisión
por fuente y el pipeline de documentos: nombres, primera frase, texto, semántica
textual y multimedia. Una llamada cancelada debe drenar antes de reutilizar su
lector. Los filtros se capturan antes de los `await`; los workers no vuelven a leer
el control que ya podría contener otra consulta.

La aplicación integra el coordinador y valida autoridad/etapa al publicar en el
dispatcher. La cancelación y liberación de tokens enlazados ocurren fuera de sus
bloqueos. La revisión independiente reprodujo una carrera donde un callback textual
iniciado antes de terminar el modelo sobrescribía el resultado final que ya contenía
multimedia. Ahora su aceptación se cierra por fase y el resultado final es independiente.
La prueba nueva bloquea precisamente ese callback para comprobar la carrera.

Un plazo interno del modelo conserva resultados léxicos o texto semántico ya aceptado
y comunica el error. La cancelación real de la sesión sí retira su autoridad. La acción
de cancelar en el diagnóstico invalida también la generación.

Se corrigió otro fallo existente: `code:` solicitaba un tipo que la sesión rechazaba,
aunque el adaptador nativo implementaba su prompt. Se permite ese contrato en el motor
nativo y se separan las claves de caché para código y búsqueda general. No cambian
los pesos ni los embeddings almacenados. El modelo de referencia no recibe silenciosamente
un prompt nativo que no admite.

## Evidencia nueva

La validación integrada registra el hash de las fuentes de código al inicio y al
final; exige que no cambie durante la ejecución. El informe conserva
`CORE01Accepted=false`. Versiones de esta sesión: .NET SDK 10.0.402, Rust/Cargo
1.99.1 y target `x86_64-pc-windows-msvc`. La DLL nativa se compiló desde Linux con
rust-lld, sin ejecutarla ni copiarla a una instalación del usuario.

| Prueba | Resultado en esta sesión |
|---|---|
| Preparación de dependencias, Python | 9 pruebas |
| Distribución trasladable | 31 comprobaciones |
| Sesiones del motor y consultas de código | 49 comprobaciones |
| Búsqueda híbrida | 83 comprobaciones |
| Recuperación exacta | 59 comprobaciones |
| Documentos, checkpoints y materialización | 32 comprobaciones |
| Planificación y recuperación durable | 64 comprobaciones |
| Admisión y salud de dominios | 37 comprobaciones |
| Coordinador de búsqueda y carreras | 38 comprobaciones |
| Integración backend administrada | 53 comprobaciones; modo explícito `--managed-only` |
| Pipeline asíncrono | 25 comprobaciones |
| WPF, multimedia y navegación | Compilación cruzada; no ejecución visual |
| Servicio NTFS | Compilación cruzada adicional correcta; no instalación ni ejecución |
| Rust Windows x64 | Compilación Release; no ejecución de ABI/NTFS |

El decoder Rust y la prueba NTFS de Backend.Checks quedan excluidos explícitamente
del modo administrado. No se reinterpretó su falta de DLL ejecutable en Linux como
una aprobación. La suite CORE01 completa sigue necesitando Windows para identidad
fuerte; no se debilitó esa condición para hacerla pasar aquí.

Para repetir las comprobaciones portables desde Fuentes:

```powershell
python tools/Validate-Core01Portable.py --output .evaluation/portable-validation
```

Con Rust y su target MSVC instalados, añadir `--cross-native`. Se pueden especificar
`--dotnet`, `--cargo` y `--rustc` cuando no estén en PATH. El runner compila; no instala.

## Límites que siguen abiertos

`ReadyWork` y `ClaimNext` seleccionan globalmente según prioridad y antigüedad; los
recorridos que invocan `ClaimScheduled` para un archivo concreto conservan la selección
de ese coordinador. Falta el dispatcher universal entre todos los dominios: este
bloque no convierte esa API en una integración global ya terminada.

WPF conserva renderizado, apps/comandos y vida/estado del modelo. Faltan extracción
adicional de responsabilidades, cobertura completa del gobernador, identidad y
continuidad NTFS ante fallos reales, relevancia humana, medios extensos, visor PDF,
apariencia y sesión integrada en Windows. El hash completo de medios mayores al
presupuesto actual sigue pendiente; su fallback se registra como tal y no se etiqueta
como identidad fuerte verificada.

Estas comprobaciones usan corpus y adaptadores sintéticos. No acreditan latencia o
calidad del modelo sobre la biblioteca personal. Instalación, actualización y rollback
se abordarán después del alcance funcional, conforme al acuerdo vigente.
