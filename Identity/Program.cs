using System.Security.Claims;
using Hr.Shared;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureApi();
builder.Services.Configure<BearerTokenOptions>(Hosting.Bearer, options =>
    options.BearerTokenExpiration = TimeSpan.FromMinutes(30));
builder.ConfigureDatabase<IdentityDb>("Identity");
builder.AddRoleChecks();
builder.Services.AddSingleton<PasswordHasher<Account>>();

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseApi();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var db = context.RequestServices.GetRequiredService<IdentityDb>();
        var access = await db.Access.FindAsync(context.User.EmployeeId());
        if (access?.Blocked == true)
        {
            await BlockedAccount().ExecuteAsync(context);
            return;
        }

        if (!await db.Accounts.AnyAsync(item => item.Id == context.User.EmployeeId()) ||
            (access != null && access.Stamp != context.User.FindFirstValue("stamp")))
        {
            context.Response.StatusCode = 401;
            return;
        }
    }
    await next();
});
app.MapAdministration();
app.MapGet("/api/auth/me", (ClaimsPrincipal user) => new
{
    id = user.EmployeeId(),
    role = user.FindFirstValue(ClaimTypes.Role)
}).RequireAuthorization();
await app.InitializeAsync<IdentityDb>(async db =>
{
    if (db.Database.IsNpgsql())
    {
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "Accounts"
                ADD COLUMN IF NOT EXISTS "CreatedByLogin" TEXT,
                ADD COLUMN IF NOT EXISTS "CreatedAt" TIMESTAMP WITH TIME ZONE
            """);
    }
    else
    {
        var columns = await db.Database.SqlQueryRaw<string>("""
            SELECT name AS "Value" FROM pragma_table_info('Accounts')
            """).ToListAsync();
        if (!columns.Contains("CreatedByLogin"))
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Accounts" ADD COLUMN "CreatedByLogin" TEXT""");
        if (!columns.Contains("CreatedAt"))
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Accounts" ADD COLUMN "CreatedAt" TEXT""");
    }

    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "Access" (
            "Id" INTEGER PRIMARY KEY REFERENCES "Accounts" ("Id"),
            "Blocked" BOOLEAN NOT NULL,
            "Stamp" TEXT NOT NULL
        )
        """);
    var password = app.Configuration["HR_DEMO_PASSWORD"];
    if (string.IsNullOrWhiteSpace(password) || await db.Accounts.AnyAsync())
        return;

    var hasher = app.Services.GetRequiredService<PasswordHasher<Account>>();
    Account[] accounts =
    [
        new() { Id = 1, Login = "employee", Role = Hosting.Employee },
        new() { Id = 2, Login = "manager", Role = Hosting.Manager },
        new() { Id = Administration.BaseAdminId, Login = "hr", Role = Hosting.Hr }
    ];
    var createdAt = DateTimeOffset.UtcNow;
    foreach (var account in accounts)
    {
        account.PasswordHash = hasher.HashPassword(account, password);
        account.CreatedAt = createdAt;
    }

    db.Accounts.AddRange(accounts);
    await db.SaveChangesAsync();
});

app.MapPost("/api/auth/login", async (LoginRequest request, IdentityDb db, PasswordHasher<Account> hasher) =>
{
    if (string.IsNullOrWhiteSpace(request.Login) || string.IsNullOrEmpty(request.Password))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Укажите логин и пароль."] });

    var login = request.Login.Trim().ToLowerInvariant();
    var account = await db.Accounts.SingleOrDefaultAsync(item => item.Login == login);
    if (account is null || hasher.VerifyHashedPassword(account, account.PasswordHash, request.Password)
        == PasswordVerificationResult.Failed)
        return Results.Unauthorized();

    var access = await db.Access.FindAsync(account.Id);
    if (access?.Blocked == true)
        return BlockedAccount();

    var identity = new ClaimsIdentity(
    [
        new(ClaimTypes.NameIdentifier, account.Id.ToString()),
        new(ClaimTypes.Name, account.Login),
        new("stamp", access?.Stamp ?? ""),
        new(ClaimTypes.Role, account.Role)
    ], Hosting.Bearer);
    return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: Hosting.Bearer);
}).Produces<Microsoft.AspNetCore.Authentication.BearerToken.AccessTokenResponse>().ProducesProblem(401).ProducesValidationProblem();

await app.RunAsync();

static IResult BlockedAccount() => Results.Problem(
    statusCode: StatusCodes.Status401Unauthorized,
    detail: "Ваш аккаунт заблокирован. Просьба обратиться к HR!",
    extensions: new Dictionary<string, object?> { ["code"] = "account_blocked" });

record LoginRequest(string Login, string Password);
sealed class Account
{
    public int Id { get; set; }
    public string Login { get; set; } = "";
    public string Role { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? CreatedByLogin { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
}
sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options)
{
    public DbSet<AccountAccess> Access => Set<AccountAccess>();
    public DbSet<Account> Accounts => Set<Account>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Account>().HasIndex(account => account.Login).IsUnique();
        builder.Entity<AccountAccess>().Property(access => access.Stamp).IsConcurrencyToken();
    }
}
