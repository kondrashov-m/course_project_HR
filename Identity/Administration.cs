using System.Security.Claims;
using System.Text.RegularExpressions;
using Hr.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

sealed class AccountAccess
{
    public int Id { get; set; }
    public bool Blocked { get; set; }
    public string Stamp { get; set; } = Guid.NewGuid().ToString();
}

record NewAccount(string Login, string Password, string Role);
record AccessChange(bool? Blocked, string? Password, string? Login, string? Role);

static class Administration
{
    internal const int BaseAdminId = 3;

    public static void AddRoleChecks(this WebApplicationBuilder builder)
    {
        AddClient("employees", "HR_EMPLOYEES_URL", "http://localhost:5302");
        AddClient("leave", "HR_LEAVE_URL", "http://localhost:5303");

        void AddClient(string name, string setting, string fallback) =>
            builder.Services.AddHttpClient(name, client =>
            {
                client.BaseAddress = new Uri(builder.Configuration[setting] ?? fallback);
                client.Timeout = TimeSpan.FromSeconds(4);
            });
    }

    public static void MapAdministration(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/accounts")
            .RequireAuthorization(policy => policy.RequireRole(Hosting.Hr));

        group.MapPost("/{id:int}/delete", async (int id, ClaimsPrincipal user, IdentityDb db) =>
        {
            var account = await db.Accounts.FindAsync(id);
            if (account == null) return Results.NotFound();
            if (IsProtected(id, user)) return Results.Forbid();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Access.Where(item => item.Id == id).ExecuteDeleteAsync();
            db.Accounts.Remove(account);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Results.NoContent();
        }).WithSummary("Удалить учётную запись с сохранением кадровой истории").Produces(204).ProducesProblem(404);

        group.MapGet("/", async (IdentityDb db) =>
            await (from account in db.Accounts
                   join access in db.Access on account.Id equals access.Id into settings
                   from state in settings.DefaultIfEmpty()
                   orderby account.Id
                   select new AccountInfo(account.Id, account.Login, account.Role,
                       state != null && state.Blocked, account.CreatedByLogin, account.CreatedAt)).ToListAsync())
            .WithSummary("Получить список учётных записей");

        group.MapPost("/", async (NewAccount input, ClaimsPrincipal user, IdentityDb db, PasswordHasher<Account> hasher) =>
        {
            var login = input.Login?.Trim().ToLowerInvariant() ?? "";
            if (await db.Accounts.AnyAsync(item => item.Login == login))
                return DuplicateLogin();
            if (!Regex.IsMatch(login, @"^[a-z0-9._-]{3,40}$") || !ValidPassword(input.Password) ||
                !ValidRole(input.Role))
                return Results.Problem(statusCode: 400, detail: "Проверьте логин, роль и пароль (8–128 символов).");

            var account = new Account
            {
                Id = Random.Shared.Next(10000, int.MaxValue),
                Login = login,
                Role = input.Role,
                CreatedByLogin = user.FindFirstValue(ClaimTypes.Name),
                CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            };
            account.PasswordHash = hasher.HashPassword(account, input.Password);
            db.Accounts.Add(account);
            await using var transaction = await db.Database.BeginTransactionAsync();
            try
            {
                await db.SaveChangesAsync();
                db.Access.Add(new AccountAccess { Id = account.Id, Blocked = true });
                await db.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync();
                if (await db.Accounts.AnyAsync(item => item.Login == login))
                    return DuplicateLogin();
                return Results.Problem(statusCode: 409, detail: "Не удалось создать запись. Проверьте, свободен ли логин.");
            }
            return Results.Ok(new AccountInfo(account.Id, login, account.Role, true, account.CreatedByLogin, account.CreatedAt));
        }).WithSummary("Создать отключённую учётную запись").Produces<AccountInfo>().ProducesProblem(400).ProducesProblem(409);

        group.MapPost("/{id:int}", async (int id, AccessChange input, HttpContext context, IdentityDb db,
            PasswordHasher<Account> hasher, IHttpClientFactory clients) =>
        {
            var account = await db.Accounts.FindAsync(id);
            if (account == null) return Results.NotFound();
            if (IsProtected(id, context.User)) return Results.Forbid();
            if ((input.Password == null && input.Blocked == null && input.Login == null && input.Role == null) ||
                (input.Password != null && !ValidPassword(input.Password)) ||
                (input.Role != null && !ValidRole(input.Role)))
                return Results.Problem(statusCode: 400, detail: "Проверьте роль и другие параметры учётной записи.");

            if (account.Role == Hosting.Manager && input.Role is not null and not Hosting.Manager)
            {
                var conflict = await CheckManagerDependencies(id, context, clients, db);
                if (conflict != null) return conflict;
            }

            if (input.Login != null)
            {
                var login = input.Login.Trim().ToLowerInvariant();
                if (await db.Accounts.AnyAsync(item => item.Id != id && item.Login == login))
                    return DuplicateLogin();
                if (!Regex.IsMatch(login, @"^[a-z0-9._-]{3,40}$"))
                    return Results.Problem(statusCode: 400, detail: "Логин должен содержать от 3 до 40 латинских букв, цифр или знаков . _ -");
                account.Login = login;
            }
            var access = await db.Access.FindAsync(id);
            if (access == null)
            {
                access = new AccountAccess { Id = id };
                db.Access.Add(access);
            }
            if (input.Password != null)
                account.PasswordHash = hasher.HashPassword(account, input.Password);
            if (input.Role != null)
                account.Role = input.Role;
            if (input.Blocked.HasValue)
                access.Blocked = input.Blocked.Value;
            access.Stamp = Guid.NewGuid().ToString();
            try
            {
                await db.SaveChangesAsync();
                return Results.NoContent();
            }
            catch (DbUpdateException)
            {
                return Results.Problem(statusCode: 409, detail: "Обновите список и проверьте логин.");
            }
        }).WithSummary("Изменить роль или реквизиты учётной записи и завершить старые сеансы")
            .Produces(204).ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);
    }

    private static async Task<IResult?> CheckManagerDependencies(int id, HttpContext context,
        IHttpClientFactory clients, IdentityDb db)
    {
        try
        {
            var profiles = await ReadAsAdmin<EmployeeProfile[]>("employees", "/api/employees/");
            var reports = profiles.Where(profile => profile.ManagerId == id).Select(profile => profile.Id).ToArray();
            if (reports.Length > 0 && await db.Accounts.AnyAsync(item => reports.Contains(item.Id) && item.Role == Hosting.Employee))
                return Results.Problem(statusCode: 409, detail: "Сначала назначьте подчинённым другого руководителя.");

            var requests = await ReadAsAdmin<AssignedRequest[]>("leave", "/api/leave/requests");
            if (requests.Any(request => request.ManagerId == id && request.Status == "Pending"))
                return Results.Problem(statusCode: 409, detail: "Сначала обработайте ожидающие заявки этого руководителя.");

            return null;
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException ||
            error is OperationCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            return Results.Problem(statusCode: 503, detail: "Не удалось проверить подчинённых и заявки руководителя.");
        }

        async Task<T> ReadAsAdmin<T>(string client, string path) where T : class
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, path);
            message.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            using var response = await clients.CreateClient(client).SendAsync(message, context.RequestAborted);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken: context.RequestAborted)
                ?? throw new System.Text.Json.JsonException("Empty dependency response.");
        }
    }

    private sealed record AssignedRequest(int ManagerId, string Status);

    private static bool IsProtected(int id, ClaimsPrincipal user) => id == BaseAdminId || id == user.EmployeeId();

    private static bool ValidPassword(string? password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length is >= 8 and <= 128;

    private static bool ValidRole(string? role) => role is Hosting.Employee or Hosting.Manager or Hosting.Hr;

    private static IResult DuplicateLogin() => Results.Problem(statusCode: 409,
        detail: "Ошибка! Данный пользователь уже существует",
        extensions: new Dictionary<string, object?> { ["code"] = "duplicate_login" });
}
