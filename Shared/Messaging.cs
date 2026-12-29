using Microsoft.Extensions.Configuration;

namespace Hr.Shared;

public sealed record DecisionEvent(Guid Id, Guid RequestId, int EmployeeId, bool Approved, DateTime DecidedAt);

public sealed record BrokerSettings(string Host, int Port, string User, string Password)
{
    public const string Queue = "/queue/hr.leave.decisions";

    public static BrokerSettings? From(IConfiguration configuration)
    {
        var host = configuration["HR_BROKER_HOST"];
        if (string.IsNullOrWhiteSpace(host))
            return null;

        return new BrokerSettings(host, configuration.GetValue("HR_BROKER_PORT", 61613),
            configuration["HR_BROKER_USER"] ?? throw new InvalidOperationException("Set HR_BROKER_USER."),
            configuration["HR_BROKER_PASSWORD"] ?? throw new InvalidOperationException("Set HR_BROKER_PASSWORD."));
    }

    public Task<Stomp> ConnectAsync(CancellationToken token) => Stomp.ConnectAsync(Host, Port, User, Password, token);
}
