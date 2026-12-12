// UserService.gRPC · puerto 7002 (HTTP/2) · base UserDB (la misma de UserService REST)
using Microsoft.EntityFrameworkCore;
using Notificaciones.Comun.Observabilidad;
using Serilog;
using UserService.gRPC.Data;
using UserService.gRPC.Services;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

builder.Services.AddDbContext<UserDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("SqlServer")));

builder.Services.AddSingleton<UserEventNotifier>();

// Tarea 3: cada llamada gRPC que recibe este servicio es un span en Jaeger.
builder.Services.AgregarTelemetria(builder.Configuration, "usuarios");

builder.Services.AddGrpc(options => options.EnableDetailedErrors = true);
builder.Services.AddGrpcReflection();
// Clase 4: servicio de salud estándar de gRPC (grpc.health.v1). El gateway lo consulta en /health/ready.
builder.Services.AddGrpcHealthChecks(o => o.UseHealthChecksCache = false)   // responde en el momento, sin caché
    .AddCheck("proceso", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy());

var app = builder.Build();

app.MapGrpcService<UserGrpcService>();
app.MapGrpcReflectionService();
app.MapGrpcHealthChecksService();

Log.Information("UserService.gRPC escuchando en el puerto 7002 (HTTP/2)");
app.Run();
