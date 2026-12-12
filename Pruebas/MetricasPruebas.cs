using AuditoriaService.gRPC.Dominio;

namespace Notificaciones.Pruebas;

// R7 · Métricas: enviadas, fallidas, éxito por canal y latencia por tipo.
public class MetricasPruebas
{
    [Fact]
    public void P95_de_cien_valores_es_el_95()
    {
        var valores = Enumerable.Range(1, 100).Select(v => (double)v);
        Assert.Equal(95, CalculadoraMetricas.Percentil(valores, 95));
        Assert.Equal(50, CalculadoraMetricas.Percentil(valores, 50));
        Assert.Equal(99, CalculadoraMetricas.Percentil(valores, 99));
        Assert.Equal(100, CalculadoraMetricas.Percentil(valores, 100));
    }

    [Fact]
    public void Percentil_de_una_lista_vacia_es_cero_y_no_importa_el_orden()
    {
        Assert.Equal(0, CalculadoraMetricas.Percentil([], 95));
        Assert.Equal(30, CalculadoraMetricas.Percentil([30, 10, 20], 95));
    }

    [Fact]
    public void Cuenta_enviadas_fallidas_pendientes_y_tasa_por_canal()
    {
        DatosNotificacion N(Estado e, string canal, string tipo = "BIENVENIDA", double? ms = null, int dup = 0) => new(e, canal, tipo, ms, dup);
        var datos = new List<DatosNotificacion>
        {
            N(Estado.Enviada, "CORREO", ms: 100),
            N(Estado.Enviada, "CORREO", ms: 300, dup: 2),
            N(Estado.Enviada, "SMS", ms: 200),
            N(Estado.Dlq, "SMS"),
            N(Estado.EnCola, "CORREO"),
            N(Estado.FalloIntento, "SMS"),
        };

        var m = CalculadoraMetricas.Calcular(datos, new Dictionary<string, long> { ["SMS"] = 4 });

        Assert.Equal(6, m.Total);
        Assert.Equal(3, m.Enviadas);
        Assert.Equal(1, m.Fallidas);
        Assert.Equal(2, m.Pendientes);
        Assert.Equal(2, m.DuplicadosEvitados);
        Assert.Equal(0.75, m.TasaExito);

        var correo = m.PorCanal.Single(c => c.Canal == "CORREO");
        var sms = m.PorCanal.Single(c => c.Canal == "SMS");
        Assert.Equal(1.0, correo.TasaExito);
        Assert.Equal(0.5, sms.TasaExito);
        Assert.Equal(4, sms.IntentosFallidos);

        var tipo = Assert.Single(m.PorTipo);
        Assert.Equal(3, tipo.Enviadas);
        Assert.Equal(200, tipo.PromedioMs);
        Assert.Equal(300, tipo.P95Ms);
        Assert.Equal(300, tipo.P99Ms);
    }

    [Fact]
    public void Sin_nada_terminado_la_tasa_es_cero()
    {
        var m = CalculadoraMetricas.Calcular([new DatosNotificacion(Estado.EnCola, "CORREO", "BIENVENIDA", null, 0)]);
        Assert.Equal(0, m.TasaExito);
        Assert.Empty(m.PorTipo);
    }
}

// Auditoría: el estado actual no depende del orden en que llegan los eventos.
public class TransicionesPruebas
{
    [Theory]
    [InlineData(Estado.Desconocido, Estado.EnCola, Estado.EnCola)]
    [InlineData(Estado.Enviada, Estado.EnCola, Estado.Enviada)]        // el EN_COLA del gateway llegó tarde
    [InlineData(Estado.Enviada, Estado.Duplicada, Estado.Enviada)]     // una copia repetida no cambia nada
    [InlineData(Estado.Enviada, Estado.FalloIntento, Estado.Enviada)]
    [InlineData(Estado.EnCola, Estado.FalloIntento, Estado.FalloIntento)]
    [InlineData(Estado.FalloIntento, Estado.Dlq, Estado.Dlq)]
    [InlineData(Estado.Dlq, Estado.Enviada, Estado.Enviada)]           // se reprocesó la DLQ
    [InlineData(Estado.Dlq, Estado.EnCola, Estado.Dlq)]
    public void Siguiente_estado(Estado actual, Estado nuevo, Estado esperado) =>
        Assert.Equal(esperado, Transiciones.Siguiente(actual, nuevo));
}
