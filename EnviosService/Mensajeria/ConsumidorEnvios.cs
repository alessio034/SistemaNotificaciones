using System.Text.Json;
using Amazon.SQS;
using Amazon.SQS.Model;
using EnviosService.Envios;
using Grpc.Core;
using Notificaciones.Auditoria;
using Notificaciones.Comun.Mensajeria;

namespace EnviosService.Mensajeria;

// R3 + R4 · Consumidor de la cola «notificaciones-envios».
//   recibir (long polling) → ¿duplicado? → enviar por el canal → auditar ENVIADA → BORRAR el mensaje.
// Si el canal falla, el mensaje NO se borra: SQS lo vuelve a mostrar cuando vence el visibility timeout (5 s).
// Después de maxReceiveCount = 3 recepciones sin borrar, la redrive policy lo manda a la DLQ.
// Envios:Paralelismo dice cuántos mensajes de un lote se procesan a la vez (1 = de uno en uno).
public class ConsumidorEnvios(
    IAmazonSQS sqs,
    IConfiguration config,
    SimuladorCanales canales,
    ControlDuplicados duplicados,
    AuditoriaService.AuditoriaServiceClient auditoria,
    ILogger<ConsumidorEnvios> log) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private int MaxRecepciones => config.GetValue("Mensajeria:MaxRecepciones", 3);
    private int Paralelismo => Math.Max(1, config.GetValue("Envios:Paralelismo", 10));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        string url = await EsperarCola(config["Mensajeria:ColaEnvios"]!, ct);
        log.LogInformation("Escuchando {Url} · paralelismo {P} · DLQ después de {N} recepciones", url, Paralelismo, MaxRecepciones);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var resp = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
                {
                    QueueUrl = url,
                    MaxNumberOfMessages = 10,
                    WaitTimeSeconds = 20,                                       // long polling
                    MessageSystemAttributeNames = ["ApproximateReceiveCount"],  // para contar los intentos
                }, ct);

                var mensajes = resp.Messages ?? [];
                if (mensajes.Count == 0) continue;
                await Parallel.ForEachAsync(mensajes, new ParallelOptions { MaxDegreeOfParallelism = Paralelismo, CancellationToken = ct },
                    async (m, t) => await Procesar(url, m, t));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                log.LogError("No se pudo leer la cola: {Error}. Reintento en 5 s.", ex.Message);
                await Task.Delay(5000, ct);
            }
        }
    }

    private async Task Procesar(string url, Message m, CancellationToken ct)
    {
        int intento = m.Attributes is not null && m.Attributes.TryGetValue("ApproximateReceiveCount", out var c) ? int.Parse(c) : 1;

        SolicitudEnvio? s;
        try { s = JsonSerializer.Deserialize<SolicitudEnvio>(m.Body, Json); }
        catch (JsonException) { s = null; }
        if (s is null || string.IsNullOrEmpty(s.NotificacionId))
        {
            log.LogError("Mensaje ilegible (intento {Intento}); no se borra y terminará en la DLQ: {Cuerpo}", intento, m.Body);
            return;
        }

        // Dos copias del mismo mensaje en el mismo lote: solo una sigue.
        if (!duplicados.Reservar(s.NotificacionId))
        {
            log.LogWarning("Duplicado en el mismo lote: {Id}; se deja para la próxima recepción.", s.NotificacionId);
            return;
        }
        try
        {
            await ProcesarReservado(url, m, s, intento, ct);
        }
        finally
        {
            duplicados.Liberar(s.NotificacionId);
        }
    }

    private async Task ProcesarReservado(string url, Message m, SolicitudEnvio s, int intento, CancellationToken ct)
    {
        // ── R4 · Idempotencia ───────────────────────────────────────────────
        var local = duplicados.EstadoDe(s.NotificacionId);
        if (local == EstadoLocal.Ninguno)
        {
            // La memoria no la conoce (o el servicio se reinició): Auditoría guarda lo que ya se envió.
            try
            {
                var previa = await auditoria.ConsultarNotificacionAsync(new ConsultarNotificacionRequest { NotificacionId = s.NotificacionId }, cancellationToken: ct);
                if (previa.Estado == EstadoNotificacion.Enviada) local = EstadoLocal.Completa;
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound) { }
            catch (RpcException ex)
            {
                log.LogWarning("{Id}: Auditoría no responde ({Codigo}); sin saber si ya se envió, no se envía. Vuelve a la cola.",
                    s.NotificacionId, ex.StatusCode);
                return;
            }
        }

        if (local == EstadoLocal.Completa)
        {
            log.LogWarning("Duplicado: {Id} ya se había enviado; se borra sin enviar otra vez.", s.NotificacionId);
            await Auditar(s, EstadoNotificacion.Duplicada, intento, "copia repetida del mensaje: no se envió", ct);
            duplicados.MarcarCompleta(s.NotificacionId);
            await Borrar(url, m, ct);
            return;
        }

        // ── Envío por el canal ──────────────────────────────────────────────
        if (local != EstadoLocal.EnviadaSinAuditar)
        {
            try
            {
                await canales.EnviarAsync(s, intento, ct);
                duplicados.MarcarEnviada(s.NotificacionId);
            }
            catch (CanalNoDisponibleException ex)
            {
                bool ultimo = intento >= MaxRecepciones;
                log.LogError("{Id}: intento {Intento} de {Max} falló ({Motivo}). {Que}", s.NotificacionId, intento, MaxRecepciones, ex.Message,
                    ultimo ? "Era el último: SQS lo mueve a la DLQ." : "El mensaje NO se borra: vuelve a la cola en 5 s.");
                await Auditar(s, EstadoNotificacion.FalloIntento, intento, ex.Message, ct);
                if (ultimo)
                    await Auditar(s, EstadoNotificacion.Dlq, intento, $"falló {intento} veces: pasa a la DLQ", ct);
                return;
            }
        }

        // ── Auditoría y borrado: se borra SOLO cuando el envío quedó registrado ──
        if (!await Auditar(s, EstadoNotificacion.Enviada, intento, $"plantilla {s.VersionPlantilla}", ct))
        {
            log.LogWarning("{Id}: enviada pero sin auditar; el mensaje vuelve a la cola y la próxima vez solo se audita.", s.NotificacionId);
            return;
        }
        duplicados.MarcarCompleta(s.NotificacionId);
        await Borrar(url, m, ct);
    }

    /// <summary>Registra un evento en Auditoría (pasa por Polly: reintento + circuito). Devuelve false si no se pudo.</summary>
    private async Task<bool> Auditar(SolicitudEnvio s, EstadoNotificacion estado, int intento, string detalle, CancellationToken ct)
    {
        try
        {
            await auditoria.RegistrarEventoAsync(new RegistrarEventoRequest
            {
                NotificacionId = s.NotificacionId, Estado = estado, UsuarioId = s.UsuarioId, Canal = s.Canal, Tipo = s.Tipo,
                Destino = s.Destino, Intento = intento, CreadaEl = s.CreadaEl.ToUniversalTime().ToString("O"), Detalle = detalle,
            }, cancellationToken: ct);
            return true;
        }
        catch (RpcException ex)
        {
            log.LogError("{Id}: no se pudo auditar {Estado} ({Codigo}: {Detalle})", s.NotificacionId, estado, ex.StatusCode, ex.Status.Detail);
            return false;
        }
    }

    private async Task Borrar(string url, Message m, CancellationToken ct) =>
        await sqs.DeleteMessageAsync(url, m.ReceiptHandle, ct);

    // LocalStack crea las colas al arrancar: si el servicio llega antes, espera.
    private async Task<string> EsperarCola(string nombre, CancellationToken ct)
    {
        while (true)
        {
            try { return (await sqs.GetQueueUrlAsync(nombre, ct)).QueueUrl; }
            catch (Exception ex) when (ex is QueueDoesNotExistException or HttpRequestException or Amazon.Runtime.AmazonServiceException)
            {
                log.LogWarning("La cola {Cola} todavía no existe o LocalStack no responde; reintento en 3 s.", nombre);
                await Task.Delay(3000, ct);
            }
        }
    }
}
