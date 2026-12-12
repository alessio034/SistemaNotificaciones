namespace Notificaciones.Comun.Observabilidad;

/// <summary>
/// Tarea 3 · Consumo del presupuesto de error de un SLO, sobre una ventana deslizante.
/// <para>
/// Un SLO del 99 % deja un presupuesto de error del 1 %. El consumo dice a qué velocidad se gasta:
///   consumo = (eventos malos / eventos totales en la ventana) / (1 − SLO)
/// · 1    = al ritmo justo: el presupuesto dura exactamente el periodo del SLO (30 días).
/// · 14,4 = se acaba en unos 2 días (30 / 14,4 ≈ 2,1). Es el umbral clásico de una alarma predictiva:
///          avisa cuando la tendencia ya es mala, antes de que el SLO del mes esté roto.
/// </para>
/// Se usa una ventana de varios periodos y no solo el último: con poco tráfico, un solo periodo salta mucho.
/// No sabe nada de CloudWatch: se prueba sola (Pruebas/ObservabilidadPruebas.cs).
/// </summary>
public class PresupuestoError(double slo, int periodosVentana = 6)
{
    private readonly Queue<(double Buenos, double Malos)> _ventana = new();

    public double Slo { get; } = slo is > 0 and < 1 ? slo : throw new ArgumentOutOfRangeException(nameof(slo));

    /// <summary>Agrega lo que pasó en un periodo (10 s) y devuelve el consumo sobre la ventana.</summary>
    public double Agregar(double buenos, double malos)
    {
        _ventana.Enqueue((buenos, malos));
        while (_ventana.Count > periodosVentana) _ventana.Dequeue();
        return Consumo;
    }

    public double Total => _ventana.Sum(p => p.Buenos + p.Malos);

    /// <summary>Proporción de eventos malos en la ventana (0 si no hubo eventos).</summary>
    public double TasaFallas => Total == 0 ? 0 : _ventana.Sum(p => p.Malos) / Total;

    public double Consumo => Calcular(TasaFallas, Slo);

    public static double Calcular(double tasaFallas, double slo) => tasaFallas / (1 - slo);
}
