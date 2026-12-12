using ApiGateway.BFF.Mensajeria;
using ApiGateway.BFF.Metricas;
using ApiGateway.BFF.Modelos;
using ApiGateway.BFF.Optimizacion;
using ECommerceGRPC.Users;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Notificaciones.Auditoria;
using Notificaciones.Comun.Mensajeria;
using Notificaciones.Plantillas;

namespace ApiGateway.BFF.Controllers;

// R1 · El punto de entrada del sistema. Lo síncrono (gRPC) es solo lo que hace falta para aceptar:
//   Usuarios  → ¿existe y está activo el destinatario?
//   Plantillas → el texto del mensaje según el tipo y el canal
// y lo lento (enviar) va por la cola SQS: el cliente recibe 202 sin esperar el envío (R3).
[ApiController]
[Route("api/v1/notificaciones")]
[Authorize]
public class NotificacionesController(
    CacheDestinatarios destinatarios,
    IConfiguration config,
    PlantillasService.PlantillasServiceClient plantillas,
    AuditoriaService.AuditoriaServiceClient auditoria,
    PublicadorEnvios publicador,
    ILogger<NotificacionesController> log) : ControllerBase
{
    /// <summary>Pide una notificación. Responde 202 en cuanto queda en la cola; el envío ocurre después.</summary>
    /// <remarks>
    /// Valida al destinatario en Usuarios, arma el texto con Plantillas y publica el envío en la cola SQS
    /// «notificaciones-envios». El consumidor lo envía por el canal y lo registra en Auditoría.
    ///
    /// Un Admin puede notificar a cualquier usuario; un Cliente, solo a sí mismo.
    /// Con el encabezado **Idempotency-Key**, repetir la misma solicitud devuelve el mismo id y no se envía dos veces.
    ///
    /// Ejemplo: `{"usuarioId": 2, "canal": "CORREO", "tipo": "PEDIDO_ENVIADO", "datos": {"pedido": "1001", "dias": "2"}}`
    /// </remarks>
    /// <response code="202">Aceptada: está en la cola. Consulte su estado en la dirección de «consultar».</response>
    /// <response code="400">Datos inválidos: canal o tipo que no existen, o falta una variable de la plantilla.</response>
    /// <response code="401">Sin token o con un token vencido.</response>
    /// <response code="403">Un Cliente quiso notificar a otro usuario.</response>
    /// <response code="404">El destinatario no existe.</response>
    /// <response code="422">El destinatario está desactivado.</response>
    /// <response code="503">Un servicio interno no responde o su circuito está abierto (trae Retry-After).</response>
    [HttpPost]
    [EnableRateLimiting("notificaciones")]
    [ProducesResponseType<NotificacionAceptadaDto>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<NotificacionAceptadaDto>> Crear(
        CrearNotificacionDto dto, [FromHeader(Name = "Idempotency-Key")] string? claveIdempotencia, CancellationToken ct)
    {
        if (!User.IsInRole("Admin") && User.FindFirst("sub")?.Value != dto.UsuarioId.ToString())
            return Problem(statusCode: 403, title: "Un Cliente solo puede pedir notificaciones para sí mismo.");

        var canal = Canales.Normalizar(dto.Canal)!;

        // 1 · Usuarios: ¿existe y está activo? (NotFound → 404 en RpcExceptionHandler). Tarea 3: con caché corta.
        var usuario = await destinatarios.ObtenerAsync(dto.UsuarioId, ct);
        if (!usuario.IsActive)
            return Problem(statusCode: 422, title: "El destinatario está desactivado.", detail: $"El usuario {usuario.Id} no recibe notificaciones.");

        // 2 · Plantillas: el texto. Un tipo que no existe o una variable que falta son datos inválidos → 400.
        RenderizarPlantillaReply texto;
        try
        {
            texto = await plantillas.RenderizarPlantillaAsync(Mapeos.ARenderizar(dto, canal, usuario.Name), cancellationToken: ct);
        }
        catch (RpcException ex) when (ex.StatusCode is Grpc.Core.StatusCode.NotFound or Grpc.Core.StatusCode.InvalidArgument)
        {
            ModelState.AddModelError(ex.StatusCode == Grpc.Core.StatusCode.NotFound ? "tipo" : "datos", ex.Status.Detail);
            return ValidationProblem();
        }

        // 3 · Cola: el envío se hace después, en EnviosService.
        var destino = canal == Canales.Correo ? usuario.Email : Canales.TelefonoSimulado(usuario.Id);
        var id = IdsNotificacion.Crear(claveIdempotencia, User.FindFirst("sub")?.Value ?? "anonimo");
        var solicitud = Mapeos.ASolicitud(id, dto, canal, destino, texto);
        // 4 · Auditoría: EN_COLA. Si no responde, la notificación igual sale (el consumidor la audita al enviarla).
        // Tarea 3: EN_COLA no depende de la publicación, así que puede ir A LA VEZ (Optimizacion:AuditarEnParalelo).
        async Task AuditarEnCola()
        {
            try { await auditoria.RegistrarEventoAsync(Mapeos.AEnCola(solicitud), cancellationToken: ct); }
            catch (RpcException ex) { log.LogWarning("{Id}: no se registró EN_COLA ({Codigo}); el consumidor la auditará.", id, ex.StatusCode); }
        }

        if (config.GetValue("Optimizacion:AuditarEnParalelo", true))
        {
            var auditando = AuditarEnCola();
            try { await publicador.PublicarAsync(solicitud, ct); }
            finally { await auditando; }        // si la cola falla, igual se espera a Auditoría antes del 503
        }
        else
        {
            await publicador.PublicarAsync(solicitud, ct);
            await AuditarEnCola();
        }

        HttpContext.Items[MetricasNotificacionesMiddleware.Clave] = (solicitud.Canal, solicitud.Tipo);
        return AcceptedAtAction(nameof(Obtener), new { id }, Mapeos.AAceptada(solicitud));
    }

    /// <summary>El estado de una notificación y su historial (EN_COLA, FALLO_INTENTO, ENVIADA, DLQ…).</summary>
    /// <remarks>Lo responde Auditoría. Un Cliente solo puede ver las suyas.</remarks>
    [HttpGet("{id}")]
    [EnableRateLimiting("consultas")]
    [ProducesResponseType<NotificacionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<NotificacionDto>> Obtener(string id, CancellationToken ct)
    {
        var n = await auditoria.ConsultarNotificacionAsync(new ConsultarNotificacionRequest { NotificacionId = id }, cancellationToken: ct);
        if (!User.IsInRole("Admin") && User.FindFirst("sub")?.Value != n.UsuarioId.ToString())
            return Forbid();
        return Ok(Mapeos.ADto(n));
    }
}
