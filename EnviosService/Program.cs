// EnviosService · puerto 5003 · el consumidor de la cola de envíos.
//   Por dentro: ConsumidorEnvios (BackgroundService) lee «notificaciones-envios», envía por el canal
//   (correo o SMS, simulados) y registra cada envío en AuditoriaService.gRPC (7006).
//   Por fuera: endpoints REST de apoyo para las pruebas y el video (no pasan por el gateway):
//     GET  /envios                                       → los últimos envíos realizados
//     GET  /colas                                        → mensajes en la cola y en su DLQ
//     GET  /simulacion                                   → cómo está configurado cada canal
//     POST /simulacion/canal?canal=SMS&caido=true        → el canal falla siempre (reintentos → DLQ)
//     POST /simulacion/canal?canal=CORREO&tasaFallo=0.2  → falla el 20 % de los envíos
//     POST /simulacion/canal?canal=SMS&latenciaMs=6000   → el canal tarda 6 s por envío (0 = normal)
//     POST /dlq/reprocesar                               → devuelve los mensajes de la DLQ a la cola
//     GET  /metricas/resiliencia                         → reintentos y circuito de la llamada a Auditoría
using Amazon.Runtime;
using Amazon.SQS;
using EnviosService.Envios;
using EnviosService.Mensajeria;
using EnviosService.Observabilidad;
using Notificaciones.Auditoria;
using Notificaciones.Comun.Mensajeria;
using Notificaciones.Comun.Observabilidad;
using Notificaciones.Comun.Resiliencia;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("System.Net.Http", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();
var config = builder.Configuration;

// Cliente de SQS apuntando a LocalStack. Con AWS real se quita ServiceURL y se usan credenciales reales.
builder.Services.AddSingleton<IAmazonSQS>(_ =>
    new AmazonSQSClient(
        new BasicAWSCredentials("test", "test"),
        new AmazonSQSConfig { ServiceURL = config["AWS:ServiceURL"], AuthenticationRegion = config["AWS:Region"] }));

// R5 · La llamada a Auditoría también lleva reintento con backoff y circuit breaker.
builder.Services.AddSingleton<EventosResiliencia>();
builder.Services.AddGrpcClient<AuditoriaService.AuditoriaServiceClient>(o =>
        o.Address = new Uri(config["GrpcServicios:Auditoria"]!))
    .ConResiliencia("auditoria");

// Tarea 3 · trazas a Jaeger y métricas (las 5 del Checkpoint 2 y los 2 SLO) a CloudWatch.
builder.Services.AgregarTelemetria(config, "envios");
builder.Services.AgregarMetricasCloudWatch(config);
builder.Services.AddSingleton<MetricasEnvios>();

builder.Services.AddSingleton<SimuladorCanales>();
builder.Services.AddSingleton<ControlDuplicados>();
builder.Services.AddSingleton<ReprocesadorDlq>();
builder.Services.AddHostedService<ConsumidorEnvios>();

var app = builder.Build();
app.Services.GetRequiredService<MetricasEnvios>();   // declara los contadores y las métricas derivadas desde el arranque

app.MapGet("/health", () => Results.Ok(new { estado = "ok", servicio = "EnviosService" }));

app.MapGet("/envios", (SimuladorCanales c) => Results.Ok(c.Enviados));

app.MapGet("/colas", async (ReprocesadorDlq dlq, CancellationToken ct) => Results.Ok(await dlq.ContarAsync(ct)));

app.MapGet("/simulacion", (SimuladorCanales c) => Results.Ok(c.Configuracion));

app.MapPost("/simulacion/canal", (string canal, bool? caido, double? tasaFallo, int? latenciaMs, SimuladorCanales c, ILogger<Program> log) =>
{
    var nombre = Canales.Normalizar(canal);
    var cfg = nombre is null ? null : c.Canal(nombre);
    if (cfg is null)
        return Results.BadRequest(new { error = $"Canal desconocido. Use {string.Join(" o ", Canales.Todos)}." });
    if (tasaFallo is < 0 or > 1)
        return Results.BadRequest(new { error = "tasaFallo va de 0 a 1." });

    if (caido is not null) cfg.Caido = caido.Value;
    if (tasaFallo is not null) cfg.TasaFallo = tasaFallo.Value;
    if (latenciaMs is not null) cfg.LatenciaExtraMs = Math.Clamp(latenciaMs.Value, 0, 60000);
    log.LogWarning("Simulación: {Canal} {Estado}, {Tasa:P0} de fallos, +{Lento} ms por envío",
        nombre, cfg.Caido ? "CAÍDO" : "funcionando", cfg.TasaFallo, cfg.LatenciaExtraMs);
    return Results.Ok(new { canal = nombre, cfg.Caido, cfg.TasaFallo, cfg.LatenciaExtraMs });
});

app.MapPost("/dlq/reprocesar", async (ReprocesadorDlq dlq, CancellationToken ct) =>
    Results.Ok(new { devueltos = await dlq.ReprocesarAsync(ct) }));

app.MapGet("/metricas/resiliencia", (EventosResiliencia e) => Results.Ok(e.Resumen()));

Log.Information("EnviosService escuchando en http://localhost:5003");
app.Run();
