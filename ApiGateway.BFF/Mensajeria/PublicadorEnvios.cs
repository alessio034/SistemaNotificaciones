using System.Diagnostics;
using System.Text.Json;
using Amazon.SQS;
using Amazon.SQS.Model;
using Notificaciones.Comun.Mensajeria;
using Notificaciones.Comun.Observabilidad;

namespace ApiGateway.BFF.Mensajeria;

/// <summary>
/// R3 · Publica cada notificación aceptada en la cola SQS «notificaciones-envios». El gateway no espera el
/// envío: responde 202 en cuanto SQS confirma que guardó el mensaje. El consumidor (EnviosService) lo envía después.
/// <para>Tarea 3: el mensaje lleva la traza en sus atributos (traceparent), así el consumidor sigue la MISMA traza.</para>
/// </summary>
public class PublicadorEnvios(IAmazonSQS sqs, IConfiguration config, ILogger<PublicadorEnvios> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string? _url;   // la URL de la cola se pide una sola vez

    public async Task PublicarAsync(SolicitudEnvio solicitud, CancellationToken ct)
    {
        // Span «productor»: en Jaeger se ve como «publicar notificaciones-envios», y el consumidor cuelga de él.
        using var span = Telemetria.Actividades.StartActivity("publicar notificaciones-envios", ActivityKind.Producer);
        span?.SetTag("messaging.system", "aws_sqs");
        span?.SetTag("messaging.destination.name", config["Mensajeria:ColaEnvios"]);
        span?.SetTag("notificacion.id", solicitud.NotificacionId);
        try
        {
            _url ??= (await sqs.GetQueueUrlAsync(config["Mensajeria:ColaEnvios"], ct)).QueueUrl;
            var resp = await sqs.SendMessageAsync(new SendMessageRequest
            {
                QueueUrl = _url,
                MessageBody = JsonSerializer.Serialize(solicitud, Json),
                MessageAttributes = PropagacionTraza.Inyectar(span ?? Activity.Current),   // aquí viaja el traceparent
            }, ct);
            span?.SetTag("messaging.message.id", resp.MessageId);
            log.LogInformation("Notificación {Id} en la cola ({Canal}, {Tipo}) · MessageId {MessageId}",
                solicitud.NotificacionId, solicitud.Canal, solicitud.Tipo, resp.MessageId);
        }
        catch (Exception ex) when (ex is Amazon.Runtime.AmazonServiceException or HttpRequestException)
        {
            _url = null;
            span?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw new ColaNoDisponibleException($"La cola de envíos no respondió: {ex.Message}", ex);
        }
    }
}

public class ColaNoDisponibleException(string mensaje, Exception interna) : Exception(mensaje, interna);
