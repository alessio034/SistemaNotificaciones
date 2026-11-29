using System.ComponentModel.DataAnnotations;
using Notificaciones.Comun.Mensajeria;

namespace ApiGateway.BFF.Modelos;

// Lo que ve el cliente REST. No son los mensajes gRPC: el gateway transforma unos en otros (Mapeos.cs).

public record LoginDto(string Email, string Clave);

public record TokenDto(string Token, DateTime ExpiraEn, string Rol);

/// <summary>Solicitud de notificación (POST /api/v1/notificaciones).</summary>
/// <param name="UsuarioId">Destinatario. Debe existir y estar activo en Usuarios.</param>
/// <param name="Canal">CORREO o SMS.</param>
/// <param name="Tipo">Tipo de plantilla: BIENVENIDA, PEDIDO_ENVIADO, PAGO_RECIBIDO o RESTABLECER_CLAVE (ver GET /api/v1/plantillas).</param>
/// <param name="Datos">Valores de las variables de la plantilla, p. ej. {"pedido": "1001", "dias": "2"}. {nombre} lo pone el gateway.</param>
public record CrearNotificacionDto(int UsuarioId, string Canal, string Tipo, Dictionary<string, string>? Datos) : IValidatableObject
{
    // Todas las reglas están aquí (y no como atributos) para que valgan igual en MVC y en las pruebas.
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (UsuarioId <= 0)
            yield return new ValidationResult("usuarioId debe ser mayor que 0.", [nameof(UsuarioId)]);
        if (Canales.Normalizar(Canal) is null)
            yield return new ValidationResult($"canal debe ser {string.Join(" o ", Canales.Todos)}.", [nameof(Canal)]);
        if (string.IsNullOrWhiteSpace(Tipo) || Tipo.Length > 50)
            yield return new ValidationResult("tipo es obligatorio (hasta 50 caracteres). Vea GET /api/v1/plantillas.", [nameof(Tipo)]);
        if (Datos is { Count: > 20 })
            yield return new ValidationResult("datos admite hasta 20 variables.", [nameof(Datos)]);
        if (Datos is not null && Datos.Any(d => string.IsNullOrWhiteSpace(d.Key) || d.Key.Length > 40 || (d.Value?.Length ?? 0) > 200))
            yield return new ValidationResult("cada variable necesita un nombre de hasta 40 caracteres y un valor de hasta 200.", [nameof(Datos)]);
    }
}

/// <summary>Respuesta 202: la notificación quedó en la cola; se envía después.</summary>
public record NotificacionAceptadaDto(string Id, string Estado, string Canal, string Tipo, string Destino, string Consultar);

/// <summary>Estado de una notificación, con su historial (lo guarda Auditoría).</summary>
public record NotificacionDto(
    string Id, string Estado, int UsuarioId, string Canal, string Tipo, string Destino, int Intentos,
    DateTime CreadaEl, DateTime? EnviadaEl, double? LatenciaMs, List<EventoDto> Historial);

public record EventoDto(string Estado, int Intento, string Detalle, DateTime Fecha);

public record PlantillaDto(string Tipo, string Canal, string Asunto, string Cuerpo, List<string> Variables, string Version, string Descripcion);
