using System.Text.Json;
using Amazon.SQS;
using Notificaciones.Comun.Mensajeria;

namespace ApiGateway.BFF.Mensajeria;

/// <summary>
/// R3 · Publica cada notificación aceptada en la cola SQS «notificaciones-envios». El gateway no espera el
/// envío: responde 202 en cuanto SQS confirma que guardó el mensaje. El consumidor (EnviosService) lo envía después.
/// </summary>
public class PublicadorEnvios(IAmazonSQS sqs, IConfiguration config, ILogger<PublicadorEnvios> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string? _url;   // la URL de la cola se pide una sola vez

    public async Task PublicarAsync(SolicitudEnvio solicitud, CancellationToken ct)
    {
        try
        {
            _url ??= (await sqs.GetQueueUrlAsync(config["Mensajeria:ColaEnvios"], ct)).QueueUrl;
            var resp = await sqs.SendMessageAsync(_url, JsonSerializer.Serialize(solicitud, Json), ct);
            log.LogInformation("Notificación {Id} en la cola ({Canal}, {Tipo}) · MessageId {MessageId}",
                solicitud.NotificacionId, solicitud.Canal, solicitud.Tipo, resp.MessageId);
        }
        catch (Exception ex) when (ex is Amazon.Runtime.AmazonServiceException or HttpRequestException)
        {
            _url = null;
            throw new ColaNoDisponibleException($"La cola de envíos no respondió: {ex.Message}", ex);
        }
    }
}

public class ColaNoDisponibleException(string mensaje, Exception interna) : Exception(mensaje, interna);
