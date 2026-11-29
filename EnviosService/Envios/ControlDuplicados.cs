using System.Collections.Concurrent;

namespace EnviosService.Envios;

public enum EstadoLocal
{
    /// <summary>Este consumidor no la ha visto.</summary>
    Ninguno,
    /// <summary>El canal ya la envió, pero Auditoría todavía no lo registró: NO se vuelve a enviar, solo se audita.</summary>
    EnviadaSinAuditar,
    /// <summary>Enviada y auditada: si llega otra vez es un duplicado.</summary>
    Completa,
}

/// <summary>
/// R4 · Idempotencia rápida, en memoria, por id de notificación (= id del evento).
/// SQS entrega «al menos una vez»: el mismo mensaje puede llegar dos veces. Esta memoria lo reconoce sin
/// preguntarle a nadie. Como se pierde si el servicio se reinicia, el consumidor además le pregunta a
/// Auditoría (que guarda en SQL Server) antes de enviar algo que no conoce.
/// </summary>
public class ControlDuplicados
{
    private readonly ConcurrentDictionary<string, EstadoLocal> _vistas = new();

    public EstadoLocal EstadoDe(string id) => _vistas.GetValueOrDefault(id, EstadoLocal.Ninguno);

    public void MarcarEnviada(string id) =>
        _vistas.AddOrUpdate(id, EstadoLocal.EnviadaSinAuditar, (_, actual) => actual == EstadoLocal.Completa ? actual : EstadoLocal.EnviadaSinAuditar);

    public void MarcarCompleta(string id) => _vistas[id] = EstadoLocal.Completa;

    /// <summary>
    /// Reserva el id para un solo hilo: si dos copias del mismo mensaje llegan en el mismo lote y se procesan
    /// en paralelo, solo la primera sigue; la segunda recibe false y se trata como duplicado.
    /// </summary>
    public bool Reservar(string id) => _enProceso.TryAdd(id, 0);

    public void Liberar(string id) => _enProceso.TryRemove(id, out _);

    private readonly ConcurrentDictionary<string, byte> _enProceso = new();
}
