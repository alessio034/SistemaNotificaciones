using System.Security.Cryptography;
using System.Text;

namespace Notificaciones.Comun.Mensajeria;

/// <summary>
/// El mensaje que viaja por la cola SQS «notificaciones-envios»: lo publica el gateway y lo lee el consumidor.
/// Ya lleva el texto final (lo armó Plantillas), así que el consumidor solo tiene que enviarlo y auditarlo.
/// <para><c>NotificacionId</c> es también el id del evento: la clave de idempotencia (R4).</para>
/// </summary>
public record SolicitudEnvio(
    string NotificacionId,
    int UsuarioId,
    string Canal,
    string Tipo,
    string Destino,
    string Asunto,
    string Cuerpo,
    string VersionPlantilla,
    DateTime CreadaEl);

/// <summary>Los canales de envío. Los dos son simulados (no salen correos ni SMS reales).</summary>
public static class Canales
{
    public const string Correo = "CORREO";
    public const string Sms = "SMS";

    public static readonly string[] Todos = [Correo, Sms];

    /// <summary>Acepta «correo», «Correo», «sms»… y devuelve el nombre canónico, o null si no existe.</summary>
    public static string? Normalizar(string? canal) =>
        Todos.FirstOrDefault(c => string.Equals(c, canal?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// El usuario del curso no tiene teléfono: para el canal SMS se usa un número simulado, estable por usuario.
    /// </summary>
    public static string TelefonoSimulado(int usuarioId) => $"+506 8{usuarioId % 1000:000}-{usuarioId * 37 % 10000:0000}";
}

public static class IdsNotificacion
{
    /// <summary>
    /// Id de una notificación. Si el cliente manda el encabezado Idempotency-Key, el id sale de esa clave
    /// (y del usuario que la manda): repetir la misma solicitud da el mismo id y el consumidor no la envía
    /// dos veces. Sin clave, cada solicitud recibe un id nuevo.
    /// </summary>
    public static string Crear(string? claveIdempotencia, string solicitante)
    {
        if (string.IsNullOrWhiteSpace(claveIdempotencia))
            return Guid.NewGuid().ToString();

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{solicitante}:{claveIdempotencia.Trim()}"));
        return new Guid(hash.AsSpan(0, 16)).ToString();
    }
}
