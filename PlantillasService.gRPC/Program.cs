// PlantillasService.gRPC · puerto 7005 (HTTP/2) · sin base de datos: el catálogo está en MotorPlantillas.
//   El gateway le pide el texto de cada notificación antes de encolarla (Protos/plantillas.proto).
using PlantillasService.gRPC.Plantillas;
using Notificaciones.Comun.Observabilidad;
using PlantillasService.gRPC.Services;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddSingleton(new MotorPlantillas());
// Tarea 3: cada llamada gRPC que recibe este servicio es un span en Jaeger.
builder.Services.AgregarTelemetria(builder.Configuration, "plantillas");

builder.Services.AddGrpc(o => o.EnableDetailedErrors = true);
builder.Services.AddGrpcReflection();
builder.Services.AddGrpcHealthChecks(o => o.UseHealthChecksCache = false)
    .AddCheck("proceso", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());

var app = builder.Build();

app.MapGrpcService<PlantillasGrpcService>();
app.MapGrpcReflectionService();
app.MapGrpcHealthChecksService();

Log.Information("PlantillasService.gRPC escuchando en el puerto 7005 (HTTP/2)");
app.Run();
