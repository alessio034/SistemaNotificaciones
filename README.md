# Sistema de Notificaciones Inteligente

Proyecto final · Microservicios Resilientes con .NET Core y AWS (Nivel 2) · CPIC · 2026

Un servicio que recibe solicitudes de notificación por REST y las envía de forma asíncrona, sin perder ninguna. Por ejemplo: «avisar al usuario 2, por correo, que su pedido 1001 salió».

## Integrantes

| Nombre | Usuario de GitHub |
|---|---|
| Eliecer Marenco | [alessio034](https://github.com/alessio034) |

Trabajo individual.

## Arquitectura

```mermaid
flowchart LR
    C["Cliente<br/>Postman · Swagger"] -- "REST + JWT" --> G

    subgraph Docker["docker compose (red notificaciones)"]
        G["ApiGateway.BFF :5000<br/>JWT · validación · rate limiting<br/>Polly: reintento + circuit breaker<br/>métricas + tablero"]
        U["UserService.gRPC :7002<br/>¿existe y está activo?"]
        P["PlantillasService.gRPC :7005<br/>texto según tipo y canal"]
        A["AuditoriaService.gRPC :7006<br/>registra cada evento · métricas"]
        Q[["SQS notificaciones-envios<br/>VisibilityTimeout 5 s"]]
        D[["SQS notificaciones-envios-dlq"]]
        E["EnviosService :5003<br/>consumidor · idempotencia<br/>canales CORREO y SMS (simulados)"]
        DB[("SQL Server<br/>UserDB · AuditoriaDB")]

        G -- "gRPC" --> U
        G -- "gRPC" --> P
        G -- "gRPC (EN_COLA, consultas, métricas)" --> A
        G -. "SendMessage" .-> Q
        Q -. "long polling" .-> E
        Q -. "3 recepciones sin borrar" .-> D
        E -- "gRPC (ENVIADA, FALLO_INTENTO, DLQ)" --> A
        U --> DB
        A --> DB
    end
```

```
Cliente ─REST─> Gateway ─gRPC─> Usuarios    (¿existe y está activo el destinatario?)
                        ─gRPC─> Plantillas  (texto del mensaje según el tipo y el canal)
                        ─SQS──> cola de envíos ──> EnviosService ─gRPC─> Auditoría (registra cada envío)
                                     └─(3 fallos)─> DLQ
```

Las líneas punteadas son asíncronas: el gateway responde **202** en cuanto SQS guarda el mensaje y no espera el envío.

### Cómo viaja una notificación

1. El cliente hace `POST /api/v1/notificaciones` con su JWT. El gateway valida los datos (400) y el token (401).
2. **Usuarios** (gRPC) confirma que el destinatario existe (si no, 404) y que está activo (si no, 422).
3. **Plantillas** (gRPC) arma el texto según el tipo y el canal. Si el tipo no existe o falta una variable, responde 400.
4. El gateway publica un `SolicitudEnvio` en la cola SQS `notificaciones-envios` y registra `EN_COLA` en **Auditoría**. Después responde **202** con el id.
5. **EnviosService** lee la cola (long polling) y hace lo siguiente:
   - Si el id ya se envió, es un duplicado: lo registra como `DUPLICADA` y lo borra sin enviarlo.
   - Si no, lo envía por CORREO o SMS (simulados), registra `ENVIADA` en Auditoría y **recién entonces borra** el mensaje.
6. Si el canal falla, el mensaje no se borra. SQS lo vuelve a entregar a los 5 s, y después de 3 recepciones lo pasa a la **DLQ** (`notificaciones-envios-dlq`). Cada fallo queda auditado (`FALLO_INTENTO`, `DLQ`).

### Servicios

| Servicio | Puerto | Qué hace |
|---|---|---|
| `ApiGateway.BFF` | 5000 | REST público, JWT, Swagger, rate limiting, Polly, publica en SQS, métricas y tablero |
| `UserService.gRPC` | 7002 | Usuarios del curso, sin cambios en su lógica (base `UserDB`) |
| `PlantillasService.gRPC` | 7005 | **Nuevo.** Catálogo de plantillas por tipo y canal, y reemplazo de `{variables}` |
| `AuditoriaService.gRPC` | 7006 | **Nuevo.** Historial de cada notificación, estado actual, idempotencia y métricas (base `AuditoriaDB`) |
| `EnviosService` | 5003 | Consumidor de la cola, canales simulados, DLQ y endpoints de apoyo para las pruebas |
| `UserService` (REST, Nivel 1) | 5002 | Crea `UserDB` con los usuarios de prueba al arrancar |
| LocalStack | 4566 | SQS, SNS, CloudWatch y CloudFormation locales: la cola y su DLQ, las métricas y las alarmas los crea `Infrastructure/init/crear-recursos.sh` |
| Jaeger | 16686 (UI) · 4317 (OTLP) | Recibe y muestra las trazas de los cinco servicios .NET (Tarea 3) |
| SQL Server | 1434 | `UserDB` y `AuditoriaDB` |

Los contratos están en [`Protos/`](Protos), una sola copia para servidores y clientes:
- [`plantillas.proto`](Protos/plantillas.proto): `RenderizarPlantilla`, `ListarPlantillas` (server streaming) y `ObtenerPlantilla`.
- [`auditoria.proto`](Protos/auditoria.proto): `RegistrarEvento` (idempotente), `ConsultarNotificacion`, `ObtenerMetricas` y `ListarEventos` (server streaming).
- [`user.proto`](Protos/user.proto): el del curso.

## Cómo levantar el sistema

Requisitos: Docker Desktop, PowerShell 7 y, para las pruebas, Postman o `npx newman`.

```powershell
cd Infrastructure
docker compose up -d --build
docker compose ps          # 9 servicios; localstack, sqlserver y user-rest en (healthy)
```

| Para… | Abra |
|---|---|
| Probar la API | <http://localhost:5000/swagger> |
| Ver las métricas en vivo | <http://localhost:5000/tablero.html> |
| Ver la salud de los servicios | <http://localhost:5000/health/ready> |
| Ver las trazas (Tarea 3) | <http://localhost:16686> (Jaeger) |

Para apagarlo: `docker compose down` (los datos se conservan). Con `docker compose down -v` también se borran los datos.

Configuración opcional: copie `Infrastructure/.env.example` como `Infrastructure/.env` para cambiar la clave del JWT (`JWT_CLAVE`) o el paralelismo del consumidor (`ENVIOS_PARALELISMO`).

## Usuarios de prueba

| Correo | Clave | Rol | Id |
|---|---|---|---|
| `admin@example.com` | `Admin2026!` | Admin: notifica a cualquier usuario | 1 |
| `user@example.com` | `Cliente2026!` | Cliente: solo se notifica a sí mismo | 2 |

`POST /api/auth/login` con `{"email": "...", "clave": "..."}` devuelve el `token`. En Swagger se pega en **Authorize**, sin la palabra `Bearer`.

## Endpoints

| Método y ruta | Quién | Qué hace |
|---|---|---|
| `POST /api/auth/login` | cualquiera | Devuelve el JWT |
| `POST /api/v1/notificaciones` | con token | Pide una notificación: **202**, 400, 401, 403, 404, 422, 429 o 503 |
| `GET /api/v1/notificaciones/{id}` | con token | Estado e historial de una notificación |
| `GET /api/v1/plantillas` | con token | Tipos disponibles, por canal, con sus variables |
| `GET /api/v1/plantillas/{tipo}/{canal}` | con token | Una plantilla |
| `GET /metricas/notificaciones` | abierto | **R7**: enviadas, fallidas, éxito por canal y latencia por tipo |
| `GET /metricas/resiliencia` | abierto | **R5**: reintentos y estado del circuito de cada servicio gRPC |
| `GET /metricas/slo` | abierto | **Tarea 3**: consumo del presupuesto de los dos SLO y estado de sus alarmas (CloudWatch) |
| `GET /metricas/eventos` | abierto | Últimos eventos auditados (los usa el tablero) |
| `GET /health/live`, `GET /health/ready` | abierto | Liveness y readiness (gRPC Health Checking) |

### Ejemplo: pedir una notificación

```http
POST /api/v1/notificaciones
Authorization: Bearer <token>
Content-Type: application/json
Idempotency-Key: pedido-1001-salio          ← opcional: repetir la solicitud no envía dos veces

{
  "usuarioId": 2,
  "canal": "CORREO",
  "tipo": "PEDIDO_ENVIADO",
  "datos": { "pedido": "1001", "dias": "2" }
}
```

```http
HTTP/1.1 202 Accepted
Location: http://localhost:5000/api/v1/notificaciones/4613648a-dac6-4c5a-b1b1-d9f41cecc39e

{
  "id": "4613648a-dac6-4c5a-b1b1-d9f41cecc39e",
  "estado": "EN_COLA",
  "canal": "CORREO",
  "tipo": "PEDIDO_ENVIADO",
  "destino": "user@example.com",
  "consultar": "/api/v1/notificaciones/4613648a-dac6-4c5a-b1b1-d9f41cecc39e"
}
```

El consumidor la envía con este texto, armado por Plantillas: *«Su pedido 1001 salió · Hola John: su pedido 1001 salió hoy de la bodega. Llegará en 2 día(s) hábil(es).»*

### Ejemplo: consultar su estado

```http
GET /api/v1/notificaciones/4613648a-dac6-4c5a-b1b1-d9f41cecc39e
Authorization: Bearer <token>
```

```json
{
  "id": "4613648a-dac6-4c5a-b1b1-d9f41cecc39e",
  "estado": "ENVIADA",
  "usuarioId": 2,
  "canal": "CORREO",
  "tipo": "PEDIDO_ENVIADO",
  "destino": "user@example.com",
  "intentos": 1,
  "creadaEl": "2026-11-29T02:48:45.0389604Z",
  "enviadaEl": "2026-11-29T02:48:45.146546Z",
  "latenciaMs": 107.6,
  "historial": [
    { "estado": "EN_COLA", "intento": 0, "detalle": "aceptada por el gateway · plantilla v2", "fecha": "2026-11-29T02:48:45.0448526Z" },
    { "estado": "ENVIADA", "intento": 1, "detalle": "plantilla v2", "fecha": "2026-11-29T02:48:45.146546Z" }
  ]
}
```

### Errores

| Caso | Respuesta |
|---|---|
| Canal que no es CORREO ni SMS, tipo inexistente, falta una variable de la plantilla | `400` con el detalle de cada campo |
| Sin token o con un token vencido | `401` |
| Un Cliente pide una notificación para otro usuario | `403` |
| El destinatario no existe | `404` (`NotFound` de Usuarios) |
| El destinatario está desactivado | `422` |
| Más de 300 solicitudes en 10 s por usuario | `429` con `Retry-After` |
| Un servicio gRPC no responde después de reintentar | `504` |
| El circuito de un servicio está abierto | `503` al instante, con `Retry-After: 15` y `"circuito": "abierto"` |
| La cola SQS no responde | `503`: la notificación **no** se aceptó |

Tipos de notificación: `BIENVENIDA`, `PEDIDO_ENVIADO` (`pedido`, `dias`), `PAGO_RECIBIDO` (`pedido`, `monto`) y `RESTABLECER_CLAVE` (`codigo`). `{nombre}` lo pone el gateway con el nombre del destinatario.

## Requisitos y dónde se cumplen

| # | Requisito | Dónde |
|---|---|---|
| R1 | `POST /api/v1/notificaciones` con JWT y Swagger | [`NotificacionesController.cs`](ApiGateway.BFF/Controllers/NotificacionesController.cs), [`Dtos.cs`](ApiGateway.BFF/Modelos/Dtos.cs) |
| R2 | Usuarios, Plantillas y Auditoría por gRPC | [`Protos/`](Protos), [`PlantillasService.gRPC`](PlantillasService.gRPC), [`AuditoriaService.gRPC`](AuditoriaService.gRPC) |
| R3 | Envío asíncrono por SQS, dos canales | [`PublicadorEnvios.cs`](ApiGateway.BFF/Mensajeria/PublicadorEnvios.cs), [`ConsumidorEnvios.cs`](EnviosService/Mensajeria/ConsumidorEnvios.cs), [`SimuladorCanales.cs`](EnviosService/Envios/SimuladorCanales.cs) |
| R4 | DLQ con `maxReceiveCount` = 3 e idempotencia por id de evento | [`crear-recursos.sh`](Infrastructure/init/crear-recursos.sh), [`ControlDuplicados.cs`](EnviosService/Envios/ControlDuplicados.cs), `RegistrarEvento` en [`AuditoriaGrpcService.cs`](AuditoriaService.gRPC/Services/AuditoriaGrpcService.cs) |
| R5 | Reintento con backoff exponencial y circuit breaker en **todas** las llamadas gRPC | [`Comun/Resiliencia/ResilienciaGrpc.cs`](Comun/Resiliencia/ResilienciaGrpc.cs), que usan el gateway (Usuarios, Plantillas, Auditoría) y EnviosService (Auditoría); [`RpcExceptionHandler.cs`](ApiGateway.BFF/Errores/RpcExceptionHandler.cs) |
| R6 | Pipeline que compila, prueba y publica imágenes | [`.github/workflows/ci.yml`](.github/workflows/ci.yml), [`Pruebas/`](Pruebas) (44 pruebas) |
| R7 | Métricas: enviadas y fallidas, latencia por tipo, éxito por canal | [`CalculadoraMetricas.cs`](AuditoriaService.gRPC/Dominio/CalculadoraMetricas.cs), [`MetricasController.cs`](ApiGateway.BFF/Controllers/MetricasController.cs), [tablero](ApiGateway.BFF/wwwroot/tablero.html), [reporte](docs/REPORTE_METRICAS.md); además, CloudWatch, trazas, SLO y alarmas (ver [Observabilidad](#observabilidad-tarea-3)) |

### Idempotencia (R4), en dos capas
- **EnviosService** recuerda en memoria qué ids ya envió. Si el servicio se reinició y no conoce un id, antes de enviar le pregunta a **Auditoría**, que lo tiene guardado en SQL Server.
- **Auditoría** guarda cada evento una sola vez por (id, estado, intento), con un índice único. Así, registrar dos veces lo mismo no lo duplica.
- Si el cliente repite el POST con el mismo `Idempotency-Key`, el gateway calcula el mismo id. La copia llega a la cola, pero el consumidor la reconoce y no la envía de nuevo.

### Resiliencia (R5)
Cada cliente gRPC lleva su propia tubería de Polly: **reintento** (3 veces, backoff exponencial desde 200 ms, con jitter) → **circuit breaker** (se abre si falla el 50 % de 5 o más llamadas en 30 s, y queda abierto 15 s) → **timeout** de 1 s por intento. Solo se reintenta lo transitorio. Un `NotFound` o un `InvalidArgument` no se reintentan.

## Pruebas

| Qué | Cómo | Resultado |
|---|---|---|
| Unitarias (las corre el pipeline) | `dotnet test Pruebas/Pruebas.csproj` | 44 pruebas: plantillas, métricas y percentiles (P50/P95/P99), transiciones de estado, idempotencia, validación y consumo del presupuesto de error |
| De punta a punta, R1–R5 y R7 | `.\Probar-Proyecto.ps1` (pwsh, con el sistema levantado; unos 2 min) | `Resultado: PASA 20/20` |
| Colección de Postman | [`Postman/`](Postman) → Import → **Run collection**, o `npx newman run Postman/SistemaNotificaciones.postman_collection.json -e Postman/SistemaNotificaciones.postman_environment.json` | 27 solicitudes, 38 pruebas, 0 fallas (unos 45 s) |
| Carga y métricas | `.\Carga-Notificaciones.ps1` | Ver [`docs/REPORTE_METRICAS.md`](docs/REPORTE_METRICAS.md) |
| Recorrido guiado para el video | `.\Demo-Video.ps1` | Muestra qué decir en cada parte y dispara cada caso al pulsar Enter ([guion](docs/GUION_VIDEO.md)) |

### Para ver cada caso a mano

```powershell
# El consumidor trabajando
docker logs -f sn-envios

# Mensajes en la cola y en la DLQ
docker exec sn-localstack bash /scripts/ver-colas.sh

# Un fallo que termina en la DLQ: el SMS falla siempre
Invoke-RestMethod -Method Post "http://localhost:5003/simulacion/canal?canal=SMS&caido=true"
#   … pida una notificación por SMS y mire su estado: FALLO_INTENTO ×3 → DLQ
Invoke-RestMethod -Method Post "http://localhost:5003/simulacion/canal?canal=SMS&caido=false"
Invoke-RestMethod -Method Post http://localhost:5003/dlq/reprocesar      # vuelve a la cola y se envía

# Circuito abierto: apague Plantillas y pida notificaciones
docker stop sn-plantillas-grpc     # 1.ª solicitud: reintenta y responde 504; las siguientes: 503 al instante
docker start sn-plantillas-grpc    # a los 15 s el circuito pasa a medio abierto y se cierra solo
```

## Observabilidad (Tarea 3)

El sistema se deja ver de tres maneras:

| Qué | Dónde | Para qué |
|---|---|---|
| **Trazas** (OpenTelemetry → Jaeger) | <http://localhost:16686> · `python Ver-Traza.py` | Ver una notificación de punta a punta como **una sola traza**, incluso después de la cola |
| **Métricas** (CloudWatch en LocalStack, espacio `SistemaNotificaciones`) | <http://localhost:5000/tablero.html> · `GET /metricas/notificaciones` · `GET /metricas/slo` | Las cinco métricas del Checkpoint 2, con P50, P95 y P99, y el consumo de los dos SLO |
| **Alarmas predictivas** (CloudFormation) | `docker exec sn-localstack bash /scripts/ver-alarmas.sh` | Avisar cuando el presupuesto de error se gasta demasiado rápido, antes de romper el SLO |

El código común está en [`Comun/Observabilidad/`](Comun/Observabilidad): `Telemetria.cs`, `PropagacionTraza.cs`, `MetricasCloudWatch.cs` y `PresupuestoError.cs`. Los cinco servicios .NET mandan trazas, y el gateway y EnviosService publican métricas.

### Una notificación es una sola traza que cruza la cola

```mermaid
flowchart LR
    G["gateway<br/>POST api/v1/notificaciones"] --> U["usuarios<br/>GetUser"]
    G --> P["plantillas<br/>RenderizarPlantilla"]
    G --> A1["auditoria<br/>RegistrarEvento EN_COLA"]
    G --> Q["gateway<br/>publicar notificaciones-envios<br/>(traceparent en MessageAttributes)"]
    Q -. "SQS" .-> E["envios<br/>procesar notificación"]
    E --> A2["auditoria<br/>ConsultarNotificacion"]
    E --> C["envios<br/>enviar por CORREO / SMS"]
    E --> A3["auditoria<br/>RegistrarEvento ENVIADA"]
```

HTTP y gRPC llevan la traza solos: el encabezado `traceparent` va en cada llamada. Un mensaje de SQS no es una llamada, así que hay que llevarla a mano:
- [`PublicadorEnvios`](ApiGateway.BFF/Mensajeria/PublicadorEnvios.cs) copia el contexto en los `MessageAttributes` del mensaje.
- [`ConsumidorEnvios`](EnviosService/Mensajeria/ConsumidorEnvios.cs) los pide (`MessageAttributeNames = ["All"]`) y abre su span como **hijo** del que publicó.
- Al reprocesar la DLQ, los atributos se conservan, así que el reintento sigue en la misma traza.

**Captura: una traza completa en Jaeger.** Tiene 5 servicios, 21 spans y una profundidad de 6. El span `envios · procesar notificación` cuelga de `gateway · publicar notificaciones-envios`:

![Traza de una notificación en Jaeger](docs/img/jaeger-traza.png)

La misma traza en la consola, con `python Ver-Traza.py`, sirve para comprobarlo sin abrir el navegador:

```
traceId 23e7d950af1d4cd27c1f742daa66dfc9 · 21 spans · servicios: auditoria, envios, gateway, plantillas, usuarios
```

### Tablero: las cinco métricas con carga

<http://localhost:5000/tablero.html> se actualiza cada 2 s, sobre una ventana que se elige (5 min por defecto). Muestra:

| # | Métrica | En el tablero | En CloudWatch (Servicio = envios) |
|---|---|---|---|
| 1 | Notificaciones enviadas | «enviadas» | `NotificacionesEnviadas` |
| 2 | Notificaciones fallidas (DLQ) | «fallidas (DLQ)» | `NotificacionesFallidas` |
| 3 | Latencia por tipo, de aceptada a enviada | tabla con **P50, P95 y P99** por tipo | `Latencia<Tipo>P50/P95/P99`, `LatenciaEnvioP50/P95/P99` |
| 4 | Tasa de éxito por canal | «Éxito por canal» | `TasaExitoCorreo`, `TasaExitoSms` (%) |
| 5 | Intentos fallidos por canal | columna «Intentos fallidos» | `IntentosFallidosCorreo`, `IntentosFallidosSms` |

El tablero también muestra el **consumo de cada SLO y el estado de su alarma**, que lee de CloudWatch, y el P50, P95 y P99 de lo que tarda el gateway en aceptar (`LatenciaAceptacionP*`).

**Captura: el tablero con carga** (`.\Generar-Carga.ps1`, 6 por segundo) y con 30 % de fallas forzadas en el SMS. Las métricas se mueven y la alarma del SLO 1 está en `ALARM`:

![Tablero con carga y la alarma predictiva en ALARM](docs/img/tablero-con-carga.png)

### Los dos SLO

| SLO | Objetivo | Métrica de su consumo | Por qué ese umbral |
|---|---|---|---|
| **1 · Envío** | El **99 %** de los intentos de envío de **cada canal** sale al primer intento | `ConsumoPresupuestoEnvio` (el del peor canal) | El cliente no ve los reintentos, pero son la señal temprana: para que una notificación llegue a la DLQ tiene que fallar 3 veces seguidas. Con un 1 % de presupuesto, un proveedor que rechaza el 30 % lo gasta **30 veces** más rápido y salta mucho antes de que haya pérdidas. Se mide por canal porque, si el SMS falla, el correo sano no debe disimularlo |
| **2 · Latencia** | El **95 %** de las notificaciones se envía en **menos de 5 s** desde que el gateway la aceptó | `ConsumoPresupuestoLatencia` | Con carga normal, el P95 de punta a punta está por debajo de 4 s ([reporte](docs/REPORTE_METRICAS.md)), así que 5 s deja margen sin ser laxo. Un reintento suma unos 5 s (el *visibility timeout*): una notificación que necesitó reintento cuenta como lenta. Es 95 % y no 99 % porque los reintentos por fallas sueltas del proveedor son normales |

**Consumo del presupuesto** = (tasa de fallas en el último minuto) / (1 − SLO). Lo calcula [`PresupuestoError`](Comun/Observabilidad/PresupuestoError.cs) sobre una ventana deslizante de 6 periodos de 10 s, y EnviosService lo publica cada 10 s ([`MetricasEnvios`](EnviosService/Observabilidad/MetricasEnvios.cs)). Un consumo de 1 gasta el presupuesto justo en 30 días; uno de **14,4** lo agota en unos 2 días. Por eso es el umbral de las alarmas predictivas.

### Las dos alarmas predictivas, como código

[`Infrastructure/cloudformation/observabilidad.yml`](Infrastructure/cloudformation/observabilidad.yml) crea:
- el tema SNS `notificaciones-alarmas`, con una cola que guarda cada aviso;
- **`Predictiva-SLO-Envio`** y **`Predictiva-SLO-Latencia`**: consumo > 14,4 durante 2 periodos de 10 s, con el tema SNS en `AlarmActions` y en `OKActions`;
- el dashboard de CloudWatch con las cinco métricas.

LocalStack la despliega solo al arrancar (`awslocal cloudformation deploy` en [`init/crear-recursos.sh`](Infrastructure/init/crear-recursos.sh)). Así, después de `docker compose down -v` y `docker compose up -d --build`, `describe-alarms` ya muestra las dos alarmas en `OK`.

> LocalStack (versión community) acepta el recurso `AWS::CloudWatch::Dashboard` pero no lo guarda; en AWS real sí se crea. El tablero que se usa aquí es `/tablero.html`.

### Una alarma forzada: ALARM y vuelta a OK

`.\Forzar-Alarma.ps1` deja carga corriendo, fuerza el problema, espera a que la alarma pase a `ALARM`, lo quita y espera a que vuelva a `OK`. Guarda cada salida en [`docs/alarmas/`](docs/alarmas).

**SMS con 30 % de fallas** (`.\Forzar-Alarma.ps1`): `ALARM` a los 56 s y de vuelta a `OK` 56 s después de quitar las fallas. Salida de `describe-alarms` durante el problema:

```
+-------------------------+---------+-----------------------------+---------------------+----------+
|         Alarma          | Estado  |           Metrica           |       Motivo        | Umbral   |
+-------------------------+---------+-----------------------------+---------------------+----------+
|  Predictiva-SLO-Envio   |  ALARM  |  ConsumoPresupuestoEnvio    |  Threshold Crossed  |  14.4    |
|  Predictiva-SLO-Latencia|  OK     |  ConsumoPresupuestoLatencia |  …                  |  14.4    |
+-------------------------+---------+-----------------------------+---------------------+----------+
```

En la captura del tablero, tomada con la alarma recién disparada, el consumo era de **28** veces el ritmo permitido, y en los últimos 5 minutos solo 4 de 673 notificaciones habían llegado a la DLQ: la alarma avisó cuando el problema empezaba, no cuando ya se habían perdido muchas.

**SMS lento, 6 s por envío** (`.\Forzar-Alarma.ps1 -Problema lento`): `Predictiva-SLO-Latencia` pasa a `ALARM` y vuelve a `OK` al quitar la lentitud ([salida](docs/alarmas/describe-alarms-lento-ALARM.txt)).

Cada cambio de estado publica un aviso en el tema `notificaciones-alarmas`, que en LocalStack queda en la cola `notificaciones-alarmas-buzon`.

### Qué cambiaría para enviar las trazas a AWS X-Ray

El código no cambia: los servicios hablan **OTLP**, que es el estándar.
1. **En lugar de Jaeger**, un **AWS Distro for OpenTelemetry (ADOT) Collector**, como *sidecar* de cada tarea de ECS o como servicio, con el receptor `otlp` y el exportador `awsxray`. `Telemetria__Otlp` apunta a él (`http://localhost:4317` en el sidecar).
2. **El ID de traza**: X-Ray acepta los traceId del formato W3C que genera OpenTelemetry, así que el código no cambia. Si hiciera falta el formato propio de X-Ray (servicios viejos que leen `X-Amzn-Trace-Id`), se agregan `AddXRayTraceId()` y el propagador de AWS del paquete `OpenTelemetry.Extensions.AWS`.
3. **Permisos**: el rol de la tarea necesita `xray:PutTraceSegments` y `xray:PutTelemetryRecords` (política `AWSXRayDaemonWriteAccess`).
4. **Muestreo**: una regla de muestreo de X-Ray, o *tail sampling* en el Collector, con el 10 % de las exitosas y todas las fallidas o lentas (ver [`COSTOS.md`](COSTOS.md)).
5. **SQS en AWS real** también lleva la traza en el atributo de sistema `AWSTraceHeader`. Como aquí la traza ya viaja en `MessageAttributes`, la cascada no se parte.

Lo mismo pasa con las métricas: el SDK de CloudWatch es el mismo. Basta con quitar `AWS__ServiceURL` y usar las credenciales del rol.

### Costos y optimización

[`COSTOS.md`](COSTOS.md) tiene:
- el costo mensual en AWS para 1 M de notificaciones, con precios y fuentes: unos USD 26, o USD 13 con la capa gratuita;
- el muestreo propuesto, que ahorra el 89 % de X-Ray;
- la **optimización medida**: caché de destinatarios y EN_COLA en paralelo bajaron el P50, P95 y P99 del gateway de 31,6 / 58,9 / 70,4 ms a **19,5 / 38,0 / 52,3 ms**.

### Para probarlo

```powershell
cd Infrastructure; docker compose up -d --build; cd ..
.\Generar-Carga.ps1 -Segundos 60            # carga: mire el tablero y Jaeger mientras corre
python Ver-Traza.py                          # la última notificación, como cascada
docker exec sn-localstack awslocal cloudwatch list-metrics --namespace SistemaNotificaciones
docker exec sn-localstack bash /scripts/ver-alarmas.sh
.\Forzar-Alarma.ps1                          # ALARM y vuelta a OK (unos 2 minutos)
.\Medir-Latencia.ps1 -Etiqueta prueba        # P50, P95 y P99 del gateway
```

## Estructura

```
ApiGateway.BFF/          gateway REST (controladores, mapeos, publicador SQS, métricas, tablero)
PlantillasService.gRPC/  servicio de plantillas (MotorPlantillas: lógica sin gRPC, probada aparte)
AuditoriaService.gRPC/   servicio de auditoría (EF Core + SQL Server; Dominio/: métricas y estados)
EnviosService/           consumidor de la cola y canales simulados
UserService.gRPC/        usuarios por gRPC (del curso)
UserService/             usuarios REST del Nivel 1 (crea UserDB)
Comun/                   resiliencia (Polly), contrato del mensaje de la cola y observabilidad (trazas, métricas, SLO)
Protos/                  los tres contratos .proto
Pruebas/                 pruebas unitarias (xUnit)
Infrastructure/          docker-compose.yml, scripts de LocalStack y cloudformation/observabilidad.yml (alarmas)
Postman/                 colección y entorno
docs/                    reporte de métricas, resultados de carga, capturas, salidas de las alarmas y guion del video
COSTOS.md                costos de la observabilidad en AWS, muestreo y optimización medida (Tarea 3)
```

## Límites conocidos
- Los canales son **simulados**: no salen correos ni SMS reales. Tienen latencia al azar (correo 40–120 ms, SMS 80–250 ms) y se pueden apagar o hacer fallar en parte desde `EnviosService`.
- El usuario del curso no tiene teléfono. Para SMS se usa un número simulado y fijo por usuario (`+506 8…`).
- El inicio de sesión usa los usuarios de demostración de `appsettings.json`, como en el curso. La clave del JWT de ese archivo es solo para desarrollo: en otro ambiente se pasa con `JWT_CLAVE`.
- AWS es LocalStack. Para usar SQS real basta con quitar `AWS__ServiceURL` y dar credenciales reales.
