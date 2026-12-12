using System.Diagnostics;
using Notificaciones.Comun.Observabilidad;

namespace ApiGateway.BFF.Metricas;

/// <summary>
/// R7 · Mide cada POST /api/v1/notificaciones de punta a punta en el gateway, incluidos los rechazos que no
/// llegan al controlador (400 de validación, 401 sin token, 429). Va antes de UseExceptionHandler para ver
/// el código final también cuando un servicio interno falla (503).
/// </summary>
public class MetricasNotificacionesMiddleware(RequestDelegate siguiente, MetricasNotificaciones metricas, MetricasCloudWatch cloudWatch)
{
    public const string Clave = "notificacion-aceptada";

    public async Task InvokeAsync(HttpContext http)
    {
        if (!HttpMethods.IsPost(http.Request.Method) ||
            !http.Request.Path.Equals("/api/v1/notificaciones", StringComparison.OrdinalIgnoreCase))
        {
            await siguiente(http);
            return;
        }

        var reloj = Stopwatch.StartNew();
        try
        {
            await siguiente(http);
        }
        finally
        {
            var ms = reloj.Elapsed.TotalMilliseconds;
            if (http.Response.StatusCode == StatusCodes.Status202Accepted && http.Items[Clave] is (string canal, string tipo))
            {
                metricas.Aceptada(canal, tipo, ms);
                // Tarea 3 · también a CloudWatch: cuántas se aceptan y cuánto tarda aceptar (P50, P95, P99).
                cloudWatch.Contar("NotificacionesAceptadas");
                cloudWatch.RegistrarLatencia("LatenciaAceptacion", ms);
            }
            else
            {
                metricas.Rechazada(http.Response.StatusCode);
                cloudWatch.Contar("NotificacionesRechazadas");
            }
        }
    }
}
