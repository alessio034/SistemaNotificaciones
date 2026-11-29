using System.Text.RegularExpressions;

namespace PlantillasService.gRPC.Plantillas;

/// <summary>Una plantilla: el texto de un tipo de notificación para un canal, con {variables}.</summary>
public record Plantilla(string Tipo, string Canal, string Asunto, string Cuerpo, string Version, string Descripcion)
{
    /// <summary>Las variables que usa (en el asunto o en el cuerpo), sin repetir y en orden de aparición.</summary>
    public IReadOnlyList<string> Variables { get; } =
        MotorPlantillas.Variable.Matches(Asunto + " " + Cuerpo).Select(m => m.Groups[1].Value).Distinct().ToList();
}

public record TextoRenderizado(string Asunto, string Cuerpo, string Version);

public class PlantillaNoEncontradaException(string tipo, string canal)
    : Exception($"No hay plantilla «{tipo}» para el canal {canal}.");

public class VariablesFaltantesException(string tipo, IReadOnlyList<string> faltan)
    : Exception($"La plantilla «{tipo}» necesita: {string.Join(", ", faltan)}.")
{
    public IReadOnlyList<string> Faltan { get; } = faltan;
}

/// <summary>
/// Catálogo de plantillas y reemplazo de variables. No sabe nada de gRPC: así se prueba sola
/// (Pruebas/PlantillasPruebas.cs) y el servicio gRPC solo traduce sus excepciones a códigos gRPC.
/// </summary>
public class MotorPlantillas
{
    internal static readonly Regex Variable = new(@"\{([a-zA-Z_][a-zA-Z0-9_]*)\}", RegexOptions.Compiled);

    private readonly Dictionary<(string Tipo, string Canal), Plantilla> _plantillas;

    public MotorPlantillas(IEnumerable<Plantilla>? plantillas = null) =>
        _plantillas = (plantillas ?? Catalogo()).ToDictionary(p => (p.Tipo, p.Canal));

    public IEnumerable<Plantilla> Todas => _plantillas.Values.OrderBy(p => p.Tipo).ThenBy(p => p.Canal);

    public Plantilla Obtener(string tipo, string canal) =>
        _plantillas.TryGetValue((Clave(tipo), Clave(canal)), out var p) ? p : throw new PlantillaNoEncontradaException(tipo, canal);

    /// <summary>Reemplaza cada {variable}. Si falta alguna, lanza VariablesFaltantesException con TODAS las que faltan.</summary>
    public TextoRenderizado Renderizar(string tipo, string canal, IReadOnlyDictionary<string, string> variables)
    {
        var p = Obtener(tipo, canal);
        var faltan = p.Variables.Where(v => !variables.TryGetValue(v, out var valor) || string.IsNullOrWhiteSpace(valor)).ToList();
        if (faltan.Count > 0)
            throw new VariablesFaltantesException(p.Tipo, faltan);

        string Reemplazar(string texto) => Variable.Replace(texto, m => variables[m.Groups[1].Value].Trim());
        return new TextoRenderizado(Reemplazar(p.Asunto), Reemplazar(p.Cuerpo), p.Version);
    }

    private static string Clave(string valor) => valor.Trim().ToUpperInvariant();

    /// <summary>Las plantillas del sistema. {nombre} lo pone el gateway con el nombre del usuario destinatario.</summary>
    public static IEnumerable<Plantilla> Catalogo() =>
    [
        new("BIENVENIDA", "CORREO", "Bienvenido a la tienda, {nombre}",
            "Hola {nombre}: su cuenta quedó lista. Ya puede comprar y seguir sus pedidos desde la aplicación.",
            "v1", "Al crear una cuenta"),
        new("BIENVENIDA", "SMS", "",
            "Hola {nombre}, su cuenta en la tienda quedó lista.", "v1", "Al crear una cuenta"),

        new("PEDIDO_ENVIADO", "CORREO", "Su pedido {pedido} salió",
            "Hola {nombre}: su pedido {pedido} salió hoy de la bodega. Llegará en {dias} día(s) hábil(es).",
            "v2", "Cuando el pedido sale de la bodega"),
        new("PEDIDO_ENVIADO", "SMS", "",
            "{nombre}, su pedido {pedido} salió. Llega en {dias} dia(s).", "v2", "Cuando el pedido sale de la bodega"),

        new("PAGO_RECIBIDO", "CORREO", "Recibimos su pago del pedido {pedido}",
            "Hola {nombre}: recibimos su pago de {monto} por el pedido {pedido}. Gracias por su compra.",
            "v1", "Cuando se confirma el cobro"),
        new("PAGO_RECIBIDO", "SMS", "",
            "Pago de {monto} recibido para el pedido {pedido}. Gracias, {nombre}.", "v1", "Cuando se confirma el cobro"),

        new("RESTABLECER_CLAVE", "CORREO", "Su código para cambiar la clave",
            "Hola {nombre}: su código es {codigo}. Vence en 10 minutos. Si no lo pidió, ignore este correo.",
            "v1", "Cuando el usuario olvida su clave"),
        new("RESTABLECER_CLAVE", "SMS", "",
            "Su codigo es {codigo}. Vence en 10 minutos.", "v1", "Cuando el usuario olvida su clave"),
    ];
}
