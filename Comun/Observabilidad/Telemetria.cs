// Tarea 3 · TRAZAS con OpenTelemetry (adaptado de ECommerceGRPC_Clase6/…/Observabilidad/Telemetria.cs).
// Cada servicio registra «spans» (tramos con inicio, fin y atributos) y los envía a Jaeger por OTLP (puerto 4317).
// Jaeger los junta por traceId y dibuja la cascada de una notificación: el mismo papel que AWS X-Ray.
// Para X-Ray en AWS no se toca este código: se cambia Jaeger por un ADOT Collector y Telemetria:Otlp apunta a él.
using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Notificaciones.Comun.Observabilidad;

public static class Telemetria
{
    /// <summary>Fuente de los spans propios (los que no crean ASP.NET Core ni HttpClient: publicar y consumir de SQS).</summary>
    public const string Fuente = "SistemaNotificaciones";
    public static readonly ActivitySource Actividades = new(Fuente);

    /// <param name="servicio">El nombre que muestra Jaeger: gateway, usuarios, plantillas, auditoria, envios.</param>
    public static IServiceCollection AgregarTelemetria(this IServiceCollection services, IConfiguration config, string servicio)
    {
        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(servicio))
            .WithTracing(t => t
                .AddSource(Fuente)
                // El cliente gRPC de .NET abre su propio span («Grpc.Net.Client.GrpcOut») entre la solicitud y el
                // HttpClient. Si no se exporta, las llamadas gRPC quedan en Jaeger sin padre visible.
                .AddSource("Grpc.Net.Client")
                // Una llamada de SALIDA que no cuelga de ninguna solicitud (el sondeo de la cola cada 20 s, el envío
                // de métricas cada 10 s) no se registra: sería ruido. Lo demás sigue la decisión de su span padre.
                .SetSampler(new ParentBasedSampler(new SinSalidasSueltas()))
                // ENTRADA: cada solicitud REST o gRPC que recibe el servicio (menos /health y /metricas, que son sondeos).
                .AddAspNetCoreInstrumentation(o => o.Filter = ctx => !EsSondeo(ctx.Request.Path))
                // SALIDA: cada llamada HTTP o gRPC que hace el servicio.
                .AddHttpClientInstrumentation(o =>
                {
                    // Nombre legible: «→ /plantillas.v1.PlantillasService/RenderizarPlantilla» o «→ localstack» (SQS).
                    o.EnrichWithHttpRequestMessage = (span, req) => span.DisplayName =
                        req.RequestUri is { AbsolutePath: not "/" } u && !u.Host.Contains("localstack")
                            ? $"→ {u.AbsolutePath}" : $"→ {req.RequestUri?.Host}";
                })
                .AddOtlpExporter(o => o.Endpoint = new Uri(config["Telemetria:Otlp"] ?? "http://jaeger:4317")));
        return services;
    }

    private static bool EsSondeo(PathString ruta) =>
        ruta.StartsWithSegments("/health") || ruta.StartsWithSegments("/metricas") || ruta.StartsWithSegments("/tablero.html")
        || ruta.StartsWithSegments("/grpc.health.v1.Health");

    // Muestreador de las trazas que EMPIEZAN en este servicio: descarta las que empiezan con una llamada de salida.
    private sealed class SinSalidasSueltas : Sampler
    {
        public override SamplingResult ShouldSample(in SamplingParameters p) =>
            new(p.Kind == ActivityKind.Client ? SamplingDecision.Drop : SamplingDecision.RecordAndSample);
    }
}
