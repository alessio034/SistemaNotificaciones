#Requires -Version 7
# Probar-Proyecto.ps1 · autoverificación del Sistema de Notificaciones Inteligente (R1–R5 y R7).
# Uso (PowerShell 7, desde la carpeta del repositorio, con «docker compose up -d --build» hecho):
#     .\Probar-Proyecto.ps1                 # todo (tarda unos 2 minutos: apaga y enciende Plantillas)
#     .\Probar-Proyecto.ps1 -SinCircuito    # sin la prueba de R5 (no apaga nada)
param(
    [string]$Gateway = "http://localhost:5000",
    [string]$Envios = "http://localhost:5003",
    [switch]$SinCircuito
)

$ErrorActionPreference = "Stop"
$script:pasa = 0; $script:total = 0

function Prueba([string]$nombre, [bool]$ok, [string]$detalle = "") {
    $script:total++
    if ($ok) { $script:pasa++; Write-Host ("PASA   {0}" -f $nombre) -ForegroundColor Green }
    else     { Write-Host ("FALLA  {0}  {1}" -f $nombre, $detalle) -ForegroundColor Yellow }
}

function Login([string]$correo, [string]$clave) {
    (Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
        -Body (@{ email = $correo; clave = $clave } | ConvertTo-Json)).token
}

# POST /api/v1/notificaciones → objeto con Status, Ms, Json y RetryAfter.
function Notificar($cuerpo, [string]$token, [string]$clave = $null) {
    $h = @{}
    if ($token) { $h.Authorization = "Bearer $token" }
    if ($clave) { $h["Idempotency-Key"] = $clave }
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-WebRequest -Method Post "$Gateway/api/v1/notificaciones" -Headers $h -ContentType "application/json" `
        -Body ($cuerpo | ConvertTo-Json -Depth 5) -SkipHttpErrorCheck
    $reloj.Stop()
    # Con application/problem+json, PowerShell entrega el contenido como bytes: se pasa a texto.
    $texto = if ($r.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($r.Content) } else { "$($r.Content)" }
    $json = $null; try { $json = $texto | ConvertFrom-Json } catch { }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Ms = [int]$reloj.ElapsedMilliseconds; Json = $json; RetryAfter = "$($r.Headers['Retry-After'])" }
}

# Estado del circuito de un servicio en el gateway. (Invoke-RestMethod devuelve la lista entera como un solo objeto.)
function Circuito([string]$servicio) {
    $lista = Invoke-RestMethod "$Gateway/metricas/resiliencia"
    $lista | ForEach-Object { $_ } | Where-Object servicio -eq $servicio
}

function Estado([string]$id, [string]$token) {
    $r = Invoke-WebRequest "$Gateway/api/v1/notificaciones/$id" -Headers @{ Authorization = "Bearer $token" } -SkipHttpErrorCheck
    if ($r.StatusCode -eq 200) { $r.Content | ConvertFrom-Json } else { $null }
}

# Espera hasta que la notificación llegue a uno de los estados pedidos (o se acabe el tiempo).
function EsperarEstado([string]$id, [string]$token, [string[]]$estados, [int]$segundos) {
    $limite = (Get-Date).AddSeconds($segundos)
    do {
        $n = Estado $id $token
        if ($n -and $estados -contains $n.estado) { return $n }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $limite)
    return $n
}

try { Invoke-RestMethod "$Gateway/health" | Out-Null }
catch { Write-Host "El gateway no responde en $Gateway. ¿Corrió «docker compose up -d --build» en Infrastructure?" -ForegroundColor Red; exit 1 }

$admin = Login "admin@example.com" "Admin2026!"
$cliente = Login "user@example.com" "Cliente2026!"
$pedido = @{ usuarioId = 2; canal = "CORREO"; tipo = "PEDIDO_ENVIADO"; datos = @{ pedido = "1001"; dias = "2" } }

# ── R1 · Endpoint, JWT y validación ──────────────────────────────────────────
$r = Notificar $pedido $admin
Prueba "R1  POST con token responde 202 con un id" ($r.Status -eq 202 -and $r.Json.id) "($($r.Status))"
$idCorreo = $r.Json.id

$r = Notificar $pedido $null
Prueba "R1  Sin token responde 401" ($r.Status -eq 401) "($($r.Status))"

$r = Notificar @{ usuarioId = 2; canal = "FAX"; tipo = "BIENVENIDA" } $admin
Prueba "R1  Canal inválido responde 400" ($r.Status -eq 400) "($($r.Status))"

$r = Notificar @{ usuarioId = 2; canal = "SMS"; tipo = "PEDIDO_ENVIADO"; datos = @{ pedido = "1001" } } $admin
Prueba "R1  Falta una variable de la plantilla ({dias}) responde 400" ($r.Status -eq 400 -and "$($r.Json.errors.datos)" -match "dias") "($($r.Status))"

$r = Notificar @{ usuarioId = 2; canal = "SMS"; tipo = "NO_EXISTE" } $admin
Prueba "R1  Tipo de plantilla que no existe responde 400" ($r.Status -eq 400) "($($r.Status))"

# ── R2 · Usuarios, Plantillas y Auditoría ───────────────────────────────────
$r = Notificar @{ usuarioId = 99999; canal = "CORREO"; tipo = "BIENVENIDA" } $admin
Prueba "R2  Destinatario que no existe en Usuarios responde 404" ($r.Status -eq 404) "($($r.Status))"

$r = Notificar @{ usuarioId = 1; canal = "CORREO"; tipo = "BIENVENIDA" } $cliente
Prueba "R2  Un Cliente no puede notificar a otro usuario (403)" ($r.Status -eq 403) "($($r.Status))"

$n = EsperarEstado $idCorreo $admin @("ENVIADA") 20
Prueba "R2  El correo se envió y Auditoría lo registró (EN_COLA → ENVIADA)" ($n.estado -eq "ENVIADA" -and ($n.historial.estado -contains "EN_COLA")) "($($n.estado))"

$r = Notificar @{ usuarioId = 2; canal = "SMS"; tipo = "PAGO_RECIBIDO"; datos = @{ pedido = "1001"; monto = "¢25 000" } } $admin
$n = if ($r.Status -eq 202) { EsperarEstado $r.Json.id $admin @("ENVIADA") 20 }
Prueba "R3  El segundo canal (SMS) también envía" ($n.estado -eq "ENVIADA" -and $n.destino -like "+506*") "($($n.estado))"

# ── R3 · Cien solicitudes seguidas ──────────────────────────────────────────
$desde = (Get-Date).ToUniversalTime().ToString("o")
$tipos = @(
    @{ tipo = "PEDIDO_ENVIADO"; datos = @{ pedido = "2001"; dias = "3" } },
    @{ tipo = "BIENVENIDA"; datos = @{} },
    @{ tipo = "PAGO_RECIBIDO"; datos = @{ pedido = "2002"; monto = "¢12 500" } },
    @{ tipo = "RESTABLECER_CLAVE"; datos = @{ codigo = "482913" } })
$reloj = [Diagnostics.Stopwatch]::StartNew()
$codigos = 1..100 | ForEach-Object -ThrottleLimit 20 -Parallel {
    $t = ($using:tipos)[[math]::Floor($_ / 2) % 4]   # cada tipo sale la mitad por correo y la mitad por SMS
    $cuerpo = @{ usuarioId = 2; canal = @("CORREO", "SMS")[$_ % 2]; tipo = $t.tipo; datos = $t.datos } | ConvertTo-Json -Depth 5
    (Invoke-WebRequest -Method Post "$($using:Gateway)/api/v1/notificaciones" -Headers @{ Authorization = "Bearer $($using:admin)" } `
        -ContentType "application/json" -Body $cuerpo -SkipHttpErrorCheck).StatusCode
}
$msAceptar = $reloj.ElapsedMilliseconds
$aceptadas = ($codigos | Where-Object { $_ -eq 202 }).Count
Prueba "R3  Cien solicitudes seguidas: 100 aceptadas (202) en $msAceptar ms, sin esperar el envío" ($aceptadas -eq 100) "($aceptadas aceptadas)"

$limite = (Get-Date).AddSeconds(60)
do {
    $m = Invoke-RestMethod "$Gateway/metricas/notificaciones?desde=$desde"
    if ($m.envios.enviadas -ge 100) { break }
    Start-Sleep -Seconds 1
} while ((Get-Date) -lt $limite)
Prueba "R3  …y las 100 terminan auditadas como ENVIADA ($($m.envios.enviadas) de 100, $([int]$reloj.Elapsed.TotalSeconds) s)" ($m.envios.enviadas -ge 100) ""

# ── R4 · Idempotencia ───────────────────────────────────────────────────────
$clave = "prueba-duplicado-" + (Get-Random)
$r1 = Notificar $pedido $admin $clave
$r2 = Notificar $pedido $admin $clave
Prueba "R4  La misma Idempotency-Key devuelve el mismo id" ($r1.Status -eq 202 -and $r2.Status -eq 202 -and $r1.Json.id -eq $r2.Json.id) ""
$idDup = $r1.Json.id
$limite = (Get-Date).AddSeconds(25)
do {
    $n = Estado $idDup $admin
    if ($n.estado -eq "ENVIADA" -and ($n.historial.estado -contains "DUPLICADA")) { break }
    Start-Sleep -Milliseconds 500
} while ((Get-Date) -lt $limite)
$vecesEnviada = @((Invoke-RestMethod "$Envios/envios") | Where-Object { $_.notificacionId -eq $idDup }).Count
Prueba "R4  El mensaje duplicado llega a la cola dos veces pero se envía UNA sola ($vecesEnviada)" ($vecesEnviada -eq 1 -and ($n.historial.estado -contains "DUPLICADA")) "(estado $($n.estado))"

# ── R4 · DLQ ────────────────────────────────────────────────────────────────
$dlqAntes = (Invoke-RestMethod "$Envios/colas").'notificaciones-envios-dlq (visibles)'
Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&caido=true" | Out-Null
try {
    $r = Notificar @{ usuarioId = 2; canal = "SMS"; tipo = "BIENVENIDA" } $admin
    $n = EsperarEstado $r.Json.id $admin @("DLQ") 45
    Prueba "R4  Con el SMS caído, el envío falla 3 veces y termina en la DLQ ($($n.intentos) intentos)" ($n.estado -eq "DLQ" -and $n.intentos -eq 3) "($($n.estado))"
    # SQS lo mueve a la DLQ en la 4.ª recepción, cuando vence el visibility timeout (5 s) del tercer fallo.
    $limite = (Get-Date).AddSeconds(20)
    do {
        $enDlq = (Invoke-RestMethod "$Envios/colas").'notificaciones-envios-dlq (visibles)'
        if ($enDlq -gt $dlqAntes) { break }
        Start-Sleep -Seconds 1
    } while ((Get-Date) -lt $limite)
    Prueba "R4  El mensaje está en notificaciones-envios-dlq ($enDlq; antes había $dlqAntes)" ($enDlq -gt $dlqAntes) ""
}
finally {
    Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&caido=false" | Out-Null
}
Invoke-RestMethod -Method Post "$Envios/dlq/reprocesar" | Out-Null
$n = EsperarEstado $r.Json.id $admin @("ENVIADA") 20
Prueba "R4  Al reprocesar la DLQ con el SMS de vuelta, se envía" ($n.estado -eq "ENVIADA") "($($n.estado))"

# ── R5 · Reintentos y circuit breaker ───────────────────────────────────────
if (-not $SinCircuito) {
    Write-Host "Apagando Plantillas (sn-plantillas-grpc)…" -ForegroundColor Cyan
    docker stop sn-plantillas-grpc | Out-Null
    try {
        $antes = (Circuito "plantillas").reintentos
        $primera = Notificar $pedido $admin
        $despues = (Circuito "plantillas").reintentos
        Prueba "R5  Con Plantillas apagado, el gateway reintenta con backoff ($($despues - $antes) reintentos) y responde $($primera.Status)" `
            (($despues - $antes) -ge 3 -and $primera.Status -in 503, 504) "($($primera.Status) en $($primera.Ms) ms)"

        # Se repite hasta que el circuito se abre; la solicitud que lo abre todavía esperó su intento.
        # La SIGUIENTE ya no llama a Plantillas: debe responder al instante.
        for ($i = 0; $i -lt 8; $i++) {
            if ((Notificar $pedido $admin).Json.circuito -eq "abierto") { break }
        }
        $ultima = Notificar $pedido $admin
        Prueba "R5  El circuito se abre: 503 «circuito abierto» en $($ultima.Ms) ms, con Retry-After $($ultima.RetryAfter)" `
            ($ultima.Status -eq 503 -and $ultima.Json.circuito -eq "abierto" -and $ultima.Ms -lt 500 -and $ultima.RetryAfter) "($($ultima.Status), $($ultima.Ms) ms)"
    }
    finally {
        Write-Host "Encendiendo Plantillas y esperando a que el circuito pase a medio abierto (15 s)…" -ForegroundColor Cyan
        docker start sn-plantillas-grpc | Out-Null
    }
    Start-Sleep -Seconds 17
    $r = Notificar $pedido $admin
    $circuito = (Circuito "plantillas").circuito
    Prueba "R5  Con Plantillas de vuelta, el circuito se cierra y responde 202" ($r.Status -eq 202 -and $circuito -eq "cerrado") "($($r.Status), circuito $circuito)"
}

# ── R7 · Métricas ───────────────────────────────────────────────────────────
$m = Invoke-RestMethod "$Gateway/metricas/notificaciones"
$canales = @($m.envios.porCanal.canal)
Prueba "R7  Métricas: enviadas $($m.envios.enviadas), fallidas $($m.envios.fallidas), éxito por canal ($($canales -join ', ')) y P95 por tipo ($(@($m.envios.latenciaPorTipo).Count) tipos)" `
    ($m.envios.enviadas -gt 0 -and $canales -contains "CORREO" -and $canales -contains "SMS" -and @($m.envios.latenciaPorTipo).Count -ge 4) ""

Write-Host ""
$color = if ($script:pasa -eq $script:total) { "Green" } else { "Yellow" }
Write-Host ("Resultado: PASA {0}/{1}" -f $script:pasa, $script:total) -ForegroundColor $color
exit ([int]($script:pasa -ne $script:total))
