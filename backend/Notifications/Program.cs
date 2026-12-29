using System.Security.Claims;
using Hr.Shared;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureApi();
builder.ConfigureDatabase<NotificationDb>("Notifications");
if (BrokerSettings.From(builder.Configuration) is { } broker)
{
    builder.Services.AddSingleton(broker);
    builder.Services.AddHostedService<DecisionConsumer>();
}

var app = builder.Build();
app.UseApi();
await app.InitializeAsync<NotificationDb>(_ => Task.CompletedTask);

app.MapGet("/api/notifications", async (ClaimsPrincipal user, NotificationDb db) =>
{
    var employeeId = user.EmployeeId();
    return await db.Notifications.AsNoTracking().Where(item => item.EmployeeId == employeeId)
        .OrderByDescending(item => item.DecidedAt).ToListAsync();
}).RequireAuthorization();

await app.RunAsync();

sealed record Notification(Guid Id, Guid RequestId, int EmployeeId, string Message, DateTime DecidedAt);
sealed class NotificationDb(DbContextOptions<NotificationDb> options) : DbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();
}
