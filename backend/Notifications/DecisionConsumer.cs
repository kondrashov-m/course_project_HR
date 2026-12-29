using System.Text.Json;
using Hr.Shared;
using Microsoft.EntityFrameworkCore;

sealed class DecisionConsumer(IServiceScopeFactory scopes, BrokerSettings broker, ILogger<DecisionConsumer> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not consume leave decisions. Reconnecting.");
            }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var connection = await broker.ConnectAsync(deadline.Token);
        await connection.WriteAsync("SUBSCRIBE", new()
        {
            ["id"] = "leave-decisions",
            ["destination"] = BrokerSettings.Queue,
            ["ack"] = "client-individual",
            ["prefetch-count"] = "1"
        }, [], deadline.Token);

        while (!stoppingToken.IsCancellationRequested)
        {
            var frame = await connection.ReadAsync(stoppingToken);
            if (frame.Command != "MESSAGE" || !frame.Headers.TryGetValue("ack", out var ackId))
                throw new IOException("Expected a RabbitMQ message with an acknowledgment ID.");

            var decision = ReadDecision(frame.Body);
            if (decision is null)
            {
                logger.LogWarning("Discarded invalid leave decision event");
                await connection.WriteAsync("NACK", new() { ["id"] = ackId, ["requeue"] = "false" }, [], stoppingToken);
                continue;
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NotificationDb>();
            var message = decision.Approved ? "Отпуск согласован." : "Отпуск отклонён.";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Notifications" ("Id", "RequestId", "EmployeeId", "Message", "DecidedAt")
                VALUES ({decision.Id}, {decision.RequestId}, {decision.EmployeeId}, {message}, {decision.DecidedAt})
                ON CONFLICT ("Id") DO NOTHING
                """, stoppingToken);
            await connection.WriteAsync("ACK", new() { ["id"] = ackId }, [], stoppingToken);
            logger.LogInformation("Processed leave decision {EventId}", decision.Id);
        }
    }

    private static DecisionEvent? ReadDecision(byte[] body)
    {
        try
        {
            var value = JsonSerializer.Deserialize<DecisionEvent>(body);
            return value is { EmployeeId: > 0 } && value.Id != Guid.Empty && value.RequestId != Guid.Empty
                && value.DecidedAt.Kind == DateTimeKind.Utc ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
