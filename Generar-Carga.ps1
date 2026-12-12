#Requires -Version 7
# Generar-Carga.ps1 · Tarea 3 · carga continua para ver moverse el tablero y las alarmas.
# Manda unas -PorSegundo notificaciones por segundo durante -Segundos (mitad correo, mitad SMS, los 4 tipos).
#   .\Generar-Carga.ps1                         → 60 s a 10 por segundo
#   .\Generar-Carga.ps1 -Segundos 120 -PorSegundo 20
param(
    [int]$Segundos = 60,
    [int]$PorSegundo = 10,
    [string]$Gateway = "http://localhost:5000"
)
$ErrorActionPreference = "Stop"
$token = (Invoke-RestMethod -Method Post "$Gateway/api/auth/login" -ContentType "application/json" `
    -Body '{"email":"admin@example.com","clave":"Admin2026!"}').token
$tipos = @(
    @{ tipo = "PEDIDO_ENVIADO"; datos = @{ pedido = "4001"; dias = "2" } },
    @{ tipo = "BIENVENIDA"; datos = @{} },
    @{ tipo = "PAGO_RECIBIDO"; datos = @{ pedido = "4002"; monto = "¢9 900" } },
    @{ tipo = "RESTABLECER_CLAVE"; datos = @{ codigo = "120934" } })

$fin = (Get-Date).AddSeconds($Segundos)
$n = 0; $codigos = @{}
Write-Host "Carga: $PorSegundo por segundo durante $Segundos s (Ctrl+C para cortar)…" -ForegroundColor Cyan
while ((Get-Date) -lt $fin) {
    $segundo = [Diagnostics.Stopwatch]::StartNew()
    $r = 1..$PorSegundo | ForEach-Object -ThrottleLimit $PorSegundo -Parallel {
        $i = $_ + $using:n
        $t = ($using:tipos)[[math]::Floor($i / 2) % 4]
        $cuerpo = @{ usuarioId = 2; canal = @("CORREO", "SMS")[$i % 2]; tipo = $t.tipo; datos = $t.datos } | ConvertTo-Json -Depth 4
        [int](Invoke-WebRequest -Method Post "$($using:Gateway)/api/v1/notificaciones" -Headers @{ Authorization = "Bearer $($using:token)" } `
            -ContentType "application/json" -Body $cuerpo -SkipHttpErrorCheck).StatusCode
    }
    foreach ($c in $r) { $codigos[$c] = 1 + ($codigos[$c] ?? 0) }
    $n += $PorSegundo
    $resto = 1000 - $segundo.ElapsedMilliseconds
    if ($resto -gt 0) { Start-Sleep -Milliseconds $resto }
}
Write-Host ("Enviadas {0} solicitudes · códigos: {1}" -f $n, (($codigos.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name)×$($_.Value)" }) -join ", "))
