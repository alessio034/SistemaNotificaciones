using System.Collections.Concurrent;
using Notificaciones.Comun.Mensajeria;

namespace EnviosService.Envios;

/// <summary>
/// R3 · Los dos canales de envío, simulados: no sale ningún correo ni SMS real. Cada canal tarda un tiempo
/// al azar (como un proveedor real) y se puede «apagar» o hacer fallar una parte de los envíos para ver
/// reintentos y DLQ (R4).
/// </summary>
public class SimuladorCanales(ILogger<SimuladorCanales> log)
{
    private readonly ConcurrentDictionary<string, ConfigCanal> _canales = new(StringComparer.OrdinalIgnoreCase)
    {
        [Canales.Correo] = new ConfigCanal { LatenciaMinMs = 40, LatenciaMaxMs = 120 },
        [Canales.Sms] = new ConfigCanal { LatenciaMinMs = 80, LatenciaMaxMs = 250 },
    };

    private readonly ConcurrentQueue<EnvioRealizado> _enviados = new();

    public IReadOnlyDictionary<string, ConfigCanal> Configuracion => _canales;

    /// <summary>Los últimos 200 envíos (para GET /envios).</summary>
    public IEnumerable<EnvioRealizado> Enviados => _enviados.Reverse().Take(200);

    public ConfigCanal? Canal(string nombre) => _canales.GetValueOrDefault(nombre);

    public async Task EnviarAsync(SolicitudEnvio s, int intento, CancellationToken ct)
    {
        var canal = Canal(s.Canal) ?? throw new CanalNoDisponibleException($"canal desconocido «{s.Canal}»");

        await Task.Delay(Random.Shared.Next(canal.LatenciaMinMs, canal.LatenciaMaxMs + 1) + canal.LatenciaExtraMs, ct);

        if (canal.Caido)
            throw new CanalNoDisponibleException($"el proveedor de {s.Canal} no responde (simulación «caído»)");
        if (canal.TasaFallo > 0 && Random.Shared.NextDouble() < canal.TasaFallo)
            throw new CanalNoDisponibleException($"el proveedor de {s.Canal} rechazó el envío (simulación: {canal.TasaFallo:P0} de fallos)");

        _enviados.Enqueue(new EnvioRealizado(s.NotificacionId, s.Canal, s.Tipo, s.Destino, s.Asunto, s.Cuerpo, intento, DateTime.UtcNow));
        while (_enviados.Count > 1000) _enviados.TryDequeue(out _);

        log.LogInformation("{Canal} → {Destino}: «{Texto}» ({Tipo}, intento {Intento})",
            s.Canal, s.Destino, string.IsNullOrEmpty(s.Asunto) ? s.Cuerpo : s.Asunto, s.Tipo, intento);
    }
}

public class ConfigCanal
{
    public bool Caido { get; set; }
    public double TasaFallo { get; set; }
    public int LatenciaMinMs { get; set; }
    public int LatenciaMaxMs { get; set; }
    /// <summary>Tarea 3 · simulación de un proveedor lento: se suma a cada envío (para forzar la alarma de latencia).</summary>
    public int LatenciaExtraMs { get; set; }
}

public record EnvioRealizado(string NotificacionId, string Canal, string Tipo, string Destino, string Asunto, string Cuerpo, int Intento, DateTime EnviadoEl);

public class CanalNoDisponibleException(string mensaje) : Exception(mensaje);
