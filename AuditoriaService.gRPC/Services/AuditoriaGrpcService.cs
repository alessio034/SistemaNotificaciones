using System.Globalization;
using AuditoriaService.gRPC.Data;
using AuditoriaService.gRPC.Dominio;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Notificaciones.Auditoria;

namespace AuditoriaService.gRPC.Services;

// Implementación de Protos/auditoria.proto sobre SQL Server (AuditoriaDB).
public class AuditoriaGrpcService(AuditoriaDbContext db, ILogger<AuditoriaGrpcService> log)
    : Notificaciones.Auditoria.AuditoriaService.AuditoriaServiceBase
{
    public override async Task<RegistrarEventoReply> RegistrarEvento(RegistrarEventoRequest r, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(r.NotificacionId) || r.Estado == EstadoNotificacion.EstadoDesconocido)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "notificacion_id y estado son obligatorios."));

        var ct = context.CancellationToken;
        var estado = (Estado)r.Estado;

        // Dos servicios pueden escribir la misma notificación a la vez (el gateway EN_COLA y el consumidor
        // ENVIADA). Si la base rechaza la escritura (clave repetida o rowversion distinta), se lee de nuevo y
        // se reintenta: con las reglas de Transiciones el resultado es el mismo en cualquier orden.
        for (int vuelta = 1; ; vuelta++)
        {
            try
            {
                var reply = await Registrar(r, estado, ct);
                if (!reply.YaRegistrado)
                    log.LogInformation("{Id}: {Estado} (intento {Intento}, {Canal}) → estado actual {Actual}",
                        r.NotificacionId, estado, r.Intento, r.Canal, reply.EstadoActual);
                return reply;
            }
            catch (DbUpdateException ex) when (vuelta < 4)
            {
                log.LogDebug("{Id}: escritura concurrente ({Error}); reintento {Vuelta}", r.NotificacionId, ex.GetType().Name, vuelta);
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<RegistrarEventoReply> Registrar(RegistrarEventoRequest r, Estado estado, CancellationToken ct)
    {
        var n = await db.Notificaciones.FirstOrDefaultAsync(x => x.Id == r.NotificacionId, ct);

        // Idempotencia: el mismo evento (id, estado, intento) ya estaba → no se duplica.
        if (estado != Estado.Duplicada && n is not null &&
            await db.Eventos.AnyAsync(e => e.NotificacionId == r.NotificacionId && e.Estado == estado && e.Intento == r.Intento, ct))
            return new RegistrarEventoReply { YaRegistrado = true, EstadoActual = (EstadoNotificacion)n.Estado };

        var ahora = DateTime.UtcNow;
        if (n is null)
        {
            n = new Notificacion { Id = r.NotificacionId, CreadaEl = Fecha(r.CreadaEl) ?? ahora };
            db.Notificaciones.Add(n);
        }

        // Completa lo que falte (el primer evento que llega puede no traer todo).
        if (string.IsNullOrEmpty(n.Canal)) n.Canal = r.Canal;
        if (string.IsNullOrEmpty(n.Tipo)) n.Tipo = r.Tipo;
        if (string.IsNullOrEmpty(n.Destino)) n.Destino = r.Destino;
        if (n.UsuarioId == 0) n.UsuarioId = r.UsuarioId;
        if (Fecha(r.CreadaEl) is { } creada && creada < n.CreadaEl) n.CreadaEl = creada;

        var anterior = n.Estado;
        n.Estado = Transiciones.Siguiente(anterior, estado);
        n.ActualizadaEl = ahora;
        if (estado is Estado.FalloIntento or Estado.Enviada or Estado.Dlq) n.Intentos = Math.Max(n.Intentos, r.Intento);
        if (estado == Estado.Duplicada) n.Duplicados++;
        if (n.Estado == Estado.Enviada && anterior != Estado.Enviada)
        {
            n.EnviadaEl = ahora;
            n.LatenciaMs = Math.Round((ahora - n.CreadaEl).TotalMilliseconds, 1);
        }

        db.Eventos.Add(new EventoAuditoria
        {
            NotificacionId = r.NotificacionId, Estado = estado, Canal = r.Canal, Tipo = r.Tipo,
            Intento = r.Intento, Detalle = r.Detalle ?? "", Fecha = ahora,
        });
        await db.SaveChangesAsync(ct);
        return new RegistrarEventoReply { YaRegistrado = false, EstadoActual = (EstadoNotificacion)n.Estado };
    }

    public override async Task<NotificacionReply> ConsultarNotificacion(ConsultarNotificacionRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var n = await db.Notificaciones.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.NotificacionId, ct)
            ?? throw new RpcException(new Status(StatusCode.NotFound, $"No hay registro de la notificación {request.NotificacionId}."));

        var reply = new NotificacionReply
        {
            NotificacionId = n.Id, Estado = (EstadoNotificacion)n.Estado, UsuarioId = n.UsuarioId, Canal = n.Canal,
            Tipo = n.Tipo, Destino = n.Destino, Intentos = n.Intentos, CreadaEl = Iso(n.CreadaEl),
            EnviadaEl = n.EnviadaEl is { } e ? Iso(e) : "", LatenciaMs = n.LatenciaMs ?? 0,
        };
        var historial = await db.Eventos.AsNoTracking().Where(x => x.NotificacionId == n.Id)
            .OrderBy(x => x.Fecha).ThenBy(x => x.Id).ToListAsync(ct);
        reply.Historial.AddRange(historial.Select(AReply));
        return reply;
    }

    public override async Task<MetricasReply> ObtenerMetricas(ObtenerMetricasRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var desde = Fecha(request.Desde) ?? DateTime.MinValue;

        var datos = await db.Notificaciones.AsNoTracking().Where(n => n.CreadaEl >= desde)
            .Select(n => new DatosNotificacion(n.Estado, n.Canal, n.Tipo, n.LatenciaMs, n.Duplicados))
            .ToListAsync(ct);
        var fallos = await db.Eventos.AsNoTracking()
            .Where(e => e.Estado == Estado.FalloIntento && e.Fecha >= desde)
            .GroupBy(e => e.Canal).Select(g => new { Canal = g.Key, N = g.LongCount() })
            .ToDictionaryAsync(x => x.Canal, x => x.N, ct);

        var m = CalculadoraMetricas.Calcular(datos, fallos);
        var reply = new MetricasReply
        {
            Total = m.Total, Enviadas = m.Enviadas, Fallidas = m.Fallidas, Pendientes = m.Pendientes,
            DuplicadosEvitados = m.DuplicadosEvitados, TasaExito = m.TasaExito,
        };
        reply.PorCanal.AddRange(m.PorCanal.Select(c => new MetricaCanal
        {
            Canal = c.Canal, Enviadas = c.Enviadas, Fallidas = c.Fallidas, IntentosFallidos = c.IntentosFallidos, TasaExito = c.TasaExito,
        }));
        reply.PorTipo.AddRange(m.PorTipo.Select(t => new MetricaTipo
        {
            Tipo = t.Tipo, Enviadas = t.Enviadas, LatenciaPromedioMs = t.PromedioMs,
            LatenciaP50Ms = t.P50Ms, LatenciaP95Ms = t.P95Ms, LatenciaP99Ms = t.P99Ms, LatenciaMaxMs = t.MaxMs,
        }));
        return reply;
    }

    public override async Task ListarEventos(ListarEventosRequest request, IServerStreamWriter<EventoReply> responseStream, ServerCallContext context)
    {
        int limite = request.Limite <= 0 ? 50 : Math.Min(request.Limite, 500);
        await foreach (var e in db.Eventos.AsNoTracking().OrderByDescending(e => e.Id).Take(limite)
                           .AsAsyncEnumerable().WithCancellation(context.CancellationToken))
            await responseStream.WriteAsync(AReply(e));
    }

    private static EventoReply AReply(EventoAuditoria e) => new()
    {
        NotificacionId = e.NotificacionId, Estado = (EstadoNotificacion)e.Estado, Canal = e.Canal, Tipo = e.Tipo,
        Intento = e.Intento, Detalle = e.Detalle, Fecha = Iso(e.Fecha),
    };

    // La base guarda UTC sin la marca de zona: se le pone antes de convertir a texto.
    private static string Iso(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc).ToString("O");

    private static DateTime? Fecha(string? texto) =>
        DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d : null;
}
