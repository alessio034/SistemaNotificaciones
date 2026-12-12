# Reporte de métricas (R7)

Sistema de Notificaciones Inteligente · Eliecer Marenco · 28 de noviembre de 2026

## Carga usada

Script [`Carga-Notificaciones.ps1`](../Carga-Notificaciones.ps1) contra el sistema levantado con `docker compose` en una PC con Windows 11 y Docker Desktop.

- **200 notificaciones** por corrida, enviadas por **20 clientes a la vez** con el token de Admin.
- 50 de cada tipo (`BIENVENIDA`, `PEDIDO_ENVIADO`, `PAGO_RECIBIDO`, `RESTABLECER_CLAVE`), y cada tipo mitad por CORREO y mitad por SMS (100 por canal).
- Las métricas salen de `GET /metricas/notificaciones?desde=<inicio de la corrida>`, que calcula Auditoría sobre lo registrado. La **latencia** va desde que el gateway acepta la notificación (202) hasta que el canal la envía.
- Los datos crudos de cada corrida están en [`docs/carga/`](carga).

## Métricas de R7 · corrida con fallos simulados

Consumidor con paralelismo 10. Para que se vean los reintentos y la DLQ, se simuló que el proveedor de SMS rechaza el **30 %** de los envíos y el de correo el **5 %**.

| Métrica | Valor |
|---|---|
| Aceptadas (202) | 200 de 200, en 1,4 s; P95 de la respuesta: **28 ms** |
| Enviadas | **199** |
| Fallidas (terminaron en la DLQ después de 3 intentos) | **1** |
| Tasa de éxito total | **99,5 %** |
| Tiempo hasta que las 200 terminaron | 15,6 s |

**Tasa de éxito por canal**

| Canal | Enviadas | Fallidas (DLQ) | Intentos fallidos | Éxito |
|---|---:|---:|---:|---:|
| CORREO | 100 | 0 | 3 | **100,0 %** |
| SMS | 99 | 1 | 33 | **99,0 %** |

Con un 30 % de rechazos, una notificación por SMS llega a la DLQ solo si falla tres veces seguidas: 0,3³ ≈ 2,7 %, o sea unas 3 de 100. En esta corrida fue 1. Los reintentos absorbieron 33 + 3 fallos sin perder nada: lo que no se pudo enviar quedó en la DLQ para reprocesarlo.

**Latencia por tipo (aceptada → enviada)**

| Tipo | N | Promedio | P50 | **P95** | Máx. |
|---|---:|---:|---:|---:|---:|
| BIENVENIDA | 50 | 2 713 ms | 2 074 ms | **8 053 ms** | 13 207 ms |
| PAGO_RECIBIDO | 49 | 2 692 ms | 2 372 ms | **7 282 ms** | 12 690 ms |
| PEDIDO_ENVIADO | 50 | 2 761 ms | 2 030 ms | **7 888 ms** | 13 967 ms |
| RESTABLECER_CLAVE | 50 | 3 002 ms | 2 260 ms | **7 857 ms** | 13 264 ms |

Los cuatro tipos se comportan igual (P50 ≈ 2,0–2,4 s, P95 ≈ 7,3–8,1 s), como se espera: el tipo solo cambia el texto, no el camino. Lo que separa el P50 del P95 son los reintentos. Cada fallo suma unos 5 s, que es el *visibility timeout* de la cola. Por eso el máximo (12,7–14 s) corresponde a notificaciones que fallaron dos veces antes de salir.

## Mejora aplicada: el consumidor procesa cada lote en paralelo

**Problema.** La primera versión de `EnviosService` procesaba los mensajes de uno en uno: enviar (40–250 ms) y luego auditar. Con 200 notificaciones en la cola, la última esperaba a todas las anteriores. La cola crecía mucho más rápido de lo que se vaciaba.

**Cambio.** SQS entrega hasta 10 mensajes por recepción. Ahora el consumidor los procesa a la vez con `Parallel.ForEachAsync`. El grado de paralelismo se configura con `Envios:Paralelismo` (variable `ENVIOS_PARALELISMO`). La idempotencia se mantiene: `ControlDuplicados.Reservar` evita que dos copias del mismo mensaje se procesen al mismo tiempo.

**Medición.** La misma carga de 200 notificaciones, sin fallos simulados, cambiando solo el paralelismo:

```powershell
.\Carga-Notificaciones.ps1 -Paralelismo 1  -Etiqueta antes-paralelismo-1
.\Carga-Notificaciones.ps1 -Paralelismo 10 -Etiqueta despues-paralelismo-10
```

| | Antes (paralelismo 1) | Después (paralelismo 10) | Efecto |
|---|---:|---:|---:|
| Las 200 terminaron en | 28,8 s | **6,6 s** | **4,4 veces más rápido** |
| P95 · BIENVENIDA | 24 916 ms | **3 865 ms** | −84 % |
| P95 · PAGO_RECIBIDO | 25 119 ms | **3 885 ms** | −85 % |
| P95 · PEDIDO_ENVIADO | 25 457 ms | **3 769 ms** | −85 % |
| P95 · RESTABLECER_CLAVE | 25 341 ms | **3 743 ms** | −85 % |
| P50 (todos los tipos) | 12,9–13,6 s | **2,1–2,2 s** | −84 % |
| Respuesta 202 al cliente (P95) | 34 ms | 34 ms | sin cambio |
| Enviadas / fallidas | 200 / 0 | 200 / 0 | sin cambio |

**Lectura.** La aceptación (202) no cambió, y era lo esperado: el gateway nunca espera el envío (R3). Lo que mejoró fue el tiempo en la cola, que es casi toda la latencia de punta a punta. Con un solo hilo, la latencia crecía con la posición en la cola: el P50 era la mitad del tiempo total. Con 10 a la vez, el consumidor vacía la cola casi al ritmo en que el gateway la llena.

**Siguiente mejora posible.** Varias copias de `EnviosService` leyendo la misma cola (SQS reparte los mensajes entre ellas), o bajar el *visibility timeout* para que los reintentos no sumen 5 s cada uno. Lo segundo bajaría el P95 de la corrida con fallos.

## Cómo repetirlo

```powershell
cd Infrastructure; docker compose up -d --build; cd ..
.\Carga-Notificaciones.ps1 -Paralelismo 1  -Etiqueta antes-paralelismo-1
.\Carga-Notificaciones.ps1 -Paralelismo 10 -Etiqueta despues-paralelismo-10
.\Carga-Notificaciones.ps1 -FalloSms 0.3 -FalloCorreo 0.05 -Etiqueta con-fallos-simulados
```

Mientras corre, el tablero <http://localhost:5000/tablero.html> muestra las mismas métricas en vivo.

## Después de la Tarea 3 (observabilidad)

- Las mismas métricas se publican también en **CloudWatch** cada 10 s, con **P50, P95 y P99** por tipo y los dos SLO con sus alarmas predictivas. Ver la sección [Observabilidad del README](../README.md#observabilidad-tarea-3).
- Una segunda mejora medida, esta vez en el gateway: caché de destinatarios y EN_COLA en paralelo bajaron la aceptación de P50/P95/P99 = 31,6 / 58,9 / 70,4 ms a **19,5 / 38,0 / 52,3 ms**. Ver [`COSTOS.md`](../COSTOS.md).
