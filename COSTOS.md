# Costos de la observabilidad y optimización medida

Sistema de Notificaciones Inteligente · Tarea 3 · Eliecer Marenco · diciembre de 2026

## 1. Costo mensual en AWS (us-east-1) para 1 000 000 de notificaciones al mes

### Supuestos

- **1 traza por notificación.** Los reintentos de envío quedan dentro de la misma traza, porque el `traceparent` viaja en el mensaje de SQS. Las consultas `GET /api/v1/notificaciones/{id}` no se cuentan.
- **36 métricas propias.** Son las que hoy publica el sistema en CloudWatch: 31 de `envios` y 5 del `gateway` (ver `awslocal cloudwatch list-metrics --namespace SistemaNotificaciones`):
  - las cinco del Checkpoint 2;
  - P50, P95 y P99 de la latencia por tipo y de la total;
  - los contadores por canal;
  - los dos consumos de presupuesto.
- **2 servicios publican métricas cada 10 s**: 2 × 6 por minuto × 60 × 24 × 30 = **518 400 llamadas `PutMetricData` al mes**.
- **2 alarmas de alta resolución** (periodo de 10 s, como en el kit) y **1 dashboard**.
- **SQS, unas 2,33 M solicitudes al mes**:
  - por cada notificación, 1 `SendMessage`, unos 0,2 `ReceiveMessage` (en lotes de hasta 10) y 1 `DeleteMessage`: unos 2,2 M;
  - además, el long polling cuando la cola está vacía: 3 por minuto, unas 130 000.
- **SNS solo para avisos de alarma**: unos cientos al mes. El flujo principal no usa SNS: el gateway publica directo en SQS.

### Tabla

| Concepto | Cantidad al mes | Precio unitario (us-east-1) | Sin capa gratuita | Con capa gratuita | Fuente |
|---|---:|---|---:|---:|---|
| X-Ray · trazas registradas | 1 000 000 | USD 5,00 por millón (gratis: 100 000 al mes) | 5,00 | 4,50 | [X-Ray pricing](https://aws.amazon.com/xray/pricing/) |
| X-Ray · trazas consultadas o escaneadas | ~500 000 | USD 0,50 por millón (gratis: 1 M al mes) | 0,25 | 0,00 | [X-Ray pricing](https://aws.amazon.com/xray/pricing/) |
| CloudWatch · métricas propias | 36 métricas | USD 0,30 por métrica al mes (gratis: 10) | 10,80 | 7,80 | [CloudWatch pricing](https://aws.amazon.com/cloudwatch/pricing/) |
| CloudWatch · llamadas `PutMetricData` | 518 400 | USD 0,01 por 1 000 (gratis: 1 M de llamadas al API) | 5,18 | 0,00 | [CloudWatch pricing](https://aws.amazon.com/cloudwatch/pricing/) |
| CloudWatch · alarmas de alta resolución (10 s) | 2 | USD 0,30 por alarma al mes (la capa gratuita es solo para alarmas estándar) | 0,60 | 0,60 | [CloudWatch pricing](https://aws.amazon.com/cloudwatch/pricing/) |
| CloudWatch · dashboard | 1 | USD 3,00 por dashboard al mes (gratis: 3 de hasta 50 métricas) | 3,00 | 0,00 | [CloudWatch pricing](https://aws.amazon.com/cloudwatch/pricing/) |
| SQS estándar · solicitudes | ~2 330 000 | USD 0,40 por millón (gratis: 1 M al mes; cada 64 KB es una solicitud y un lote de hasta 10 mensajes es una sola) | 0,93 | 0,53 | [SQS pricing](https://aws.amazon.com/sqs/pricing/) |
| SNS · avisos de alarma | ~500 | USD 0,50 por millón de publicaciones (gratis: 1 M); la entrega a SQS no se cobra | 0,00 | 0,00 | [SNS pricing](https://aws.amazon.com/sns/pricing/) |
| **Total** | | | **USD 25,76** | **USD 13,43** | |

Los precios son los publicados por AWS para us-east-1 en las páginas enlazadas. Conviene revisarlas antes de presupuestar, porque AWS puede cambiarlos. No se incluyen el cómputo (ECS/Fargate), CloudWatch Logs ni la transferencia de datos.

**Lo que más pesa son las métricas** (cerca del 60 %), no las trazas. Tres cambios bajan la cuenta casi a la mitad, sin perder ninguna de las cinco métricas:

| Cambio | Ahorro al mes (sin capa gratuita) |
|---|---:|
| Publicar la latencia en bruto (`PutMetricData` con `Values`/`Counts`) y dejar que CloudWatch calcule P50, P95 y P99, en vez de publicar 3 métricas por latencia: de 36 a 26 métricas. LocalStack no calcula percentiles; por eso el kit y este proyecto los calculan antes | 3,00 |
| Periodo de 60 s en vez de 10 s: 86 400 llamadas en vez de 518 400, y alarmas estándar a USD 0,10 en vez de 0,30 | 4,72 |
| `DeleteMessageBatch` en el consumidor: un borrado por lote en vez de uno por mensaje (~1 M de solicitudes menos) | 0,40 |

## 2. Muestreo de trazas

Hoy se guarda el **100 %** de las trazas (`ParentBasedSampler`). Solo se descartan las que empiezan con una llamada de salida suelta, como el sondeo de la cola o el envío de métricas: eso es ruido, no notificaciones.

En producción muestrearía así:

- **10 % de las notificaciones que salen bien.** Con 1 M al mes son 100 000 trazas, suficientes para ver la cascada normal y medir P95 y P99 con buena precisión.
- **100 % de las que fallan o tardan más de 5 s**, que son las que de verdad se investigan. Esto exige **muestreo por cola** (*tail sampling*), que se decide al final de la traza. Se hace en el ADOT Collector con el procesador `tail_sampling` y las políticas `status_code: ERROR` y `latency > 5000 ms`. En X-Ray, además, con una regla de muestreo de **reservoir de 1 por segundo + 5 %**.

| | Trazas al mes | X-Ray sin capa gratuita | X-Ray con capa gratuita |
|---|---:|---:|---:|
| 100 % (hoy) | 1 000 000 | USD 5,00 | USD 4,50 |
| 10 % + todas las fallidas o lentas (~1 %) | ~110 000 | USD 0,55 | USD 0,05 |
| **Ahorro** | **−89 %** | **USD 4,45** | **USD 4,45** |

Con el 10 % se pierde ver *cada* notificación exitosa. Pero no se pierde ninguna que alguien vaya a investigar, porque las fallidas y las lentas se guardan todas. El estado de cada notificación sigue completo en Auditoría, que no depende del muestreo.

## 3. Optimización medida

### Qué se vio en Jaeger

La traza de `POST /api/v1/notificaciones` mostraba que el gateway hacía **todo en serie**, y que el tramo más largo era preguntarle a Usuarios por el destinatario, que consulta SQL Server. Esta es una traza ya en caliente, antes de optimizar (`python Ver-Traza.py`):

```
     0.0 ms      42.0 ms  [gateway] POST api/v1/notificaciones
     2.5 ms      15.4 ms      [gateway] → /users.v1.UserService/GetUser          ← el tramo más largo
     3.6 ms      13.9 ms        [usuarios] POST /users.v1.UserService/GetUser
    18.5 ms       1.6 ms      [gateway] → /plantillas.v1.PlantillasService/RenderizarPlantilla
    20.4 ms      10.4 ms    [gateway] publicar notificaciones-envios
    30.9 ms      10.2 ms      [gateway] → /auditoria.v1.AuditoriaService/RegistrarEvento   ← espera a la cola sin necesitarla
```

### Qué cambió

1. **Caché corta de destinatarios** (`ApiGateway.BFF/Optimizacion/CacheDestinatarios.cs`). El gateway guarda cada usuario 30 s (`Optimizacion:CacheUsuariosSegundos`), así que la mayoría de las solicitudes ya no llama a Usuarios. Lo que se paga: un usuario recién desactivado puede recibir notificaciones hasta 30 s más. Un usuario que no existe no se guarda, así que el 404 sigue siendo inmediato.
2. **EN_COLA en paralelo con la publicación** (`Optimizacion:AuditarEnParalelo`). Registrar EN_COLA en Auditoría no depende de la publicación en SQS, así que ahora van a la vez y el tiempo de los dos ya no se suma.

Después, la misma solicitud:

```
     0.0 ms      11.8 ms  [gateway] POST api/v1/notificaciones                      ← ya no llama a Usuarios
     0.4 ms       1.0 ms      [gateway] → /plantillas.v1.PlantillasService/RenderizarPlantilla
     1.6 ms       6.4 ms      [gateway] → /auditoria.v1.AuditoriaService/RegistrarEvento   ← empiezan a la vez
     1.7 ms       9.9 ms    [gateway] publicar notificaciones-envios                 ←
```

### Medición con la misma carga

Se usó `.\Medir-Latencia.ps1`: 250 solicitudes `POST /api/v1/notificaciones`, 10 a la vez, con 10 de calentamiento que no se cuentan. Se hicieron **3 corridas por configuración** con la misma imagen; solo cambian las dos variables. La tabla muestra la **mediana** de las 3, porque el P99 de una sola corrida es ruidoso: hubo un 146 ms suelto. Las 2 250 solicitudes respondieron 202.

```powershell
$env:CACHE_USUARIOS_SEG=0;  $env:AUDITAR_EN_PARALELO="false"; docker compose up -d gateway   # antes
$env:CACHE_USUARIOS_SEG=30; $env:AUDITAR_EN_PARALELO="true";  docker compose up -d gateway   # después
.\Medir-Latencia.ps1 -Etiqueta despues-1
```

| Configuración | P50 | P95 | P99 | Corridas (P50 / P95 / P99, ms) |
|---|---:|---:|---:|---|
| Antes (sin caché, en serie) | 31,6 ms | 58,9 ms | 70,4 ms | 31,6/59,3/115,9 · 32,5/58,9/70,4 · 27,1/48,1/67,2 |
| Solo la caché | 26,6 ms | 54,6 ms | 73,4 ms | 28,1/58,9/73,4 · 26,6/54,6/146,2 · 25,9/44,2/53,6 |
| **Caché + EN_COLA en paralelo (después)** | **19,5 ms** | **38,0 ms** | **52,3 ms** | 19,5/37,2/46,8 · 20,0/45,0/58,8 · 16,5/38,0/52,3 |
| **Mejora** | **−38 %** | **−35 %** | **−26 %** | |

Los datos crudos están en `docs/carga/medicion-*.json`. La caché sola baja el P50, pero casi no mueve la cola, porque Usuarios ya respondía rápido. Lo que más ayuda es dejar de **sumar** Auditoría y SQS: con los dos en paralelo, el gateway espera solo al más lento de los dos. El cliente de la prueba (PowerShell) no pasa de unas 130 solicitudes por segundo, así que la mejora se ve en la latencia y no en el rendimiento.
