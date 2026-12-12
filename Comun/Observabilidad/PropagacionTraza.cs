// Tarea 3 · cómo una traza CRUZA la cola SQS.
// HTTP y gRPC llevan la traza solos: el encabezado «traceparent» viaja en cada llamada. Un mensaje de SQS no es una
// llamada: si nadie copia el traceparent dentro del mensaje, el consumidor empieza una traza NUEVA y en Jaeger la
// notificación aparece partida en dos. Aquí se copia en los atributos del mensaje (MessageAttributes) al publicar
// y se lee al consumir (adaptado de ECommerceGRPC_Clase6: PublicadorPedidos.cs y PropagacionTraza.cs).
using System.Diagnostics;
using Amazon.SQS.Model;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace Notificaciones.Comun.Observabilidad;

public static class PropagacionTraza
{
    /// <summary>PRODUCTOR: copia el contexto de la traza actual (traceparent, tracestate) en los atributos del mensaje.</summary>
    public static Dictionary<string, MessageAttributeValue> Inyectar(Activity? span)
    {
        var atributos = new Dictionary<string, MessageAttributeValue>();
        if (span is not null)
            Propagators.DefaultTextMapPropagator.Inject(new PropagationContext(span.Context, Baggage.Current), atributos,
                (a, clave, valor) => a[clave] = new MessageAttributeValue { DataType = "String", StringValue = valor });
        return atributos;
    }

    /// <summary>
    /// CONSUMIDOR: abre el span de «procesar el mensaje». Si el mensaje trae traceparent, el span es HIJO del que lo
    /// publicó (misma traza); si no, es la raíz de una traza nueva.
    /// </summary>
    public static Activity? IniciarConsumo(string nombre, Message m)
    {
        ActivityContext padre = default;
        if (m.MessageAttributes is { Count: > 0 })
        {
            var contexto = Propagators.DefaultTextMapPropagator.Extract(default, m.MessageAttributes,
                (atributos, clave) => atributos.TryGetValue(clave, out var v) ? [v.StringValue] : []);
            padre = contexto.ActivityContext;
        }
        var span = Telemetria.Actividades.StartActivity(nombre, ActivityKind.Consumer, padre);
        span?.SetTag("messaging.system", "aws_sqs");
        span?.SetTag("messaging.message.id", m.MessageId);
        return span;
    }
}
