#Requires -Version 7
# Carga-Notificaciones.ps1 · prueba de carga para el reporte de métricas (R7).
# Manda N notificaciones (mitad correo, mitad SMS, los cuatro tipos), espera a que todas terminen
# (ENVIADA o DLQ) y muestra las métricas de esa corrida. Guarda el resultado en docs/carga/<Etiqueta>.json.
#
#   .\Carga-Notificaciones.ps1                                   # 200 notificaciones, como esté el sistema
#   .\Carga-Notificaciones.ps1 -Paralelismo 1 -Etiqueta antes    # reinicia EnviosService procesando de a uno
#   .\Carga-Notificaciones.ps1 -FalloSms 0.3 -FalloCorreo 0.05   # con fallos simulados en los canales
param(
    [int]$Cantidad = 200,
    [int]$Concurrencia = 20,
    [int]$Paralelismo = 0,            # 0 = no tocar EnviosService
    [double]$FalloSms = 0,
    [double]$FalloCorreo = 0,
    [string]$Etiqueta = "carga",
    [string]$Gateway = "http://localhost:5000",
    [string]$Envios = "http://localhost:5003"
)
$ErrorActionPreference = "Stop"
$raiz = $PSScriptRoot

if ($Paralelismo -gt 0) {
    Write-Host "Reiniciando EnviosService con Envios__Paralelismo=$Paralelismo…" -ForegroundColor Cyan
    $env:ENVIOS_PARALELISMO = $Paralelismo
    docker compose -f "$raiz/Infrastructure/docker-compose.yml" up -d envios 2>&1 | Out-Null
    Remove-Item Env:ENVIOS_PARALELISMO
    $limite = (Get-Date).AddSeconds(60)
    do { Start-Sleep -Seconds 2; $ok = try { (Invoke-RestMethod "$Envios/health").estado -eq "ok" } catch { $false } } until ($ok -or (Get-Date) -gt $limite)
    Start-Sleep -Seconds 3   # que el consumidor encuentre la cola
}

Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&caido=false&tasaFallo=$FalloSms" | Out-Null
Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=CORREO&caido=false&tasaFallo=$FalloCorreo" | Out-Null

$token = (Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
    -Body '{"email":"admin@example.com","clave":"Admin2026!"}').token
$tipos = @(
    @{ tipo = "PEDIDO_ENVIADO"; datos = @{ pedido = "3001"; dias = "2" } },
    @{ tipo = "BIENVENIDA"; datos = @{} },
    @{ tipo = "PAGO_RECIBIDO"; datos = @{ pedido = "3002"; monto = "¢18 900" } },
    @{ tipo = "RESTABLECER_CLAVE"; datos = @{ codigo = "731205" } })

Start-Sleep -Milliseconds 200
$desde = (Get-Date).ToUniversalTime().ToString("o")
Write-Host "Enviando $Cantidad notificaciones ($Concurrencia a la vez)…" -ForegroundColor Cyan
$reloj = [Diagnostics.Stopwatch]::StartNew()
$respuestas = 1..$Cantidad | ForEach-Object -ThrottleLimit $Concurrencia -Parallel {
    $t = ($using:tipos)[[math]::Floor($_ / 2) % 4]   # cada tipo sale la mitad por correo y la mitad por SMS
    $cuerpo = @{ usuarioId = 2; canal = @("CORREO", "SMS")[$_ % 2]; tipo = $t.tipo; datos = $t.datos } | ConvertTo-Json -Depth 5
    $r0 = [Diagnostics.Stopwatch]::StartNew()
    $r = Invoke-WebRequest -Method Post "$($using:Gateway)/api/v1/notificaciones" -Headers @{ Authorization = "Bearer $($using:token)" } `
        -ContentType "application/json" -Body $cuerpo -SkipHttpErrorCheck
    [pscustomobject]@{ Status = [int]$r.StatusCode; Ms = $r0.Elapsed.TotalMilliseconds }
}
$segAceptar = [math]::Round($reloj.Elapsed.TotalSeconds, 2)
$aceptadas = @($respuestas | Where-Object Status -eq 202).Count
$lat = @($respuestas.Ms | Sort-Object)
$p95Cliente = [math]::Round($lat[[math]::Ceiling(0.95 * $lat.Count) - 1], 1)
Write-Host ("Aceptadas: {0}/{1} en {2} s · P95 de la respuesta 202 vista por el cliente: {3} ms" -f $aceptadas, $Cantidad, $segAceptar, $p95Cliente)

Write-Host "Esperando a que todas terminen (ENVIADA o DLQ)…" -ForegroundColor Cyan
$limite = (Get-Date).AddMinutes(5)
do {
    Start-Sleep -Seconds 1
    $m = Invoke-RestMethod "$Gateway/metricas/notificaciones?desde=$desde"
} until (($m.envios.enviadas + $m.envios.fallidas) -ge $aceptadas -or (Get-Date) -gt $limite)
$segTotal = [math]::Round($reloj.Elapsed.TotalSeconds, 1)

# Deja los canales como estaban.
Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&tasaFallo=0" | Out-Null
Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=CORREO&tasaFallo=0" | Out-Null

$e = $m.envios
Write-Host ""
Write-Host ("== {0} · {1} notificaciones · terminaron en {2} s ==" -f $Etiqueta, $Cantidad, $segTotal) -ForegroundColor Green
Write-Host ("Enviadas {0} · fallidas (DLQ) {1} · tasa de éxito {2:P1} · duplicados evitados {3}" -f $e.enviadas, $e.fallidas, $e.tasaExito, $e.duplicadosEvitados)
$e.porCanal | Format-Table canal, enviadas, fallidas, intentosFallidos, @{ n = "exito"; e = { "{0:P1}" -f $_.tasaExito } } -AutoSize | Out-Host
$e.latenciaPorTipo | Format-Table tipo, enviadas, promedioMs, p50Ms, p95Ms, maxMs -AutoSize | Out-Host

$carpeta = Join-Path $raiz "docs/carga"
New-Item -ItemType Directory -Force $carpeta | Out-Null
[ordered]@{
    etiqueta = $Etiqueta; fecha = (Get-Date).ToString("s"); cantidad = $Cantidad; concurrencia = $Concurrencia
    paralelismoConsumidor = if ($Paralelismo -gt 0) { $Paralelismo } else { "sin cambiar" }
    falloSimulado = @{ sms = $FalloSms; correo = $FalloCorreo }
    aceptadas = $aceptadas; segundosAceptar = $segAceptar; p95Respuesta202Ms = $p95Cliente; segundosHastaTerminar = $segTotal
    metricas = $m
} | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 (Join-Path $carpeta "$Etiqueta.json")
Write-Host "Guardado en docs/carga/$Etiqueta.json"
