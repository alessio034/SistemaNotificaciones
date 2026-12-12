using System.Collections.Concurrent;

namespace ApiGateway.BFF.Metricas;

/// <summary>
/// R7 · Lo que ve el gateway: notificaciones aceptadas (202) por canal y por tipo, rechazadas por código
/// HTTP, y cuánto tarda en aceptar (validar + plantilla + encolar). Lo que pasa después (enviadas,
/// fallidas, latencia de punta a punta) lo calcula Auditoría.
/// </summary>
public class MetricasNotificaciones
{
    private readonly ConcurrentDictionary<string, long> _aceptadasCanal = new();
    private readonly ConcurrentDictionary<string, long> _aceptadasTipo = new();
    private readonly ConcurrentDictionary<int, long> _rechazadas = new();
    private readonly ConcurrentQueue<double> _latencias = new();   // las últimas 5000, para el P95

    public void Aceptada(string canal, string tipo, double ms)
    {
        _aceptadasCanal.AddOrUpdate(canal, 1, (_, n) => n + 1);
        _aceptadasTipo.AddOrUpdate(tipo, 1, (_, n) => n + 1);
        _latencias.Enqueue(ms);
        while (_latencias.Count > 5000) _latencias.TryDequeue(out _);
    }

    public void Rechazada(int status) => _rechazadas.AddOrUpdate(status, 1, (_, n) => n + 1);

    public object Resumen()
    {
        var lat = _latencias.ToArray().OrderBy(x => x).ToArray();
        double P(double p) => lat.Length == 0 ? 0 : Math.Round(lat[Math.Clamp((int)Math.Ceiling(p / 100 * lat.Length), 1, lat.Length) - 1], 1);
        return new
        {
            aceptadas = _aceptadasCanal.Values.Sum(),
            aceptadasPorCanal = _aceptadasCanal.OrderBy(k => k.Key).ToDictionary(),
            aceptadasPorTipo = _aceptadasTipo.OrderBy(k => k.Key).ToDictionary(),
            rechazadasPorCodigo = _rechazadas.OrderBy(k => k.Key).ToDictionary(k => k.Key.ToString(), k => k.Value),
            latenciaAceptacionMs = new { promedio = lat.Length == 0 ? 0 : Math.Round(lat.Average(), 1), p50 = P(50), p95 = P(95), p99 = P(99), max = P(100) },
        };
    }
}
