using Grpc.Core;
using Notificaciones.Plantillas;
using PlantillasService.gRPC.Plantillas;

namespace PlantillasService.gRPC.Services;

// Implementación de Protos/plantillas.proto. La lógica está en MotorPlantillas; aquí solo se traducen
// sus resultados y excepciones al contrato gRPC.
public class PlantillasGrpcService(MotorPlantillas motor, ILogger<PlantillasGrpcService> log)
    : Notificaciones.Plantillas.PlantillasService.PlantillasServiceBase
{
    public override Task<RenderizarPlantillaReply> RenderizarPlantilla(RenderizarPlantillaRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Tipo) || string.IsNullOrWhiteSpace(request.Canal))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "tipo y canal son obligatorios."));

        try
        {
            var texto = motor.Renderizar(request.Tipo, request.Canal, request.Variables);
            log.LogInformation("Plantilla {Tipo}/{Canal} {Version} renderizada", request.Tipo, request.Canal, texto.Version);
            return Task.FromResult(new RenderizarPlantillaReply { Asunto = texto.Asunto, Cuerpo = texto.Cuerpo, Version = texto.Version });
        }
        catch (PlantillaNoEncontradaException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (VariablesFaltantesException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    public override async Task ListarPlantillas(ListarPlantillasRequest request,
        IServerStreamWriter<PlantillaReply> responseStream, ServerCallContext context)
    {
        foreach (var p in motor.Todas.Where(p => string.IsNullOrWhiteSpace(request.Canal)
                                                 || p.Canal.Equals(request.Canal.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            await responseStream.WriteAsync(AReply(p));
        }
    }

    public override Task<PlantillaReply> ObtenerPlantilla(ObtenerPlantillaRequest request, ServerCallContext context)
    {
        try { return Task.FromResult(AReply(motor.Obtener(request.Tipo, request.Canal))); }
        catch (PlantillaNoEncontradaException ex) { throw new RpcException(new Status(StatusCode.NotFound, ex.Message)); }
    }

    private static PlantillaReply AReply(Plantilla p)
    {
        var r = new PlantillaReply
        {
            Tipo = p.Tipo, Canal = p.Canal, Asunto = p.Asunto, Cuerpo = p.Cuerpo, Version = p.Version, Descripcion = p.Descripcion,
        };
        r.Variables.AddRange(p.Variables);
        return r;
    }
}
