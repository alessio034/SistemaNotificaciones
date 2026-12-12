namespace AuditoriaService.gRPC.Dominio;

/// <summary>Estados de una notificación. Los números coinciden con el enum EstadoNotificacion de auditoria.proto.</summary>
public enum Estado
{
    Desconocido = 0,
    EnCola = 1,
    FalloIntento = 2,
    Enviada = 3,
    Dlq = 4,
    Duplicada = 5,
}

/// <summary>Lo que hace falta de cada notificación para calcular las métricas.</summary>
public record DatosNotificacion(Estado Estado, string Canal, string Tipo, double? LatenciaMs, int Duplicados);

public record ResultadoCanal(string Canal, long Enviadas, long Fallidas, long IntentosFallidos, double TasaExito);

public record ResultadoTipo(string Tipo, long Enviadas, double PromedioMs, double P50Ms, double P95Ms, double MaxMs, double P99Ms);

public record ResultadoMetricas(
    long Total, long Enviadas, long Fallidas, long Pendientes, long DuplicadosEvitados, double TasaExito,
    IReadOnlyList<ResultadoCanal> PorCanal, IReadOnlyList<ResultadoTipo> PorTipo);

/// <summary>
/// R7 · Las métricas del sistema a partir de lo auditado. Sin base de datos ni gRPC: se prueba sola
/// (Pruebas/MetricasPruebas.cs).
/// </summary>
public static class CalculadoraMetricas
{
    /// <param name="notificaciones">Una fila por notificación, con su estado actual.</param>
    /// <param name="intentosFallidosPorCanal">Cuántos eventos FALLO_INTENTO hubo en cada canal.</param>
    public static ResultadoMetricas Calcular(
        IReadOnlyCollection<DatosNotificacion> notificaciones,
        IReadOnlyDictionary<string, long>? intentosFallidosPorCanal = null)
    {
        intentosFallidosPorCanal ??= new Dictionary<string, long>();

        long enviadas = notificaciones.LongCount(n => n.Estado == Estado.Enviada);
        long fallidas = notificaciones.LongCount(n => n.Estado == Estado.Dlq);

        var canales = notificaciones.Select(n => n.Canal).Concat(intentosFallidosPorCanal.Keys)
            .Where(c => !string.IsNullOrEmpty(c)).Distinct().OrderBy(c => c);

        var porCanal = canales.Select(c =>
        {
            long env = notificaciones.LongCount(n => n.Canal == c && n.Estado == Estado.Enviada);
            long fal = notificaciones.LongCount(n => n.Canal == c && n.Estado == Estado.Dlq);
            return new ResultadoCanal(c, env, fal, intentosFallidosPorCanal.GetValueOrDefault(c), Tasa(env, fal));
        }).ToList();

        var porTipo = notificaciones
            .Where(n => n.Estado == Estado.Enviada && n.LatenciaMs is not null && !string.IsNullOrEmpty(n.Tipo))
            .GroupBy(n => n.Tipo)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var lat = g.Select(n => n.LatenciaMs!.Value).ToList();
                return new ResultadoTipo(g.Key, lat.Count, Redondear(lat.Average()), Percentil(lat, 50), Percentil(lat, 95), Redondear(lat.Max()), Percentil(lat, 99));
            }).ToList();

        return new ResultadoMetricas(
            notificaciones.Count, enviadas, fallidas,
            Pendientes: notificaciones.LongCount(n => n.Estado is Estado.EnCola or Estado.FalloIntento),
            DuplicadosEvitados: notificaciones.Sum(n => (long)n.Duplicados),
            TasaExito: Tasa(enviadas, fallidas), porCanal, porTipo);
    }

    /// <summary>Tasa de éxito = enviadas / (enviadas + fallidas). Sin nada terminado, 0.</summary>
    public static double Tasa(long enviadas, long fallidas) =>
        enviadas + fallidas == 0 ? 0 : Math.Round((double)enviadas / (enviadas + fallidas), 4);

    /// <summary>
    /// Percentil por el método del rango más cercano: el valor en la posición ⌈p/100 · n⌉ de la lista ordenada.
    /// P95 de 100 valores = el 95.º más chico: el 95 % de las notificaciones tardó eso o menos.
    /// </summary>
    public static double Percentil(IEnumerable<double> valores, double p)
    {
        var orden = valores.OrderBy(v => v).ToList();
        if (orden.Count == 0) return 0;
        if (p <= 0) return Redondear(orden[0]);
        int rango = (int)Math.Ceiling(p / 100.0 * orden.Count);
        return Redondear(orden[Math.Clamp(rango, 1, orden.Count) - 1]);
    }

    private static double Redondear(double v) => Math.Round(v, 1);
}
