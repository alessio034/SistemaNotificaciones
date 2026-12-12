// Tarea 3 (copiado de ECommerceGRPC_Clase6) · MÉTRICAS propias en CloudWatch (LocalStack, el mismo SDK que en AWS real).
// El servicio acumula en memoria lo que pasa (contadores y latencias) y cada 10 s publica un resumen con
// PutMetricData en el espacio de nombres «SistemaNotificaciones», con la dimensión Servicio.
//   · Contador  → cuántas veces pasó algo en esos 10 s (se publica también el 0: un hueco no es un cero).
//   · Latencia  → se publican P50, P95 y P99 de esos 10 s, calculados aquí. CloudWatch real puede calcular
//                 percentiles por sí mismo; LocalStack no, por eso el kit los calcula antes de enviarlos.
using System.Collections.Concurrent;
using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;
using Amazon.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Notificaciones.Comun.Observabilidad;

public class MetricasCloudWatch(IAmazonCloudWatch cloudWatch, IConfiguration config, ILogger<MetricasCloudWatch> log)
    : BackgroundService
{
    public const string EspacioNombres = "SistemaNotificaciones";
    private readonly Dictionary<string, double> contadores = new();
    private readonly object candado = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<double>> latencias = new();
    private readonly string servicio = config["Telemetria:Servicio"] ?? "servicio";

    // Los contadores que se declaran aquí se publican siempre, aunque valgan 0 en esos 10 s.
    public void Declarar(params string[] metricas) { lock (candado) foreach (var m in metricas) contadores.TryAdd(m, 0); }

    public void Contar(string metrica, double cuanto = 1)
    {
        lock (candado) contadores[metrica] = contadores.GetValueOrDefault(metrica) + cuanto;
    }

    public void RegistrarLatencia(string metrica, double milisegundos) =>
        latencias.GetOrAdd(metrica, _ => new ConcurrentQueue<double>()).Enqueue(milisegundos);

    // Se llama justo antes de publicar: permite calcular métricas derivadas (p. ej. el consumo del presupuesto).
    public Func<IReadOnlyDictionary<string, double>, IEnumerable<(string Metrica, double Valor, StandardUnit Unidad)>>? Derivadas { get; set; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var reloj = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await reloj.WaitForNextTickAsync(ct))
        {
            try { await PublicarAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Métricas: no se pudieron publicar ({Error}); se reintenta en 10 s.", ex.Message);
            }
        }
    }

    private async Task PublicarAsync(CancellationToken ct)
    {
        var ahora = DateTime.UtcNow;
        var dimension = new List<Dimension> { new() { Name = "Servicio", Value = servicio } };
        var datos = new List<MetricDatum>();

        // 1. Contadores: se toma el valor y se deja en 0 para la ventana siguiente.
        Dictionary<string, double> foto;
        lock (candado)
        {
            foto = new Dictionary<string, double>(contadores);
            foreach (var clave in foto.Keys) contadores[clave] = 0;
        }
        foreach (var (clave, v) in foto)
            datos.Add(new MetricDatum { MetricName = clave, Value = v, Unit = StandardUnit.Count, Timestamp = ahora, Dimensions = dimension });

        // 2. Latencias: P50, P95 y P99 de lo que llegó en la ventana.
        foreach (var (metrica, cola) in latencias)
        {
            var valores = new List<double>();
            while (cola.TryDequeue(out var x)) valores.Add(x);
            if (valores.Count == 0) continue;
            valores.Sort();
            foreach (var p in new[] { 50, 95, 99 })
                datos.Add(new MetricDatum
                {
                    MetricName = $"{metrica}P{p}", Value = Math.Round(Percentil(valores, p), 1),
                    Unit = StandardUnit.Milliseconds, Timestamp = ahora, Dimensions = dimension,
                });
        }

        // 3. Derivadas (las calcula cada servicio con los contadores de esta ventana).
        if (Derivadas is not null)
            foreach (var (m, v, u) in Derivadas(foto))
                datos.Add(new MetricDatum { MetricName = m, Value = Math.Round(v, 2), Unit = u, Timestamp = ahora, Dimensions = dimension });

        if (datos.Count > 0)
            await cloudWatch.PutMetricDataAsync(new PutMetricDataRequest { Namespace = EspacioNombres, MetricData = datos }, ct);
    }

    // Percentil «nearest rank»: el valor que deja por debajo al p % de las mediciones.
    // Con 100 mediciones, el P99 es la segunda más lenta: lo que sufre 1 de cada 100 clientes.
    public static double Percentil(List<double> ordenados, int p)
    {
        int rango = (int)Math.Ceiling(p / 100.0 * ordenados.Count);
        return ordenados[Math.Clamp(rango - 1, 0, ordenados.Count - 1)];
    }
}

public static class RegistroMetricas
{
    /// <summary>
    /// Registra el cliente de CloudWatch (LocalStack: AWS:ServiceURL) y el publicador de métricas, que corre cada 10 s.
    /// Con AWS real se quita AWS:ServiceURL y se usan las credenciales del rol.
    /// </summary>
    public static IServiceCollection AgregarMetricasCloudWatch(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IAmazonCloudWatch>(_ => new AmazonCloudWatchClient(
            new BasicAWSCredentials("test", "test"),
            new AmazonCloudWatchConfig { ServiceURL = config["AWS:ServiceURL"], AuthenticationRegion = config["AWS:Region"] ?? "us-east-1" }));
        services.AddSingleton<MetricasCloudWatch>();
        services.AddHostedService(sp => sp.GetRequiredService<MetricasCloudWatch>());
        return services;
    }
}
