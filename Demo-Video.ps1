#Requires -Version 7
# Demo-Video.ps1 · guía paso a paso para grabar el video del proyecto final (máximo 5 minutos).
#
# Usted graba la pantalla y narra; el script hace el resto. En cada parte:
#   1. muestra en amarillo lo que puede DECIR (léalo con sus palabras),
#   2. espera a que pulse Enter,
#   3. dispara el caso y muestra el resultado.
#
# Uso (PowerShell 7, en la carpeta del repositorio, con el sistema levantado):
#     .\Demo-Video.ps1               → todo, incluida la alarma predictiva al final
#     .\Demo-Video.ps1 -SinAlarma    → sin la alarma (el video queda más corto)
#
# Antes de grabar: corra el script una vez para ensayar. Para grabar: Win + Alt + R (Xbox Game Bar)
# o Clipchamp → «Grabar pantalla», con el micrófono encendido.
param(
    [switch]$SinAlarma,
    [switch]$SinNavegador,        # para ensayar sin abrir pestañas
    [string]$Gateway = "http://localhost:5000",
    [string]$Envios = "http://localhost:5003",
    [string]$Repo = "https://github.com/alessio034/SistemaNotificaciones"
)
$ErrorActionPreference = "Stop"
$raiz = $PSScriptRoot

# ── Ayudantes de pantalla ─────────────────────────────────────────────────────
function Limpiar { try { Clear-Host } catch { Write-Host "" } }   # sin consola real (ensayo automático) no se puede limpiar
function Seccion([string]$tiempo, [string]$titulo) {
    Limpiar
    Write-Host ""
    Write-Host "  $tiempo · $titulo" -ForegroundColor Cyan
    Write-Host ("  " + "─" * 70) -ForegroundColor DarkCyan
}
function Diga([string]$texto) {
    Write-Host ""
    foreach ($linea in $texto.Trim() -split "`n") { Write-Host "  🎙  $($linea.Trim())" -ForegroundColor Yellow }
    Write-Host ""
}
function Enter([string]$accion) {
    Write-Host "  ▶ Enter para $accion" -ForegroundColor DarkGray -NoNewline
    $null = Read-Host
}
function Abrir([string]$url) { if (-not $SinNavegador) { Start-Process $url } }
function Paso([string]$texto) { Write-Host "  • $texto" -ForegroundColor White }
function Bien([string]$texto) { Write-Host "  ✔ $texto" -ForegroundColor Green }
function Mal([string]$texto) { Write-Host "  ✖ $texto" -ForegroundColor Red }

# ── Ayudantes del sistema ─────────────────────────────────────────────────────
function Login {
    (Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
        -Body '{"email":"admin@example.com","clave":"Admin2026!"}').token
}
function Notificar($cuerpo, [string]$token, [string]$clave) {
    $h = @{}
    if ($token) { $h.Authorization = "Bearer $token" }
    if ($clave) { $h["Idempotency-Key"] = $clave }
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-WebRequest -Method Post "$Gateway/api/v1/notificaciones" -Headers $h -ContentType "application/json" `
        -Body ($cuerpo | ConvertTo-Json -Depth 4) -SkipHttpErrorCheck
    $texto = if ($r.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($r.Content) } else { "$($r.Content)" }
    $json = $null; try { $json = $texto | ConvertFrom-Json } catch { }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Ms = [int]$reloj.ElapsedMilliseconds; Json = $json; RetryAfter = "$($r.Headers['Retry-After'])" }
}
function Estado([string]$id, [string]$token) {
    Invoke-RestMethod "$Gateway/api/v1/notificaciones/$id" -Headers @{ Authorization = "Bearer $token" }
}
function Simular([string]$consulta) { $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canal?$consulta" }
function Circuito([string]$servicio) {
    (Invoke-RestMethod "$Gateway/metricas/resiliencia") | ForEach-Object { $_ } | Where-Object servicio -eq $servicio
}
function UltimaTraza {
    # La traza más reciente de POST api/v1/notificaciones (API v3 de Jaeger).
    $ahora = [DateTime]::UtcNow
    $q = "query.service_name=gateway&query.operation_name=" + [uri]::EscapeDataString("POST api/v1/notificaciones") +
        "&query.start_time_min=" + $ahora.AddMinutes(-2).ToString("yyyy-MM-ddTHH:mm:ssZ") +
        "&query.start_time_max=" + $ahora.AddSeconds(5).ToString("yyyy-MM-ddTHH:mm:ssZ") + "&query.search_depth=10"
    $r = Invoke-RestMethod "http://localhost:16686/api/v3/traces?$q"
    $spans = $r.result.resourceSpans | ForEach-Object { $_.scopeSpans } | ForEach-Object { $_.spans }
    ($spans | Sort-Object { [decimal]$_.startTimeUnixNano } | Select-Object -Last 1).traceId
}
function Alarma([string]$nombre) {
    (docker exec sn-localstack awslocal cloudwatch describe-alarms --alarm-names $nombre --query "MetricAlarms[0].StateValue" --output text).Trim()
}

# ── 0 · Preparación (no se graba) ─────────────────────────────────────────────
Limpiar
Write-Host "`n  Preparación (todavía no grabe)" -ForegroundColor Cyan
try { $null = Invoke-RestMethod "$Gateway/health" }
catch { Mal "El gateway no responde. Levante el sistema: cd Infrastructure; docker compose up -d --build"; exit 1 }
docker start sn-plantillas-grpc | Out-Null
Simular "canal=SMS&caido=false&tasaFallo=0&latenciaMs=0"
Simular "canal=CORREO&caido=false&tasaFallo=0&latenciaMs=0"
$token = Login
# Calentamiento con OTRO destinatario (el 1): así el usuario 2 no está en la caché y la traza muestra a Usuarios.
$null = Notificar @{ usuarioId = 1; canal = "CORREO"; tipo = "BIENVENIDA" } $token
$null = Invoke-RestMethod -Method Post "$Envios/dlq/reprocesar"
Bien "Sistema listo: sesión de Admin iniciada, canales normales, Plantillas encendido."
Paso "Se abren en el navegador: el README (diagrama), el tablero y Jaeger."
Abrir "$Repo#arquitectura"
Abrir "$Gateway/tablero.html"
Abrir "http://localhost:16686"
Write-Host ""
Write-Host "  Acomode las ventanas: esta terminal a un lado y el navegador al otro." -ForegroundColor White
Write-Host "  Cuando esté listo, EMPIECE A GRABAR (Win + Alt + R) y pulse Enter." -ForegroundColor Green
$null = Read-Host

$carga = $null
try {
    # ── 1 · Qué es (0:00 – 0:30) ──────────────────────────────────────────────
    Seccion "0:00" "Qué es el sistema"
    Paso "Muestre en el navegador el diagrama del README."
    Diga @"
Este es el Sistema de Notificaciones Inteligente, mi proyecto final de Microservicios.
Un cliente pide una notificación por REST; el gateway valida al destinatario en Usuarios
y arma el texto con Plantillas, las dos por gRPC. El envío va por una cola SQS: el gateway
responde al instante y un consumidor la envía por correo o SMS y la registra en Auditoría.
"@
    Enter "pedir la primera notificación"

    # ── 2 · De punta a punta (0:30 – 1:30) ─────────────────────────────────────
    Seccion "0:30" "Una notificación de punta a punta (R1, R2, R3)"
    $pedido = @{ usuarioId = 2; canal = "CORREO"; tipo = "PEDIDO_ENVIADO"; datos = @{ pedido = "1001"; dias = "2" } }
    Paso "POST /api/v1/notificaciones  {usuarioId: 2, canal: CORREO, tipo: PEDIDO_ENVIADO, pedido: 1001}"
    $r = Notificar $pedido $token
    Bien ("HTTP {0} en {1} ms · id {2} · estado {3}" -f $r.Status, $r.Ms, $r.Json.id, $r.Json.estado)
    Diga "El gateway responde 202 en milisegundos: la notificación quedó en la cola, todavía no se envió."
    Start-Sleep -Seconds 2
    $n = Estado $r.Json.id $token
    Bien ("GET /api/v1/notificaciones/{{id}} → {0} · latencia {1} ms" -f $n.estado, $n.latenciaMs)
    $n.historial | ForEach-Object { Paso ("   {0,-9} intento {1} · {2}" -f $_.estado, $_.intento, $_.detalle) }
    $envio = (Invoke-RestMethod "$Envios/envios") | ForEach-Object { $_ } | Where-Object notificacionId -eq $r.Json.id | Select-Object -First 1
    if ($envio) { Paso "   Texto enviado: «$($envio.asunto) · $($envio.cuerpo)»" }
    Diga "Auditoría la registró: primero EN_COLA y después ENVIADA. El texto lo armó Plantillas."
    Enter "abrir la traza en Jaeger"

    Start-Sleep -Seconds 2
    $traza = UltimaTraza
    if ($traza) { Abrir "http://localhost:16686/trace/$traza"; Bien "Traza $traza abierta en Jaeger." }
    Diga @"
En Jaeger, la notificación es UNA sola traza: gateway, usuarios, plantillas, la publicación
en la cola, el consumidor y auditoría. La traza no se parte en la cola porque el traceparent
viaja dentro del mensaje de SQS.
"@
    Enter "mostrar los errores de validación"

    $sinToken = Notificar $pedido $null
    $malo = Notificar @{ usuarioId = 2; canal = "FAX"; tipo = "BIENVENIDA" } $token
    Bien ("Sin token → HTTP {0}" -f $sinToken.Status)
    Bien ("Canal FAX → HTTP {0} · {1}" -f $malo.Status, (($malo.Json.errors.PSObject.Properties | ForEach-Object { $_.Value }) -join " "))
    Diga "Sin token responde 401 y con datos inválidos, 400, con el detalle del error."
    Enter "pasar al fallo que termina en la DLQ"

    # ── 3 · DLQ e idempotencia (1:30 – 2:30) ───────────────────────────────────
    Seccion "1:30" "Un fallo que termina en la DLQ (R4)"
    Simular "canal=SMS&caido=true"
    Mal "Simulación: el proveedor de SMS está CAÍDO (cada envío falla)."
    $r = Notificar @{ usuarioId = 2; canal = "SMS"; tipo = "BIENVENIDA" } $token
    Bien ("POST por SMS → HTTP {0} · id {1}" -f $r.Status, $r.Json.id)
    Diga "El gateway la acepta igual. El consumidor intenta enviarla; si falla, NO borra el mensaje y SQS lo entrega otra vez a los 5 segundos."
    $visto = ""; $limite = (Get-Date).AddSeconds(45)
    do {
        $n = Estado $r.Json.id $token
        $ultimo = "$($n.estado) · intentos $($n.intentos)"
        if ($ultimo -ne $visto) { Paso ("{0:HH:mm:ss}  {1}" -f (Get-Date), $ultimo); $visto = $ultimo }
        if ($n.estado -eq "DLQ") { break }
        Start-Sleep -Milliseconds 700
    } while ((Get-Date) -lt $limite)
    Start-Sleep -Seconds 6
    $dlq = (Invoke-RestMethod "$Envios/colas").'notificaciones-envios-dlq (visibles)'
    Mal "Falló 3 veces (maxReceiveCount = 3) y SQS la movió a la DLQ · mensajes en la DLQ: $dlq"
    Diga "Después de tres intentos, SQS la mueve a la cola de mensajes muertos. No se pierde: queda guardada."
    Enter "arreglar el SMS y reprocesar la DLQ"

    Simular "canal=SMS&caido=false"
    $dev = (Invoke-RestMethod -Method Post "$Envios/dlq/reprocesar").devueltos
    Bien "SMS restaurado · reprocesar la DLQ devolvió $dev mensaje(s) a la cola."
    Start-Sleep -Seconds 3
    Bien ("Estado ahora: {0}" -f (Estado $r.Json.id $token).estado)
    Diga "Con el proveedor de vuelta, se reprocesa la DLQ y la notificación sale."
    Enter "mostrar la idempotencia"

    $clave = "video-" + (Get-Random)
    $d1 = Notificar $pedido $token $clave
    $d2 = Notificar $pedido $token $clave
    Bien ("Misma Idempotency-Key dos veces → ids {0} y {1}" -f $d1.Json.id.Substring(0, 8), $d2.Json.id.Substring(0, 8))
    Start-Sleep -Seconds 7
    $h = (Estado $d1.Json.id $token).historial.estado
    Bien ("Historial: {0} · ENVIADA {1} vez" -f ($h -join " → "), @($h | Where-Object { $_ -eq "ENVIADA" }).Count)
    Diga "Si el mismo mensaje llega dos veces, el consumidor lo reconoce por su id y no lo envía otra vez: queda como DUPLICADA."
    Enter "apagar Plantillas y ver el circuito"

    # ── 4 · Circuito abierto (2:30 – 3:30) ─────────────────────────────────────
    Seccion "2:30" "Reintentos y circuito abierto (R5)"
    docker stop sn-plantillas-grpc | Out-Null
    Mal "docker stop sn-plantillas-grpc · Plantillas está APAGADO"
    $antes = [int](Circuito "plantillas").reintentos
    $p = Notificar $pedido $token
    $reintentos = [int](Circuito "plantillas").reintentos - $antes
    Paso ("1.ª solicitud → HTTP {0} en {1} ms (reintentó con backoff: {2} reintentos)" -f $p.Status, $p.Ms, $reintentos)
    Diga "El gateway reintenta tres veces con espera exponencial antes de rendirse."
    for ($i = 0; $i -lt 8 -and $p.Json.circuito -ne "abierto"; $i++) { $p = Notificar $pedido $token }
    $p = Notificar $pedido $token
    Mal ("Siguiente → HTTP {0} en {1} ms · «{2}» · Retry-After: {3} s" -f $p.Status, $p.Ms, $p.Json.title, $p.RetryAfter)
    Paso ("Circuito de plantillas: {0} (también se ve en el tablero, panel «Circuitos»)" -f (Circuito "plantillas").circuito)
    Diga "Después de varias fallas, el circuito se abre: el gateway responde 503 al instante, con un error claro, sin esperar a un servicio caído."
    Enter "volver a encender Plantillas"

    docker start sn-plantillas-grpc | Out-Null
    Bien "docker start sn-plantillas-grpc"
    for ($s = 17; $s -gt 0; $s--) { Write-Host "`r  … el circuito pasa a medio abierto en $s s " -NoNewline -ForegroundColor DarkGray; Start-Sleep 1 }
    Write-Host ""
    $p = Notificar $pedido $token
    Bien ("POST → HTTP {0} · circuito {1}" -f $p.Status, (Circuito "plantillas").circuito)
    Diga "A los 15 segundos el circuito deja pasar una prueba; Plantillas responde y se cierra solo."
    Enter "mostrar el pipeline"

    # ── 5 · Pipeline (3:30 – 4:15) ─────────────────────────────────────────────
    Seccion "3:30" "Pipeline de GitHub Actions (R6)"
    if (-not $SinAlarma) {
        # Mientras se muestra el pipeline, se prepara la alarma: carga con 30 % de fallas en el SMS.
        $carga = Start-Job { & "$using:raiz/Generar-Carga.ps1" -Segundos 180 -PorSegundo 6 }
        Start-Sleep -Seconds 3
        Simular "canal=SMS&tasaFallo=0.3"
    }
    Abrir "$Repo/actions"
    Paso "Abra la última ejecución de «ci»: compilar-y-probar (44 pruebas) y publicar-imagenes en verde."
    Paso "Después, la de «plantillas»: smoke test de la imagen publicada."
    Diga @"
En cada push, GitHub Actions compila, corre 44 pruebas y publica las imágenes de los cinco
servicios en GitHub Packages. Plantillas tiene además su propio pipeline con un smoke test
de la imagen publicada y una alerta que abre un issue si algo falla.
"@
    Enter "pasar a las métricas"

    # ── 6 · Métricas y alarma (4:15 – 4:50) ────────────────────────────────────
    Seccion "4:15" "Métricas, SLO y alarma predictiva (R7)"
    Paso "Muestre el tablero: enviadas, fallidas, éxito por canal, P50/P95/P99 por tipo y el panel de SLO."
    if (-not $SinAlarma) {
        $estado = Alarma "Predictiva-SLO-Envio"
        $limite = (Get-Date).AddSeconds(90)
        while ($estado -ne "ALARM" -and (Get-Date) -lt $limite) {
            Write-Host "`r  … SMS con 30 % de fallas · alarma Predictiva-SLO-Envio: $estado " -NoNewline -ForegroundColor DarkGray
            Start-Sleep 3; $estado = Alarma "Predictiva-SLO-Envio"
        }
        Write-Host ""
        if ($estado -eq "ALARM") { Mal "Predictiva-SLO-Envio está en ALARM (se ve en el tablero)." } else { Paso "La alarma todavía está en $estado." }
        Diga @"
Cada servicio publica sus métricas en CloudWatch. Con un 30 % de fallas en el SMS, la alarma
predictiva salta porque el presupuesto de error se gasta 14 veces más rápido de lo permitido,
antes de que se acumulen notificaciones perdidas.
"@
    }
    else {
        Diga "Las métricas se publican en CloudWatch, y dos alarmas predictivas vigilan el consumo del presupuesto de error de los SLO."
    }
    Diga "Procesar los mensajes en paralelo bajó el P95 de unos 25 segundos a menos de 4 con 200 notificaciones."
    Enter "terminar"

    Seccion "4:50" "Cierre"
    Diga "El código, el README, la colección de Postman y el reporte están en github.com/alessio034/SistemaNotificaciones. Gracias."
    Write-Host "  Ya puede DETENER LA GRABACIÓN (Win + Alt + R)." -ForegroundColor Green
}
finally {
    # Deja todo como estaba, pase lo que pase.
    if ($carga) { Stop-Job $carga; Remove-Job $carga -Force }
    docker start sn-plantillas-grpc | Out-Null
    try { Simular "canal=SMS&caido=false&tasaFallo=0&latenciaMs=0" } catch { }
    Write-Host "  (Canales y servicios restaurados.)" -ForegroundColor DarkGray
}
