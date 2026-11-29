using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Polly;

namespace Notificaciones.Comun.Resiliencia;

// R5 · Polly en TODAS las llamadas gRPC del sistema: las del gateway (Usuarios, Plantillas, Auditoría)
// y las del consumidor de envíos (Auditoría). Viene de la Clase 4 (ApiGateway.BFF/Resiliencia).
// Un cliente gRPC de .NET usa un HttpClient por dentro, así que la resiliencia se agrega como un handler
// de ese HttpClient (paquete Microsoft.Extensions.Http.Resilience, que es Polly v8). Cada servicio tiene
// su propia tubería y su propio circuito: si Plantillas se cae, el circuito de Usuarios sigue cerrado.
//
//   solicitud → [Reintento] → [Circuit breaker] → [Timeout por intento] → [ContadorIntentos] → red
//
// Solo se reintenta lo TRANSITORIO: el servicio no responde (HttpRequestException), un intento que pasa de
// 1 s (timeout) o un 5xx. Un NotFound o un InvalidArgument de gRPC viajan como HTTP 200 con el código en
// el trailer: no son transitorios y no se reintentan. Reintentar un error de negocio solo agrega carga.
public static class ResilienciaGrpc
{
    /// <summary>Lo que dura abierto el circuito; RpcExceptionHandler lo devuelve en Retry-After.</summary>
    public const int SegundosCircuitoAbierto = 15;

    public static IHttpClientBuilder ConResiliencia(this IHttpClientBuilder cliente, string servicio)
    {
        cliente.AddResilienceHandler($"grpc-{servicio}", (tuberia, contexto) =>
        {
            var eventos = contexto.ServiceProvider.GetRequiredService<EventosResiliencia>();
            var log = contexto.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Resiliencia");

            // Reintento: hasta 3 veces más, con espera exponencial (200 ms, 400 ms, 800 ms) y jitter
            // (un poco de azar para que muchos clientes no reintenten todos al mismo tiempo).
            tuberia.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromMilliseconds(200),
                UseJitter = true,
                OnRetry = a =>
                {
                    eventos.Reintento(servicio);
                    log.LogWarning("{Servicio}: reintento {Numero} en {Espera} ms ({Motivo})", servicio,
                        a.AttemptNumber + 1, (int)a.RetryDelay.TotalMilliseconds,
                        a.Outcome.Exception?.GetType().Name ?? $"HTTP {(int?)a.Outcome.Result?.StatusCode}");
                    return default;
                },
            });

            // Circuit breaker: si en 30 s al menos la mitad de 5 o más llamadas falla, el circuito se abre
            // 15 s y el gateway responde 503 al instante, sin esperar al servicio caído.
            tuberia.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,
                MinimumThroughput = 5,
                SamplingDuration = TimeSpan.FromSeconds(30),
                BreakDuration = TimeSpan.FromSeconds(SegundosCircuitoAbierto),
                OnOpened = _ =>
                {
                    eventos.Circuito(servicio, "abierto");
                    log.LogError("{Servicio}: circuito ABIERTO por 15 s", servicio);
                    return default;
                },
                OnHalfOpened = _ =>
                {
                    eventos.Circuito(servicio, "medio abierto");
                    log.LogWarning("{Servicio}: circuito MEDIO ABIERTO, se prueba una llamada", servicio);
                    return default;
                },
                OnClosed = _ =>
                {
                    eventos.Circuito(servicio, "cerrado");
                    log.LogInformation("{Servicio}: circuito CERRADO, el servicio respondió", servicio);
                    return default;
                },
            });

            // Timeout de CADA intento: un servicio colgado (o un nombre que el DNS tarda ~4 s en rechazar, como
            // pasa con un contenedor apagado) no retiene la solicitud más de 1 s por intento.
            tuberia.AddTimeout(TimeSpan.FromSeconds(1));
        });

        // Va DESPUÉS de la resiliencia: cuenta cada intento que de verdad sale a la red (reintentos incluidos).
        cliente.AddHttpMessageHandler(sp => new ContadorIntentos(sp.GetRequiredService<EventosResiliencia>(), servicio));

        // Trampa de gRPC + Polly: con el handler por defecto (SocketsHttpHandler), el cliente gRPC abre la conexión
        // por su cuenta («subchannel») ANTES de pasar por el HttpClient. Si el servicio está caído, falla con
        // «Error connecting to subchannel» sin que Polly se entere: ni reintento ni circuito.
        // Con HttpClientHandler, la conexión se abre dentro del HttpClient y Polly sí ve cada fallo.
        cliente.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler());
        return cliente;
    }
}
