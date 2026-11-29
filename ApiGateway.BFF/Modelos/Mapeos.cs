using System.Globalization;
using Notificaciones.Auditoria;
using Notificaciones.Comun.Mensajeria;
using Notificaciones.Plantillas;

namespace ApiGateway.BFF.Modelos;

// Transformación de datos en el gateway: DTO REST ⇄ mensajes gRPC ⇄ mensaje de la cola.
// Ningún controlador arma un mensaje a mano.
public static class Mapeos
{
    /// <summary>Variables para la plantilla: las del cliente más {nombre}, que sale del usuario destinatario.</summary>
    public static RenderizarPlantillaRequest ARenderizar(CrearNotificacionDto dto, string canal, string nombre)
    {
        var req = new RenderizarPlantillaRequest { Tipo = dto.Tipo.Trim().ToUpperInvariant(), Canal = canal };
        foreach (var (k, v) in dto.Datos ?? []) req.Variables[k.Trim()] = v ?? "";
        req.Variables["nombre"] = nombre;
        return req;
    }

    public static SolicitudEnvio ASolicitud(string id, CrearNotificacionDto dto, string canal, string destino, RenderizarPlantillaReply texto) =>
        new(id, dto.UsuarioId, canal, dto.Tipo.Trim().ToUpperInvariant(), destino, texto.Asunto, texto.Cuerpo, texto.Version, DateTime.UtcNow);

    public static RegistrarEventoRequest AEnCola(SolicitudEnvio s) => new()
    {
        NotificacionId = s.NotificacionId, Estado = EstadoNotificacion.EnCola, UsuarioId = s.UsuarioId, Canal = s.Canal,
        Tipo = s.Tipo, Destino = s.Destino, Intento = 0, CreadaEl = s.CreadaEl.ToString("O"),
        Detalle = $"aceptada por el gateway · plantilla {s.VersionPlantilla}",
    };

    public static NotificacionAceptadaDto AAceptada(SolicitudEnvio s) =>
        new(s.NotificacionId, "EN_COLA", s.Canal, s.Tipo, s.Destino, $"/api/v1/notificaciones/{s.NotificacionId}");

    public static NotificacionDto ADto(NotificacionReply n) => new(
        n.NotificacionId, Nombre(n.Estado), n.UsuarioId, n.Canal, n.Tipo, n.Destino, n.Intentos,
        Fecha(n.CreadaEl) ?? default, Fecha(n.EnviadaEl), n.LatenciaMs > 0 ? n.LatenciaMs : null,
        n.Historial.Select(e => new EventoDto(Nombre(e.Estado), e.Intento, e.Detalle, Fecha(e.Fecha) ?? default)).ToList());

    public static PlantillaDto ADto(PlantillaReply p) =>
        new(p.Tipo, p.Canal, p.Asunto, p.Cuerpo, p.Variables.ToList(), p.Version, p.Descripcion);

    /// <summary>EN_COLA, FALLO_INTENTO, ENVIADA, DLQ, DUPLICADA: el nombre del enum de auditoria.proto.</summary>
    public static string Nombre(EstadoNotificacion e) => e switch
    {
        EstadoNotificacion.EnCola => "EN_COLA",
        EstadoNotificacion.FalloIntento => "FALLO_INTENTO",
        EstadoNotificacion.Enviada => "ENVIADA",
        EstadoNotificacion.Dlq => "DLQ",
        EstadoNotificacion.Duplicada => "DUPLICADA",
        _ => "DESCONOCIDO",
    };

    private static DateTime? Fecha(string texto) =>
        DateTime.TryParse(texto, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
}
