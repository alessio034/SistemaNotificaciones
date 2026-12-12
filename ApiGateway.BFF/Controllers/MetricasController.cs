using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;
using ApiGateway.BFF.Metricas;
using ApiGateway.BFF.Modelos;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Notificaciones.Auditoria;
using Notificaciones.Comun.Observabilidad;
using Notificaciones.Comun.Resiliencia;

namespace ApiGateway.BFF.Controllers;

// R7 · Métricas. Abiertas (sin token) para el tablero (/tablero.html) y la prueba de carga.
// En producción se protegen o se publican solo hacia el sistema de monitoreo.
[ApiController]
[Route("metricas")]
[AllowAnonymous]
public class MetricasController(MetricasProtocolo protocolo, MetricasNotificaciones notificaciones, EventosResiliencia resiliencia) : ControllerBase
{
    /// <summary>R7 · Notificaciones enviadas y fallidas, tasa de éxito por canal y latencia por tipo.</summary>
    /// <remarks>
    /// «envios» lo calcula Auditoría sobre todo lo registrado (o desde «desde»): la latencia va de que el gateway
    /// aceptó la notificación a que el canal la envió, con promedio, P50, P95 y P99 por tipo.
    /// «gateway» es lo que vio el gateway desde que arrancó: aceptadas, rechazadas y cuánto tarda en aceptar.
    /// </remarks>
    /// <param name="desde">Opcional, fecha ISO 8601 UTC: solo notificaciones creadas desde entonces.</param>
    [HttpGet("notificaciones")]
    public async Task<IActionResult> Notificaciones([FromServices] AuditoriaService.AuditoriaServiceClient auditoria,
        [FromQuery] DateTime? desde, CancellationToken ct)
    {
        var m = await auditoria.ObtenerMetricasAsync(new ObtenerMetricasRequest
        {
            Desde = desde?.ToUniversalTime().ToString("O") ?? "",
        }, cancellationToken: ct);

        return Ok(new
        {
            generadoEl = DateTime.UtcNow,
            envios = new
            {
                m.Total, m.Enviadas, m.Fallidas, m.Pendientes, m.DuplicadosEvitados, m.TasaExito,
                porCanal = m.PorCanal.Select(c => new { c.Canal, c.Enviadas, c.Fallidas, c.IntentosFallidos, c.TasaExito }),
                latenciaPorTipo = m.PorTipo.Select(t => new
                {
                    t.Tipo, t.Enviadas, promedioMs = t.LatenciaPromedioMs, p50Ms = t.LatenciaP50Ms, p95Ms = t.LatenciaP95Ms, p99Ms = t.LatenciaP99Ms, maxMs = t.LatenciaMaxMs,
                }),
            },
            gateway = notificaciones.Resumen(),
        });
    }

    /// <summary>Tarea 3 · Los dos SLO: el último consumo de su presupuesto de error y el estado de su alarma predictiva.</summary>
    /// <remarks>
    /// Lo lee de CloudWatch (LocalStack): las métricas ConsumoPresupuestoEnvio y ConsumoPresupuestoLatencia que publica
    /// EnviosService cada 10 s, y las alarmas Predictiva-SLO-* que crea la plantilla de CloudFormation.
    /// Consumo 1 = el presupuesto dura justo los 30 días; 14,4 = se acaba en unos 2 días (umbral de la alarma).
    /// </remarks>
    [HttpGet("slo")]
    public async Task<IActionResult> Slo([FromServices] IAmazonCloudWatch cloudWatch, CancellationToken ct)
    {
        var alarmas = (await cloudWatch.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNamePrefix = "Predictiva-SLO" }, ct))
            .MetricAlarms ?? [];

        async Task<double?> Ultimo(string metrica)
        {
            var r = await cloudWatch.GetMetricStatisticsAsync(new GetMetricStatisticsRequest
            {
                Namespace = MetricasCloudWatch.EspacioNombres, MetricName = metrica,
                Dimensions = [new Dimension { Name = "Servicio", Value = "envios" }],
                StartTime = DateTime.UtcNow.AddMinutes(-2), EndTime = DateTime.UtcNow.AddSeconds(5),
                Period = 10, Statistics = ["Maximum"],
            }, ct);
            return r.Datapoints?.OrderByDescending(d => d.Timestamp).FirstOrDefault()?.Maximum;
        }

        var slos = new[]
        {
            new { nombre = "SLO 1 · envío", objetivo = "99 % de los intentos de envío de cada canal salen al primer intento", metrica = "ConsumoPresupuestoEnvio", alarma = "Predictiva-SLO-Envio" },
            new { nombre = "SLO 2 · latencia", objetivo = "95 % de las notificaciones se envía en menos de 5 s", metrica = "ConsumoPresupuestoLatencia", alarma = "Predictiva-SLO-Latencia" },
        };
        var resultado = new List<object>();
        foreach (var s in slos)
        {
            var a = alarmas.FirstOrDefault(x => x.AlarmName == s.alarma);
            resultado.Add(new
            {
                s.nombre, s.objetivo, s.metrica, consumo = await Ultimo(s.metrica), umbral = a?.Threshold,
                alarma = s.alarma, estado = a?.StateValue?.Value ?? "NO EXISTE", desde = a?.StateUpdatedTimestamp,
            });
        }
        return Ok(resultado);
    }

    /// <summary>Los últimos eventos auditados, del más nuevo al más viejo (para el tablero).</summary>
    [HttpGet("eventos")]
    public async Task<IActionResult> Eventos([FromServices] AuditoriaService.AuditoriaServiceClient auditoria,
        [FromQuery] int limite = 30, CancellationToken ct = default)
    {
        using var llamada = auditoria.ListarEventos(new ListarEventosRequest { Limite = limite }, cancellationToken: ct);
        var lista = new List<object>();
        await foreach (var e in llamada.ResponseStream.ReadAllAsync(ct))
            lista.Add(new { e.NotificacionId, estado = Mapeos.Nombre(e.Estado), e.Canal, e.Tipo, e.Intento, e.Detalle, e.Fecha });
        return Ok(lista);
    }

    /// <summary>R5 · Por servicio gRPC: intentos que salieron a la red, reintentos y estado del circuito.</summary>
    [HttpGet("resiliencia")]
    public IActionResult Resiliencia() => Ok(resiliencia.Resumen());

    /// <summary>Llamadas, errores y latencia por operación: REST (lo que entra) y gRPC (lo que sale).</summary>
    [HttpGet("protocolos")]
    public IActionResult Protocolos() => Ok(protocolo.Resumen());
}
