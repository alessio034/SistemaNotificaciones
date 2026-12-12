using Amazon.CloudWatch;
using Microsoft.Extensions.Configuration;
using Notificaciones.Comun.Mensajeria;
using Notificaciones.Comun.Observabilidad;

namespace EnviosService.Observabilidad;

/// <summary>
/// Tarea 3 · Las cinco métricas del Checkpoint 2 y los dos SLO, publicadas en CloudWatch cada 10 s
/// (espacio de nombres «SistemaNotificaciones», dimensión Servicio = envios).
/// <list type="number">
/// <item>NotificacionesEnviadas — cada notificación que el canal entregó y quedó auditada.</item>
/// <item>NotificacionesFallidas — cada notificación que agotó sus 3 intentos (va a la DLQ).</item>
/// <item>Latencia por tipo (aceptada → enviada): Latencia&lt;Tipo&gt;P50/P95/P99 y LatenciaEnvioP50/P95/P99.</item>
/// <item>Tasa de éxito por canal: TasaExitoCorreo y TasaExitoSms (%, sobre el último minuto).</item>
/// <item>Intentos fallidos por canal: IntentosFallidosCorreo e IntentosFallidosSms.</item>
/// </list>
/// SLO 1 · ConsumoPresupuestoEnvio: el 99 % de los intentos de envío de cada canal sale al primer intento.
/// SLO 2 · ConsumoPresupuestoLatencia: el 95 % de las notificaciones se envía en menos de 5 s desde que se aceptó.
/// </summary>
public class MetricasEnvios
{
    private readonly MetricasCloudWatch _cw;
    private readonly double _umbralLatenciaMs;

    public MetricasEnvios(MetricasCloudWatch cloudWatch, IConfiguration config)
    {
        _cw = cloudWatch;
        _umbralLatenciaMs = config.GetValue("Observabilidad:UmbralLatenciaMs", 5000.0);
        double sloEnvio = config.GetValue("Observabilidad:SloEnvio", 0.99);
        double sloLatencia = config.GetValue("Observabilidad:SloLatencia", 0.95);

        var contadores = new List<string> { "NotificacionesEnviadas", "NotificacionesFallidas", "EnviadasRapidas", "EnviadasLentas" };
        foreach (var c in Canales.Todos.Select(Nombre))
            contadores.AddRange([$"Enviadas{c}", $"Fallidas{c}", $"Intentos{c}", $"IntentosFallidos{c}"]);
        _cw.Declarar([.. contadores]);

        // Ventanas deslizantes de 6 periodos de 10 s (el último minuto).
        var presupuestoPorCanal = Canales.Todos.ToDictionary(Nombre, _ => new PresupuestoError(sloEnvio));
        var exitoPorCanal = Canales.Todos.ToDictionary(Nombre, _ => new PresupuestoError(0.5));   // solo se usa su TasaFallas
        var presupuestoLatencia = new PresupuestoError(sloLatencia);

        _cw.Derivadas = v =>
        {
            var salida = new List<(string, double, StandardUnit)>();
            double peorConsumo = 0;
            foreach (var (canal, p) in presupuestoPorCanal)
            {
                double intentos = v.GetValueOrDefault($"Intentos{canal}"), fallidos = v.GetValueOrDefault($"IntentosFallidos{canal}");
                peorConsumo = Math.Max(peorConsumo, p.Agregar(intentos - fallidos, fallidos));

                var e = exitoPorCanal[canal];
                e.Agregar(v.GetValueOrDefault($"Enviadas{canal}"), v.GetValueOrDefault($"Fallidas{canal}"));
                if (e.Total > 0) salida.Add(($"TasaExito{canal}", (1 - e.TasaFallas) * 100, StandardUnit.Percent));
            }
            // El SLO de envío se rompe si CUALQUIER canal falla: se publica el consumo del peor canal.
            salida.Add(("ConsumoPresupuestoEnvio", peorConsumo, StandardUnit.None));
            salida.Add(("ConsumoPresupuestoLatencia",
                presupuestoLatencia.Agregar(v.GetValueOrDefault("EnviadasRapidas"), v.GetValueOrDefault("EnviadasLentas")), StandardUnit.None));
            return salida;
        };
    }

    /// <summary>Un intento de envío por el canal (salió o falló). Alimenta el SLO 1 y los intentos fallidos.</summary>
    public void Intento(string canal, bool ok)
    {
        _cw.Contar($"Intentos{Nombre(canal)}");
        if (!ok) _cw.Contar($"IntentosFallidos{Nombre(canal)}");
    }

    /// <summary>La notificación se envió y quedó auditada. Alimenta enviadas, latencia por tipo, éxito por canal y el SLO 2.</summary>
    public void Enviada(SolicitudEnvio s)
    {
        double ms = (DateTime.UtcNow - s.CreadaEl.ToUniversalTime()).TotalMilliseconds;
        _cw.Contar("NotificacionesEnviadas");
        _cw.Contar($"Enviadas{Nombre(s.Canal)}");
        _cw.Contar(ms <= _umbralLatenciaMs ? "EnviadasRapidas" : "EnviadasLentas");
        _cw.RegistrarLatencia("LatenciaEnvio", ms);
        _cw.RegistrarLatencia($"Latencia{Nombre(s.Tipo)}", ms);
    }

    /// <summary>La notificación agotó sus intentos y pasa a la DLQ.</summary>
    public void Fallida(string canal)
    {
        _cw.Contar("NotificacionesFallidas");
        _cw.Contar($"Fallidas{Nombre(canal)}");
    }

    /// <summary>CORREO → Correo, PEDIDO_ENVIADO → PedidoEnviado: nombres de métrica legibles.</summary>
    public static string Nombre(string texto) => string.Concat(texto.Split('_', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
}
