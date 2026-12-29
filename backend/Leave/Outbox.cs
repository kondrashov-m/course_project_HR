using System.Text.Json;
using Hr.Shared;
using Microsoft.EntityFrameworkCore;

sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }

    public static OutboxMessage From(DecisionEvent decision) => new()
    {
        Id = decision.Id,
        CreatedAt = decision.DecidedAt,
        Body = JsonSerializer.Serialize(decision)
    };
}

sealed class OutboxPublisher(IServiceScopeFactory scopes, BrokerSettings broker, ILogger<OutboxPublisher> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PublishAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not publish leave decisions. Retrying.");
            }

            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task PublishAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LeaveDb>();
        var pending = await db.Outbox.Where(message => message.PublishedAt == null)
            .OrderBy(message => message.CreatedAt).Take(20).ToListAsync(stoppingToken);
        if (pending.Count == 0)
            return;

        using var connectionTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        connectionTimeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var connection = await broker.ConnectAsync(connectionTimeout.Token);

        foreach (var message in pending)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            var receipt = message.Id.ToString();
            await connection.WriteAsync("SEND", new()
            {
                ["destination"] = BrokerSettings.Queue,
                ["persistent"] = "true",
                ["receipt"] = receipt,
                ["content-type"] = "application/json"
            }, System.Text.Encoding.UTF8.GetBytes(message.Body), deadline.Token);
            var frame = await connection.ReadAsync(deadline.Token);
            if (frame.Command != "RECEIPT" || frame.Headers.GetValueOrDefault("receipt-id") != receipt)
                throw new IOException("RabbitMQ did not confirm publication.");

            message.PublishedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(stoppingToken);
            logger.LogInformation("Published leave decision {EventId}", message.Id);
        }
    }
}
