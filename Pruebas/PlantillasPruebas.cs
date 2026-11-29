using PlantillasService.gRPC.Plantillas;

namespace Notificaciones.Pruebas;

// R2 · Plantillas: el texto de cada notificación.
public class PlantillasPruebas
{
    private readonly MotorPlantillas _motor = new();

    [Fact]
    public void Reemplaza_todas_las_variables()
    {
        var t = _motor.Renderizar("PEDIDO_ENVIADO", "CORREO",
            new Dictionary<string, string> { ["nombre"] = "Ana", ["pedido"] = "1001", ["dias"] = "2" });

        Assert.Equal("Su pedido 1001 salió", t.Asunto);
        Assert.Contains("Hola Ana: su pedido 1001 salió hoy", t.Cuerpo);
        Assert.DoesNotContain("{", t.Cuerpo);
        Assert.Equal("v2", t.Version);
    }

    [Fact]
    public void Tipo_y_canal_no_distinguen_mayusculas()
    {
        var t = _motor.Renderizar("bienvenida", "sms", new Dictionary<string, string> { ["nombre"] = "Luis" });
        Assert.Equal("Hola Luis, su cuenta en la tienda quedó lista.", t.Cuerpo);
        Assert.Equal("", t.Asunto);   // el SMS no lleva asunto
    }

    [Fact]
    public void Si_falta_una_variable_dice_cuales_faltan()
    {
        var ex = Assert.Throws<VariablesFaltantesException>(() =>
            _motor.Renderizar("PEDIDO_ENVIADO", "SMS", new Dictionary<string, string> { ["nombre"] = "Ana" }));

        Assert.Equal(["pedido", "dias"], ex.Faltan);
    }

    [Fact]
    public void Una_variable_vacia_cuenta_como_faltante()
    {
        Assert.Throws<VariablesFaltantesException>(() =>
            _motor.Renderizar("RESTABLECER_CLAVE", "SMS", new Dictionary<string, string> { ["codigo"] = "  " }));
    }

    [Fact]
    public void Tipo_que_no_existe_lanza_PlantillaNoEncontrada()
    {
        Assert.Throws<PlantillaNoEncontradaException>(() =>
            _motor.Renderizar("CUMPLEANOS", "CORREO", new Dictionary<string, string>()));
    }

    [Fact]
    public void Cada_tipo_tiene_plantilla_de_correo_y_de_sms()
    {
        foreach (var tipo in _motor.Todas.Select(p => p.Tipo).Distinct())
        {
            Assert.NotNull(_motor.Obtener(tipo, "CORREO"));
            Assert.NotNull(_motor.Obtener(tipo, "SMS"));
        }
    }

    [Fact]
    public void Las_variables_se_detectan_sin_repetir()
    {
        var p = _motor.Obtener("PAGO_RECIBIDO", "CORREO");
        Assert.Equal(["pedido", "nombre", "monto"], p.Variables);
    }
}
