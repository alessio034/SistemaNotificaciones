using System.Diagnostics;
using ECommerceGRPC.Users;
using Microsoft.Extensions.Caching.Memory;

namespace ApiGateway.BFF.Optimizacion;

/// <summary>
/// Tarea 3 · Optimización medida (docs/COSTOS.md). En Jaeger, GetUser (Usuarios → SQL Server) era el tramo más
/// largo de cada POST /api/v1/notificaciones, y casi siempre preguntaba por los mismos destinatarios.
/// Esta caché guarda cada usuario unos segundos (Optimizacion:CacheUsuariosSegundos; 0 = apagada).
/// <para>
/// Lo que se paga: si un usuario se desactiva, el gateway puede seguir aceptándole notificaciones hasta que vence
/// su entrada (30 s por defecto). Un usuario que NO existe no se guarda: el 404 siempre es inmediato y correcto.
/// </para>
/// </summary>
public class CacheDestinatarios(UserService.UserServiceClient usuarios, IMemoryCache cache, IConfiguration config)
{
    private TimeSpan Vida => TimeSpan.FromSeconds(config.GetValue("Optimizacion:CacheUsuariosSegundos", 30));

    public async Task<UserReply> ObtenerAsync(int id, CancellationToken ct)
    {
        var vida = Vida;
        if (vida > TimeSpan.Zero && cache.TryGetValue(id, out UserReply? guardado) && guardado is not null)
        {
            Activity.Current?.SetTag("destinatario.cache", "hit");
            return guardado;
        }

        var usuario = await usuarios.GetUserAsync(new GetUserRequest { Id = id }, cancellationToken: ct);
        if (vida > TimeSpan.Zero) cache.Set(id, usuario, vida);
        Activity.Current?.SetTag("destinatario.cache", vida > TimeSpan.Zero ? "miss" : "apagada");
        return usuario;
    }
}
