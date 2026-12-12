// AuditoriaService.gRPC · puerto 7006 (HTTP/2) · base AuditoriaDB en SQL Server.
//   Registra cada evento de cada notificación, responde su estado y calcula las métricas de R7
//   (Protos/auditoria.proto). Lo llaman el gateway (EN_COLA, consultas, métricas) y el consumidor (envíos).
using AuditoriaService.gRPC.Data;
using Notificaciones.Comun.Observabilidad;
using AuditoriaService.gRPC.Services;
using Microsoft.EntityFrameworkCore;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddDbContext<AuditoriaDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("SqlServer"), sql => sql.EnableRetryOnFailure(3)));

// Tarea 3: cada llamada gRPC que recibe este servicio es un span en Jaeger.
builder.Services.AgregarTelemetria(builder.Configuration, "auditoria");

builder.Services.AddGrpc(o => o.EnableDetailedErrors = true);
builder.Services.AddGrpcReflection();
builder.Services.AddGrpcHealthChecks(o => o.UseHealthChecksCache = false)
    .AddCheck("proceso", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());

var app = builder.Build();

// Crea AuditoriaDB y sus tablas la primera vez. SQL Server puede tardar en aceptar conexiones: se reintenta.
for (int intento = 1; ; intento++)
{
    try
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AuditoriaDbContext>().Database.EnsureCreatedAsync();
        break;
    }
    catch (Exception ex) when (intento < 20)
    {
        Log.Warning("AuditoriaDB todavía no está lista ({Error}); reintento en 3 s.", ex.Message);
        await Task.Delay(3000);
    }
}

app.MapGrpcService<AuditoriaGrpcService>();
app.MapGrpcReflectionService();
app.MapGrpcHealthChecksService();

Log.Information("AuditoriaService.gRPC escuchando en el puerto 7006 (HTTP/2)");
app.Run();
