using ApiGateway.BFF.Modelos;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Notificaciones.Plantillas;

namespace ApiGateway.BFF.Controllers;

// Las plantillas disponibles, para saber qué «tipo» y qué «datos» pedir en POST /api/v1/notificaciones.
[ApiController]
[Route("api/v1/plantillas")]
[Authorize]
public class PlantillasController(PlantillasService.PlantillasServiceClient plantillas) : ControllerBase
{
    /// <summary>Lista las plantillas: tipo, canal, texto y las variables que necesita cada una.</summary>
    /// <remarks>Por dentro llama a ListarPlantillas (server streaming) y junta los mensajes en una lista JSON.</remarks>
    /// <param name="canal">Opcional: CORREO o SMS.</param>
    [HttpGet]
    [EnableRateLimiting("consultas")]
    [ProducesResponseType<List<PlantillaDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<PlantillaDto>>> Listar([FromQuery] string? canal, CancellationToken ct)
    {
        using var llamada = plantillas.ListarPlantillas(new ListarPlantillasRequest { Canal = canal ?? "" }, cancellationToken: ct);
        var lista = new List<PlantillaDto>();
        await foreach (var p in llamada.ResponseStream.ReadAllAsync(ct))
            lista.Add(Mapeos.ADto(p));
        return Ok(lista);
    }

    /// <summary>Una plantilla por tipo y canal.</summary>
    [HttpGet("{tipo}/{canal}")]
    [EnableRateLimiting("consultas")]
    [ProducesResponseType<PlantillaDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PlantillaDto>> Obtener(string tipo, string canal, CancellationToken ct) =>
        Ok(Mapeos.ADto(await plantillas.ObtenerPlantillaAsync(new ObtenerPlantillaRequest { Tipo = tipo, Canal = canal }, cancellationToken: ct)));
}
