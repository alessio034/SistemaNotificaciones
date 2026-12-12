#Requires -Version 7
# Medir-Latencia.ps1 · Tarea 3 · ¿cuánto tarda el gateway en aceptar una notificación? Mide P50, P95 y P99.
# Envía N solicitudes POST /api/v1/notificaciones (C a la vez), mide cada una desde el cliente y guarda el
# resultado en docs/carga/medicion-<Etiqueta>.json. Se usa para medir la optimización antes y después con la
# MISMA carga (docs/COSTOS.md).
#   .\Medir-Latencia.ps1 -Etiqueta antes
#   .\Medir-Latencia.ps1 -Etiqueta despues -Veces 250 -Concurrencia 10
param(
    [int]$Veces = 250,
    [int]$Concurrencia = 10,
    [string]$Etiqueta = "medicion",
    [string]$Gateway = "http://localhost:5000"
)
$ErrorActionPreference = "Stop"

$token = (Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
    -Body '{"email":"admin@example.com","clave":"Admin2026!"}').token
$cuerpo = @{ usuarioId = 2; canal = "CORREO"; tipo = "PEDIDO_ENVIADO"; datos = @{ pedido = "1001"; dias = "2" } } | ConvertTo-Json -Depth 3

# El límite es 300 solicitudes cada 10 s por usuario: se espera a que empiece una ventana nueva.
Start-Sleep -Seconds 11
# Calentamiento: abre las conexiones y llena las cachés; no se cuenta.
1..10 | ForEach-Object { $null = Invoke-WebRequest -Method Post "$Gateway/api/v1/notificaciones" -Headers @{ Authorization = "Bearer $token" } `
    -ContentType "application/json" -Body $cuerpo -SkipHttpErrorCheck }

$reloj = [Diagnostics.Stopwatch]::StartNew()
$r = 1..$Veces | ForEach-Object -ThrottleLimit $Concurrencia -Parallel {
    $t = [Diagnostics.Stopwatch]::StartNew()
    $resp = Invoke-WebRequest -Method Post "$($using:Gateway)/api/v1/notificaciones" -Headers @{ Authorization = "Bearer $($using:token)" } `
        -ContentType "application/json" -Body $using:cuerpo -SkipHttpErrorCheck
    [pscustomobject]@{ Ms = $t.Elapsed.TotalMilliseconds; Status = [int]$resp.StatusCode }
}
$total = $reloj.Elapsed.TotalSeconds

$ok = @($r | Where-Object Status -eq 202)
$orden = @($ok.Ms | Sort-Object)
function P([double]$p) { [math]::Round($orden[[math]::Max(0, [math]::Ceiling($p / 100 * $orden.Count) - 1)], 1) }
$res = [ordered]@{
    etiqueta = $Etiqueta; fecha = (Get-Date).ToString("s"); solicitudes = $Veces; concurrencia = $Concurrencia
    aceptadas = $ok.Count; otras = $Veces - $ok.Count; segundos = [math]::Round($total, 2)
    porSegundo = [math]::Round($Veces / $total, 1)
    p50 = P 50; p95 = P 95; p99 = P 99; promedio = [math]::Round(($orden | Measure-Object -Average).Average, 1); max = P 100
}
"{0}: {1} solicitudes ({2} a la vez) · {3}/s · P50 {4} ms · P95 {5} ms · P99 {6} ms · máx {7} ms · no 202: {8}" -f `
    $Etiqueta, $Veces, $Concurrencia, $res.porSegundo, $res.p50, $res.p95, $res.p99, $res.max, $res.otras

$carpeta = Join-Path $PSScriptRoot "docs/carga"
New-Item -ItemType Directory -Force $carpeta | Out-Null
$res | ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $carpeta "medicion-$Etiqueta.json")
