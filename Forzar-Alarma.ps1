#Requires -Version 7
# Forzar-Alarma.ps1 · Tarea 3 (paso 5) · fuerza un problema, espera a que su alarma predictiva pase a ALARM y,
# al quitarlo, a que vuelva a OK. Guarda la salida de describe-alarms en docs/alarmas/.
#   .\Forzar-Alarma.ps1                 → 30 % de fallas en el SMS          → Predictiva-SLO-Envio
#   .\Forzar-Alarma.ps1 -Problema lento → el SMS tarda 6 s en cada envío    → Predictiva-SLO-Latencia
param(
    [ValidateSet("fallas", "lento")] [string]$Problema = "fallas",
    [string]$Envios = "http://localhost:5003",
    [int]$MaxSegundos = 150
)
$ErrorActionPreference = "Stop"
$raiz = $PSScriptRoot
$alarma = if ($Problema -eq "fallas") { "Predictiva-SLO-Envio" } else { "Predictiva-SLO-Latencia" }
$salida = Join-Path $raiz "docs/alarmas"
New-Item -ItemType Directory -Force $salida | Out-Null

function Estado { (docker exec sn-localstack awslocal cloudwatch describe-alarms --alarm-names $alarma --query "MetricAlarms[0].StateValue" --output text).Trim() }
function Guardar([string]$nombre) {
    docker exec sn-localstack awslocal cloudwatch describe-alarms --output table `
        --query "MetricAlarms[].{Alarma:AlarmName,Estado:StateValue,Metrica:MetricName,Umbral:Threshold,Motivo:StateReason}" |
        Set-Content -Encoding utf8 (Join-Path $salida $nombre)
}
function Esperar([string]$objetivo) {
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    while ($reloj.Elapsed.TotalSeconds -lt $MaxSegundos) {
        $e = Estado
        Write-Host ("  {0,5:N0} s · {1}: {2}" -f $reloj.Elapsed.TotalSeconds, $alarma, $e)
        if ($e -eq $objetivo) { return [int]$reloj.Elapsed.TotalSeconds }
        Start-Sleep -Seconds 5
    }
    throw "La alarma no llegó a $objetivo en $MaxSegundos s."
}

Write-Host "1 · Estado inicial: $(Estado)" -ForegroundColor Cyan
# La carga corre en segundo plano todo el tiempo: la alarma necesita tráfico para medir.
$carga = Start-Job { & "$using:raiz/Generar-Carga.ps1" -Segundos ($using:MaxSegundos * 2 + 60) -PorSegundo 6 }
try {
    Start-Sleep -Seconds 15
    if ($Problema -eq "fallas") { $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&tasaFallo=0.3" }
    else { $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&latenciaMs=6000" }
    Write-Host "2 · Problema forzado ($Problema en el SMS). Esperando ALARM…" -ForegroundColor Yellow
    $s = Esperar "ALARM"
    Guardar "describe-alarms-$Problema-ALARM.txt"
    Write-Host "   → ALARM a los $s s del problema." -ForegroundColor Red

    $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&tasaFallo=0&latenciaMs=0"
    Write-Host "3 · Problema quitado. Esperando OK…" -ForegroundColor Cyan
    $s = Esperar "OK"
    Guardar "describe-alarms-$Problema-OK.txt"
    Write-Host "   → OK a los $s s de quitarlo." -ForegroundColor Green
}
finally {
    $null = Invoke-RestMethod -Method Post "$Envios/simulacion/canal?canal=SMS&tasaFallo=0&latenciaMs=0"
    Stop-Job $carga; Remove-Job $carga -Force
}
Write-Host "Avisos que llegaron al tema SNS de alarmas (cola notificaciones-alarmas-buzon):"
docker exec sn-localstack awslocal sqs receive-message --max-number-of-messages 10 `
    --queue-url http://sqs.us-east-1.localhost.localstack.cloud:4566/000000000000/notificaciones-alarmas-buzon `
    --query "length(Messages || ``[]``)" --output text
