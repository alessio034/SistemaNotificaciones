# Guion del video (máximo 5 minutos)

El enunciado pide mostrar cuatro cosas: **una solicitud de punta a punta, un fallo que termina en la DLQ, el circuito abierto y el pipeline en verde**. Este guion las cubre en unos 4 min 30 s.

## Antes de grabar

```powershell
cd Infrastructure; docker compose up -d --build; cd ..
```

Deje abiertas estas ventanas:
1. **Swagger** en <http://localhost:5000/swagger>, con sesión de Admin iniciada (`admin@example.com` / `Admin2026!` → Authorize).
2. **Tablero** en <http://localhost:5000/tablero.html>.
3. **pwsh** con `docker logs -f sn-envios`.
4. Otra **pwsh** en la carpeta del repositorio, para los comandos.
5. **GitHub**, en la pestaña Actions del repositorio, con la última ejecución en verde.

## 0:00 – 0:30 · Qué es
- Muestre el diagrama del README: gateway, Usuarios, Plantillas, Auditoría, la cola con su DLQ y el consumidor.
- Una frase: *«El gateway valida y arma el texto de forma síncrona por gRPC; el envío va por SQS y no lo hace esperar.»*

## 0:30 – 1:30 · Una solicitud de punta a punta (R1, R2, R3)
1. En Swagger, `POST /api/v1/notificaciones`:
   ```json
   { "usuarioId": 2, "canal": "CORREO", "tipo": "PEDIDO_ENVIADO", "datos": { "pedido": "1001", "dias": "2" } }
   ```
   Muestre el **202** con el id y el estado `EN_COLA`.
2. En la ventana de logs: aparece `CORREO → user@example.com: «Su pedido 1001 salió»`.
3. `GET /api/v1/notificaciones/{id}`: estado `ENVIADA`, historial `EN_COLA → ENVIADA` y la latencia.
4. En 10 segundos: el mismo POST **sin token** da 401, y con `"canal": "FAX"` da 400.

## 1:30 – 2:30 · Un fallo que termina en la DLQ (R4)
```powershell
Invoke-RestMethod -Method Post "http://localhost:5003/simulacion/canal?canal=SMS&caido=true"
```
1. En Swagger, el mismo POST con `"canal": "SMS"` y `"tipo": "BIENVENIDA"`: responde 202.
2. En los logs: `intento 1 de 3 falló … vuelve a la cola en 5 s`, después el 2 y el 3: `Era el último: SQS lo mueve a la DLQ`.
3. `docker exec sn-localstack bash /scripts/ver-colas.sh`: la DLQ tiene 1 mensaje.
4. `GET /api/v1/notificaciones/{id}`: estado `DLQ`, con 3 `FALLO_INTENTO` en el historial.
5. (Si alcanza el tiempo) Restaure el SMS y reprocese:
   ```powershell
   Invoke-RestMethod -Method Post "http://localhost:5003/simulacion/canal?canal=SMS&caido=false"
   Invoke-RestMethod -Method Post http://localhost:5003/dlq/reprocesar
   ```
   y el estado pasa a `ENVIADA`.
6. Idempotencia, en una frase: *«Si el mismo mensaje llega dos veces, el consumidor lo reconoce por su id y no lo envía de nuevo; queda como DUPLICADA»*. Lo prueba `Probar-Proyecto.ps1`.

## 2:30 – 3:30 · El circuito abierto (R5)
```powershell
docker stop sn-plantillas-grpc
```
1. POST en Swagger: tarda unos segundos (reintentos con backoff) y responde **504**.
2. POST otra vez: **503 al instante**, con `"circuito": "abierto"` y `Retry-After: 15`.
3. En el tablero, el panel *Circuitos* muestra `plantillas` en **abierto**.
4. `docker start sn-plantillas-grpc`, espere 15 s y haga otro POST: **202**, y el circuito vuelve a **cerrado**.

## 3:30 – 4:15 · Pipeline en verde (R6)
- GitHub → Actions → última ejecución de **ci**: `compilar-y-probar` en verde (abra el paso *Probar*: 32 pruebas) y `publicar-imagenes` en verde.
- Pestaña **Packages** del perfil: las imágenes `notificaciones-gateway`, `-plantillas-grpc`, etc.

## 4:15 – 4:45 · Métricas (R7)
- Tablero: enviadas, fallidas, éxito por canal y P95 por tipo.
- Una frase del reporte: *«Procesar cada lote en paralelo bajó el P95 de unos 25 s a menos de 4 s con 200 notificaciones.»*

Cierre: el enlace al repositorio.
