using System.Net;
using System.Security.Claims;
using Hr.Shared;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureApi();
builder.ConfigureDatabase<LeaveDb>("Leave");
builder.Services.AddHttpClient("employees", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["HR_EMPLOYEES_URL"] ?? "http://localhost:5302");
    client.Timeout = TimeSpan.FromSeconds(4);
});

if (BrokerSettings.From(builder.Configuration) is { } broker)
{
    builder.Services.AddSingleton(broker);
    builder.Services.AddHostedService<OutboxPublisher>();
}

var app = builder.Build();
app.UseApi();
await app.InitializeAsync<LeaveDb>(async db =>
{
    if (db.Database.IsNpgsql())
        await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Requests" ADD COLUMN IF NOT EXISTS "DecidedByName" TEXT""");
    else if (await db.Database.SqlQueryRaw<int>("""
        SELECT COUNT(*) AS "Value" FROM pragma_table_info('Requests') WHERE name = 'DecidedByName'
        """).SingleAsync() == 0)
        await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Requests" ADD COLUMN "DecidedByName" TEXT""");

    if (string.IsNullOrWhiteSpace(app.Configuration["HR_DEMO_PASSWORD"]) || await db.Balances.AnyAsync())
        return;
    db.Balances.AddRange(new LeaveBalance(1, 28));
    await db.SaveChangesAsync();
});

var leave = app.MapGroup("/api/leave").RequireAuthorization();
leave.MapGet("/balance", async (ClaimsPrincipal user, LeaveDb db) =>
{
    var balance = await db.Balances.FindAsync(user.EmployeeId());
    return balance is null ? Results.NotFound() : Results.Ok(new BalanceResponse(balance.RemainingDays));
}).RequireAuthorization(policy => policy.RequireRole(Hosting.Employee)).Produces<BalanceResponse>().ProducesProblem(404);

leave.MapGet("/requests", async (ClaimsPrincipal user, LeaveDb db) =>
{
    var employeeId = user.EmployeeId();
    var requests = db.Requests.AsNoTracking();
    if (user.IsInRole(Hosting.Manager))
        requests = requests.Where(request => request.ManagerId == employeeId);
    else if (!user.IsInRole(Hosting.Hr))
        requests = requests.Where(request => request.EmployeeId == employeeId);
    return await requests.OrderByDescending(request => request.CreatedAt).ToListAsync();
});

leave.MapPost("/requests", async (NewRequest input, HttpContext context, IHttpClientFactory clients, LeaveDb db) =>
{
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var days = input.End.DayNumber - input.Start.DayNumber + 1;
    if (input.Start < today || days is < 1 or > 366)
        return Results.ValidationProblem(new Dictionary<string, string[]>
        {
            ["dates"] = ["Укажите период от 1 до 366 календарных дней, начиная с сегодняшней даты или позже."]
        });

    var employeeId = context.User.EmployeeId();
    EmployeeProfile? profile;
    using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/employees/{employeeId}");
    request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
    try
    {
        using var response = await clients.CreateClient("employees").SendAsync(request, context.RequestAborted);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return Results.Problem(statusCode: 409, detail: "Карточка сотрудника отсутствует.");
        if (!response.IsSuccessStatusCode)
            return EmployeeServiceUnavailable();
        profile = await response.Content.ReadFromJsonAsync<EmployeeProfile>(cancellationToken: context.RequestAborted);
    }
    catch (HttpRequestException)
    {
        return EmployeeServiceUnavailable();
    }
    catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
    {
        return EmployeeServiceUnavailable();
    }

    if (profile?.ManagerId is not int managerId)
        return Results.Problem(statusCode: 409, detail: "У сотрудника отсутствует руководитель.");

    var balance = await db.Balances.FindAsync(employeeId);
    if (balance is null || days > balance.RemainingDays)
        return Results.Problem(statusCode: 409, detail: "Недостаточно дней отпуска.");

    var overlaps = await db.Requests.AnyAsync(existing => existing.EmployeeId == employeeId
        && existing.Status != LeaveStatus.Rejected && existing.Status != LeaveStatus.Cancelled && existing.Start <= input.End && existing.End >= input.Start);
    if (overlaps)
        return Results.Problem(statusCode: 409, detail: "Период пересекается с действующей заявкой.");

    var entry = new LeaveRequest
    {
        Id = Guid.NewGuid(),
        EmployeeId = employeeId,
        ManagerId = managerId,
        Start = input.Start,
        End = input.End,
        Days = days,
        CreatedAt = DateTime.UtcNow
    };
    // Updating the balance version serializes submissions and decisions for each employee.
    balance.Version = Guid.NewGuid();
    db.Requests.Add(entry);
    if (!await SaveAsync(db))
        return ConcurrentChange();
    return Results.Created($"/api/leave/requests/{entry.Id}", entry);
}).RequireAuthorization(policy => policy.RequireRole(Hosting.Employee))
    .Produces<LeaveRequest>(201).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(503);

leave.MapGet("/requests/{id:guid}", async (Guid id, ClaimsPrincipal user, LeaveDb db) =>
{
    var entry = await db.Requests.FindAsync(id);
    if (entry is null)
        return Results.NotFound();
    if (entry.EmployeeId != user.EmployeeId() && entry.ManagerId != user.EmployeeId() && !user.IsInRole(Hosting.Hr))
        return Results.Forbid();
    return Results.Ok(entry);
}).Produces<LeaveRequest>().ProducesProblem(403).ProducesProblem(404);

leave.MapPost("/requests/{id:guid}/decision", async (Guid id, Decision input, HttpContext context,
    IHttpClientFactory clients, LeaveDb db) =>
{
    var entry = await db.Requests.FindAsync(id);
    if (entry is null)
        return Results.NotFound();
    if (entry.ManagerId != context.User.EmployeeId())
        return Results.Forbid();
    if (entry.Status != LeaveStatus.Pending)
        return Results.Problem(statusCode: 409, detail: "По заявке уже принято решение.");

    var balance = await db.Balances.FindAsync(entry.EmployeeId);
    if (balance is null || (input.Approved && entry.Days > balance.RemainingDays))
        return Results.Problem(statusCode: 409, detail: "Недостаточно дней отпуска.");

    using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/employees/{entry.ManagerId}");
    request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
    EmployeeProfile? manager;
    try
    {
        using var response = await clients.CreateClient("employees").SendAsync(request, context.RequestAborted);
        if (!response.IsSuccessStatusCode)
            return EmployeeServiceUnavailable();
        manager = await response.Content.ReadFromJsonAsync<EmployeeProfile>(cancellationToken: context.RequestAborted);
    }
    catch (HttpRequestException)
    {
        return EmployeeServiceUnavailable();
    }
    catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
    {
        return EmployeeServiceUnavailable();
    }
    if (string.IsNullOrWhiteSpace(manager?.Name))
        return EmployeeServiceUnavailable();

    if (input.Approved)
        balance.RemainingDays -= entry.Days;
    balance.Version = Guid.NewGuid();
    entry.Status = input.Approved ? LeaveStatus.Approved : LeaveStatus.Rejected;
    var decidedAt = DateTime.UtcNow;
    entry.DecidedAt = decidedAt;
    entry.DecidedByName = manager.Name;
    db.Outbox.Add(OutboxMessage.From(new DecisionEvent(Guid.NewGuid(), entry.Id, entry.EmployeeId, input.Approved, decidedAt)));
    if (!await SaveAsync(db))
        return ConcurrentChange();
    return Results.Ok(entry);
}).RequireAuthorization(policy => policy.RequireRole(Hosting.Manager))
    .Produces<LeaveRequest>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);

leave.MapPost("/requests/{id:guid}/cancel", async (Guid id, ClaimsPrincipal user, LeaveDb db) =>
{
    var entry = await db.Requests.FindAsync(id);
    if (entry == null) return Results.NotFound();
    if (entry.EmployeeId != user.EmployeeId()) return Results.Forbid();
    if (entry.Status is not (LeaveStatus.Pending or LeaveStatus.Approved) ||
        entry.Start <= DateOnly.FromDateTime(DateTime.UtcNow))
        return Results.Problem(statusCode: 409, detail: "Отменить можно только предстоящий отпуск.");
    var balance = await db.Balances.FindAsync(entry.EmployeeId);
    if (balance == null) return Results.NotFound();
    if (entry.Status == LeaveStatus.Approved) balance.RemainingDays += entry.Days;
    balance.Version = Guid.NewGuid();
    entry.Status = LeaveStatus.Cancelled;
    if (!await SaveAsync(db)) return ConcurrentChange();
    return Results.Ok(entry);
}).RequireAuthorization(policy => policy.RequireRole(Hosting.Employee))
  .WithSummary("Отменить предстоящий отпуск и вернуть списанные дни")
  .Produces<LeaveRequest>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(409);

var admin = app.MapGroup("/api/admin/balances").RequireAuthorization(policy => policy.RequireRole(Hosting.Hr));
admin.MapGet("/", async (LeaveDb db) => await db.Balances.AsNoTracking().ToListAsync())
    .WithSummary("Посмотреть остатки отпусков");
admin.MapPost("/{id:int}", async (int id, BalanceInput input, LeaveDb db) =>
{
    if (id <= 0 || input.Days is < 0 or > 366)
        return Results.Problem(statusCode: 400, detail: "Допустимый остаток от 0 до 366 дней.");
    var balance = await db.Balances.FindAsync(id);
    if (balance == null)
    {
        if (input.Version != null) return ConcurrentChange();
        db.Balances.Add(new LeaveBalance(id, input.Days));
    }
    else
    {
        if (balance.Version != input.Version) return ConcurrentChange();
        balance.RemainingDays = input.Days;
        balance.Version = Guid.NewGuid();
    }
    if (!await SaveAsync(db)) return ConcurrentChange();
    return Results.NoContent();
}).WithSummary("Установить остаток с проверкой версии").Produces(204).ProducesProblem(409);

await app.RunAsync();



static IResult EmployeeServiceUnavailable() =>
    Results.Problem(statusCode: 503, detail: "Сервис сотрудников временно недоступен.");

static IResult ConcurrentChange() =>
    Results.Problem(statusCode: 409, detail: "Данные были изменены параллельно. Повторите запрос.");

static async Task<bool> SaveAsync(LeaveDb db)
{
    try
    {
        await db.SaveChangesAsync();
        return true;
    }
    catch (DbUpdateConcurrencyException)
    {
        return false;
    }
}

record BalanceInput([property: System.Text.Json.Serialization.JsonRequired] int Days, Guid? Version);
record BalanceResponse(int RemainingDays);
record NewRequest(DateOnly Start, DateOnly End);
record Decision([property: System.Text.Json.Serialization.JsonRequired] bool Approved);

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<LeaveStatus>))]
enum LeaveStatus { Pending, Approved, Rejected, Cancelled }

sealed class LeaveRequest
{
    public Guid Id { get; set; }
    public int EmployeeId { get; set; }
    public int ManagerId { get; set; }
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
    public int Days { get; set; }
    public LeaveStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecidedByName { get; set; }
}
sealed class LeaveBalance(int employeeId, int remainingDays)
{
    public int EmployeeId { get; set; } = employeeId;
    public int RemainingDays { get; set; } = remainingDays;
    public Guid Version { get; set; } = Guid.NewGuid();
}
sealed class LeaveDb(DbContextOptions<LeaveDb> options) : DbContext(options)
{
    public DbSet<LeaveRequest> Requests => Set<LeaveRequest>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<LeaveBalance> Balances => Set<LeaveBalance>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<LeaveBalance>().HasKey(balance => balance.EmployeeId);
        builder.Entity<LeaveBalance>().Property(balance => balance.Version).IsConcurrencyToken();
        builder.Entity<LeaveRequest>().HasIndex(request => new { request.EmployeeId, request.Start, request.End });
        builder.Entity<LeaveRequest>().HasIndex(request => request.ManagerId);
        builder.Entity<LeaveRequest>().Property(request => request.Status).IsConcurrencyToken();
        builder.Entity<OutboxMessage>().HasIndex(message => new { message.PublishedAt, message.CreatedAt });
    }
}
