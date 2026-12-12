// ApiGateway.BFF · puerto 5000 · Sistema de Notificaciones Inteligente.
//   Afuera: REST + JSON (Swagger en /swagger, tablero de métricas en /tablero.html).
//   Adentro: gRPC con Usuarios (7002), Plantillas (7005) y Auditoría (7006), y SQS (cola de envíos).
//   R1 JWT + Swagger · R2 clientes gRPC · R3 publica en SQS · R5 Polly en cada cliente gRPC · R7 métricas.
using System.Text;
using System.Threading.RateLimiting;
using Amazon.Runtime;
using Amazon.SQS;
using ApiGateway.BFF.Errores;
using ApiGateway.BFF.Mensajeria;
using ApiGateway.BFF.Metricas;
using ApiGateway.BFF.Optimizacion;
using ApiGateway.BFF.Salud;
using ApiGateway.BFF.Seguridad;
using ECommerceGRPC.Users;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Notificaciones.Auditoria;
using Notificaciones.Comun.Observabilidad;
using Notificaciones.Comun.Resiliencia;
using Notificaciones.Plantillas;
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

builder.Services.AddControllers();
builder.Services.AddHttpContextAccessor();
builder.Services.AddProblemDetails();
// Traduce los errores gRPC (NotFound, InvalidArgument, Unavailable, circuito abierto…) a códigos HTTP claros.
builder.Services.AddExceptionHandler<RpcExceptionHandler>();

// ── Métricas (R7) y propagación de identidad ──────────────────────────────
builder.Services.AddSingleton<MetricasProtocolo>();
builder.Services.AddSingleton<MetricasNotificaciones>();
builder.Services.AddSingleton<MetricasGrpcInterceptor>();
builder.Services.AddSingleton<PropagarIdentidadInterceptor>();
builder.Services.AddSingleton<EventosResiliencia>();

// ── R2 + R5 · Clientes gRPC, cada uno con reintento, circuit breaker y timeout propios ──
builder.Services.AddGrpcClient<UserService.UserServiceClient>(o => o.Address = new Uri(config["GrpcServicios:Usuarios"]!))
    .AddInterceptor<PropagarIdentidadInterceptor>()
    .AddInterceptor<MetricasGrpcInterceptor>()
    .ConResiliencia("usuarios");

builder.Services.AddGrpcClient<PlantillasService.PlantillasServiceClient>(o => o.Address = new Uri(config["GrpcServicios:Plantillas"]!))
    .AddInterceptor<PropagarIdentidadInterceptor>()
    .AddInterceptor<MetricasGrpcInterceptor>()
    .ConResiliencia("plantillas");

builder.Services.AddGrpcClient<AuditoriaService.AuditoriaServiceClient>(o => o.Address = new Uri(config["GrpcServicios:Auditoria"]!))
    .AddInterceptor<PropagarIdentidadInterceptor>()
    .AddInterceptor<MetricasGrpcInterceptor>()
    .ConResiliencia("auditoria");

// ── R3 · SQS (LocalStack). Con AWS real se quita ServiceURL y se usan credenciales reales ──
builder.Services.AddSingleton<IAmazonSQS>(_ =>
    new AmazonSQSClient(
        new BasicAWSCredentials("test", "test"),
        new AmazonSQSConfig { ServiceURL = config["AWS:ServiceURL"], AuthenticationRegion = config["AWS:Region"] }));
builder.Services.AddSingleton<PublicadorEnvios>();

// ── Tarea 3 · Observabilidad: trazas a Jaeger (OTLP) y métricas propias a CloudWatch (LocalStack) ──
builder.Services.AgregarTelemetria(config, "gateway");
builder.Services.AgregarMetricasCloudWatch(config);

// Tarea 3 · optimización medida: caché corta de destinatarios (ver Optimizacion/CacheDestinatarios.cs).
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<CacheDestinatarios>();

// ── R1 · JWT propio: el gateway emite el token y lo valida ────────────────
builder.Services.AddSingleton<TokenService>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;            // deja los nombres cortos: sub, email, role
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = config["Jwt:Emisor"],
            ValidateAudience = true,
            ValidAudience = config["Jwt:Audiencia"],
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config["Jwt:Clave"]!)),
            NameClaimType = "email",
            RoleClaimType = "role",
        };
    });
builder.Services.AddAuthorization();

// ── Rate limiting ─────────────────────────────────────────────────────────
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (ctx, ct) =>
    {
        if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var espera))
            ctx.HttpContext.Response.Headers.RetryAfter = ((int)espera.TotalSeconds).ToString();
        await ctx.HttpContext.Response.WriteAsJsonAsync(new { error = "Demasiadas solicitudes. Espere y vuelva a intentar." }, ct);
    };

    // Notificaciones: 300 cada 10 s por usuario del token. R3 pide aceptar 100 seguidas.
    o.AddPolicy("notificaciones", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.Identity?.Name ?? "anonimo",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromSeconds(10) }));

    // Consultas (estado de una notificación, plantillas): 120 por minuto por usuario.
    o.AddPolicy("consultas", http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.Identity?.Name ?? "anonimo",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));

    // Inicio de sesión: 10 intentos por minuto por IP (frena a quien adivina claves).
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "sin-ip",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

// ── Swagger ───────────────────────────────────────────────────────────────
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Sistema de Notificaciones Inteligente · ApiGateway.BFF",
        Version = "v1",
        Description = "REST público. Por dentro: gRPC con Usuarios, Plantillas y Auditoría, y una cola SQS de envíos con DLQ.",
    });
    c.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "ApiGateway.BFF.xml"));
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Pegue solo el token (sin la palabra Bearer).",
    });
    c.AddSecurityRequirement(doc => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", doc)] = [],
    });
});

// ── Health checks: liveness (/health/live) y readiness (/health/ready) ────
var salud = builder.Services.AddHealthChecks();
salud.AddCheck("usuarios", new SaludServicioGrpc(config["GrpcServicios:Usuarios"]!), tags: ["ready"]);
salud.AddCheck("plantillas", new SaludServicioGrpc(config["GrpcServicios:Plantillas"]!), tags: ["ready"]);
salud.AddCheck("auditoria", new SaludServicioGrpc(config["GrpcServicios:Auditoria"]!), tags: ["ready"]);

var app = builder.Build();

// Los contadores declarados se publican también cuando valen 0 (un hueco en la gráfica no es un cero).
app.Services.GetRequiredService<MetricasCloudWatch>().Declarar("NotificacionesAceptadas", "NotificacionesRechazadas");

app.UseMiddleware<MetricasNotificacionesMiddleware>();   // R7: afuera de todo, ve el código final de cada POST
app.UseExceptionHandler();
app.UseMiddleware<MetricasRestMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();                                     // wwwroot/tablero.html
app.UseSwagger();
app.UseSwaggerUI();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { estado = "ok", servicio = "ApiGateway.BFF" })).ExcludeFromDescription();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = RespuestaSalud.Escribir });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready"), ResponseWriter = RespuestaSalud.Escribir });

Log.Information("ApiGateway.BFF escuchando en http://localhost:5000 · Swagger en /swagger · tablero en /tablero.html");
app.Run();
