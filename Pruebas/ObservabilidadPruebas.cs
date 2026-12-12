using EnviosService.Observabilidad;
using Notificaciones.Comun.Observabilidad;

namespace Notificaciones.Pruebas;

// Tarea 3 · SLO: consumo del presupuesto de error = (tasa de fallas en la ventana) / (1 − SLO).
public class ObservabilidadPruebas
{
    [Fact]
    public void Sin_fallas_el_consumo_es_cero()
    {
        var p = new PresupuestoError(0.99);
        Assert.Equal(0, p.Agregar(buenos: 100, malos: 0));
    }

    [Fact]
    public void Gastar_al_ritmo_justo_es_consumo_uno()
    {
        // SLO 99 %: 1 falla de cada 100 es exactamente el presupuesto.
        var p = new PresupuestoError(0.99);
        Assert.Equal(1, p.Agregar(buenos: 99, malos: 1), precision: 6);
    }

    [Fact]
    public void Treinta_por_ciento_de_fallas_dispara_la_alarma_predictiva()
    {
        // El caso de la Tarea 3: SMS con 30 % de fallas → consumo 30, por encima del umbral 14,4.
        var p = new PresupuestoError(0.99);
        double consumo = p.Agregar(buenos: 70, malos: 30);
        Assert.Equal(30, consumo, precision: 6);
        Assert.True(consumo > 14.4);
    }

    [Fact]
    public void La_ventana_olvida_los_periodos_viejos()
    {
        var p = new PresupuestoError(0.95, periodosVentana: 3);
        p.Agregar(0, 10);                       // un periodo malo
        Assert.Equal(20, p.Consumo, precision: 6);
        p.Agregar(10, 0); p.Agregar(10, 0);     // dos buenos: todavía cuenta el malo
        Assert.True(p.Consumo > 0);
        p.Agregar(10, 0);                       // el malo ya salió de la ventana de 3
        Assert.Equal(0, p.Consumo);
    }

    [Fact]
    public void Sin_trafico_no_hay_consumo()
    {
        var p = new PresupuestoError(0.99);
        Assert.Equal(0, p.Agregar(0, 0));
        Assert.Equal(0, p.TasaFallas);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1.5)]
    public void Un_SLO_fuera_de_rango_no_se_acepta(double slo) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PresupuestoError(slo));

    [Theory]
    [InlineData("CORREO", "Correo")]
    [InlineData("SMS", "Sms")]
    [InlineData("PEDIDO_ENVIADO", "PedidoEnviado")]
    [InlineData("RESTABLECER_CLAVE", "RestablecerClave")]
    public void Los_nombres_de_metrica_son_legibles(string entrada, string esperado) =>
        Assert.Equal(esperado, MetricasEnvios.Nombre(entrada));
}
