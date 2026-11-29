using AuditoriaService.gRPC.Dominio;
using Microsoft.EntityFrameworkCore;

namespace AuditoriaService.gRPC.Data;

/// <summary>El estado actual de cada notificación (una fila por notificación).</summary>
public class Notificacion
{
    public string Id { get; set; } = "";
    public Estado Estado { get; set; }
    public int UsuarioId { get; set; }
    public string Canal { get; set; } = "";
    public string Tipo { get; set; } = "";
    public string Destino { get; set; } = "";
    public int Intentos { get; set; }
    public int Duplicados { get; set; }
    public DateTime CreadaEl { get; set; }
    public DateTime? EnviadaEl { get; set; }
    public double? LatenciaMs { get; set; }
    public DateTime ActualizadaEl { get; set; }
    public byte[] Version { get; set; } = [];         // rowversion: dos escrituras a la vez no se pisan
}

/// <summary>El historial: un evento por cada cosa que le pasó a una notificación.</summary>
public class EventoAuditoria
{
    public long Id { get; set; }
    public string NotificacionId { get; set; } = "";
    public Estado Estado { get; set; }
    public string Canal { get; set; } = "";
    public string Tipo { get; set; } = "";
    public int Intento { get; set; }
    public string Detalle { get; set; } = "";
    public DateTime Fecha { get; set; }
}

public class AuditoriaDbContext(DbContextOptions<AuditoriaDbContext> options) : DbContext(options)
{
    public DbSet<Notificacion> Notificaciones => Set<Notificacion>();
    public DbSet<EventoAuditoria> Eventos => Set<EventoAuditoria>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Notificacion>(e =>
        {
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasMaxLength(64);
            e.Property(n => n.Canal).HasMaxLength(10);
            e.Property(n => n.Tipo).HasMaxLength(50);
            e.Property(n => n.Destino).HasMaxLength(120);
            e.Property(n => n.Version).IsRowVersion();
            e.HasIndex(n => n.CreadaEl);
        });

        b.Entity<EventoAuditoria>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.NotificacionId).HasMaxLength(64);
            e.Property(x => x.Canal).HasMaxLength(10);
            e.Property(x => x.Tipo).HasMaxLength(50);
            e.Property(x => x.Detalle).HasMaxLength(500);
            // Idempotencia de la auditoría: el mismo evento (id, estado, intento) se guarda una sola vez.
            // Los DUPLICADA no entran en la regla: cada copia repetida que llega se cuenta.
            e.HasIndex(x => new { x.NotificacionId, x.Estado, x.Intento }).IsUnique().HasFilter("[Estado] <> 5");
            e.HasIndex(x => x.Fecha);
        });
    }
}
