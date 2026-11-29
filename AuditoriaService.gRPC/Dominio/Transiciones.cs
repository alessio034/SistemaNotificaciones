namespace AuditoriaService.gRPC.Dominio;

/// <summary>
/// Reglas del estado actual de una notificación cuando llega un evento nuevo. Los eventos pueden llegar
/// desordenados (el gateway registra EN_COLA mientras el consumidor ya la envió), así que no basta con
/// «el último gana»:
///   · ENVIADA es final: nada la cambia (un mensaje repetido llega como DUPLICADA y solo se cuenta).
///   · EN_COLA solo cuenta si todavía no había nada.
///   · DLQ puede volver a FALLO_INTENTO o pasar a ENVIADA si se reprocesa la DLQ.
/// </summary>
public static class Transiciones
{
    public static Estado Siguiente(Estado actual, Estado nuevo) => (actual, nuevo) switch
    {
        (_, Estado.Duplicada) => actual,
        (Estado.Enviada, _) => Estado.Enviada,
        (Estado.Desconocido, Estado.EnCola) => Estado.EnCola,
        (_, Estado.EnCola) => actual,
        _ => nuevo,
    };
}
