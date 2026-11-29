using System.ComponentModel.DataAnnotations;
using ApiGateway.BFF.Modelos;
using EnviosService.Envios;
using Notificaciones.Comun.Mensajeria;

namespace Notificaciones.Pruebas;

// R4 · Idempotencia por id de notificación (= id del evento).
public class IdempotenciaPruebas
{
    [Fact]
    public void La_misma_clave_del_mismo_usuario_da_el_mismo_id()
    {
        Assert.Equal(IdsNotificacion.Crear("pedido-1001", "1"), IdsNotificacion.Crear("pedido-1001", "1"));
    }

    [Fact]
    public void Claves_o_usuarios_distintos_dan_ids_distintos()
    {
        var id = IdsNotificacion.Crear("pedido-1001", "1");
        Assert.NotEqual(id, IdsNotificacion.Crear("pedido-1002", "1"));
        Assert.NotEqual(id, IdsNotificacion.Crear("pedido-1001", "2"));
    }

    [Fact]
    public void Sin_clave_cada_solicitud_recibe_un_id_nuevo()
    {
        Assert.NotEqual(IdsNotificacion.Crear(null, "1"), IdsNotificacion.Crear(null, "1"));
        Assert.True(Guid.TryParse(IdsNotificacion.Crear("", "1"), out _));
    }

    [Fact]
    public void El_consumidor_reconoce_lo_que_ya_envio()
    {
        var d = new ControlDuplicados();
        Assert.Equal(EstadoLocal.Ninguno, d.EstadoDe("n1"));

        d.MarcarEnviada("n1");                       // salió por el canal, falta auditar
        Assert.Equal(EstadoLocal.EnviadaSinAuditar, d.EstadoDe("n1"));

        d.MarcarCompleta("n1");                      // auditada: lo que llegue después es duplicado
        d.MarcarEnviada("n1");
        Assert.Equal(EstadoLocal.Completa, d.EstadoDe("n1"));
    }

    [Fact]
    public void Dos_copias_en_paralelo_solo_una_se_procesa()
    {
        var d = new ControlDuplicados();
        Assert.True(d.Reservar("n1"));
        Assert.False(d.Reservar("n1"));
        d.Liberar("n1");
        Assert.True(d.Reservar("n1"));
    }
}

// R1 · Validación del POST /api/v1/notificaciones (lo que responde 400).
public class ValidacionPruebas
{
    private static List<ValidationResult> Validar(CrearNotificacionDto dto)
    {
        var errores = new List<ValidationResult>();
        Validator.TryValidateObject(dto, new ValidationContext(dto), errores, validateAllProperties: true);
        return errores;
    }

    [Fact]
    public void Una_solicitud_correcta_no_tiene_errores()
    {
        Assert.Empty(Validar(new CrearNotificacionDto(2, "correo", "PEDIDO_ENVIADO", new() { ["pedido"] = "1001" })));
    }

    [Theory]
    [InlineData(0, "CORREO", "BIENVENIDA")]      // usuario inválido
    [InlineData(2, "FAX", "BIENVENIDA")]         // canal que no existe
    [InlineData(2, "SMS", "")]                   // sin tipo
    public void Datos_invalidos_dan_error(int usuarioId, string canal, string tipo)
    {
        Assert.NotEmpty(Validar(new CrearNotificacionDto(usuarioId, canal, tipo, null)));
    }

    [Fact]
    public void Mas_de_veinte_variables_es_un_error()
    {
        var datos = Enumerable.Range(1, 21).ToDictionary(i => $"v{i}", i => "x");
        Assert.NotEmpty(Validar(new CrearNotificacionDto(2, "SMS", "BIENVENIDA", datos)));
    }

    [Theory]
    [InlineData("correo", "CORREO")]
    [InlineData(" Sms ", "SMS")]
    [InlineData("whatsapp", null)]
    public void Canales_se_normalizan(string entrada, string? esperado) =>
        Assert.Equal(esperado, Canales.Normalizar(entrada));
}
