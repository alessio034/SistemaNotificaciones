using ApiGateway.BFF.Metricas;
using ApiGateway.BFF.Modelos;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Notificaciones.Auditoria;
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
    /// aceptó la notificación a que el canal la envió, con promedio, P50 y P95 por tipo.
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
                    t.Tipo, t.Enviadas, promedioMs = t.LatenciaPromedioMs, p50Ms = t.LatenciaP50Ms, p95Ms = t.LatenciaP95Ms, maxMs = t.LatenciaMaxMs,
                }),
            },
            gateway = notificaciones.Resumen(),
        });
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
