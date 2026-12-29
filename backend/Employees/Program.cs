using System.Security.Claims;
using Hr.Shared;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.ConfigureApi();
builder.ConfigureDatabase<EmployeeDb>("Employees");

var app = builder.Build();
app.UseApi();
await app.InitializeAsync<EmployeeDb>(async db =>
{
    if (!string.IsNullOrWhiteSpace(app.Configuration["HR_DEMO_PASSWORD"]))
        await SeedDemoProfiles(db);

    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "Departments" (
            "Key" TEXT PRIMARY KEY,
            "Name" TEXT NOT NULL
        )
        """);
    if (db.Database.IsNpgsql())
    {
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "Departments"
                ADD COLUMN IF NOT EXISTS "CreatedByLogin" TEXT,
                ADD COLUMN IF NOT EXISTS "CreatedAt" TIMESTAMP WITH TIME ZONE
            """);
    }
    else
    {
        var columns = await db.Database.SqlQueryRaw<string>("""
            SELECT name AS "Value" FROM pragma_table_info('Departments')
            """).ToListAsync();
        if (!columns.Contains("CreatedByLogin"))
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Departments" ADD COLUMN "CreatedByLogin" TEXT""");
        if (!columns.Contains("CreatedAt"))
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Departments" ADD COLUMN "CreatedAt" TEXT""");
    }

    var existingDepartments = await db.Employees.Select(profile => profile.Department).Distinct().ToListAsync();
    foreach (var name in existingDepartments.Order(StringComparer.Ordinal))
    {
        if (!string.IsNullOrWhiteSpace(name))
            await InsertDepartment(db, name.Trim());
    }
    var departmentNames = await db.Departments.ToDictionaryAsync(department => department.Key, department => department.Name);
    foreach (var name in existingDepartments.Where(name => !string.IsNullOrWhiteSpace(name)))
    {
        var canonicalName = departmentNames[DepartmentKey(name.Trim())];
        if (name != canonicalName)
            await db.Employees.Where(profile => profile.Department == name)
                .ExecuteUpdateAsync(update => update.SetProperty(profile => profile.Department, canonicalName));
    }
});

var departmentOptions = app.MapGroup("/api/departments").RequireAuthorization();
departmentOptions.MapGet("/options", async (EmployeeDb db) => await db.Departments.OrderBy(department => department.Name)
    .Select(department => department.Name).ToListAsync()).WithSummary("Список отделов для выбора");

var departments = app.MapGroup("/api/departments").RequireAuthorization(policy => policy.RequireRole(Hosting.Manager, Hosting.Hr));
departments.MapGet("/", async (EmployeeDb db) => await db.Departments.OrderBy(department => department.Name)
    .Select(department => new DepartmentInfo(department.Name, department.CreatedByLogin, department.CreatedAt))
    .ToListAsync())
    .WithSummary("Получить список отделов");

departments.MapPost("/", async (DepartmentInput input, ClaimsPrincipal user, EmployeeDb db) =>
{
    var name = input.Name?.Trim() ?? "";
    if (name.Length is < 1 or > 80)
        return Results.Problem(statusCode: 400, detail: "Введите название отдела длиной от 1 до 80 символов.");
    var creator = user.FindFirstValue(ClaimTypes.Name);
    var createdAt = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    if (!await InsertDepartment(db, name, creator, createdAt))
        return Results.Problem(statusCode: 409, detail: "Отдел с таким названием уже существует.");
    return Results.Json(new DepartmentInfo(name, creator, createdAt), statusCode: 201);
}).WithSummary("Добавить отдел").Produces<DepartmentInfo>(201).ProducesProblem(400).ProducesProblem(409);

departments.MapPost("/delete", async (DepartmentInput input, EmployeeDb db) =>
{
    var name = input.Name?.Trim() ?? "";
    if (name.Length is < 1 or > 80)
        return Results.Problem(statusCode: 400, detail: "Укажите название отдела.");

    await using var transaction = await db.Database.BeginTransactionAsync();
    var department = await LockDepartment(db, name);
    if (department == null)
        return Results.Problem(statusCode: 404, detail: "Отдел уже удалён.");

    await db.Employees.Where(profile => profile.Department == department.Name)
        .ExecuteUpdateAsync(update => update.SetProperty(profile => profile.Department, ""));
    await db.Departments.Where(item => item.Key == department.Key).ExecuteDeleteAsync();
    await transaction.CommitAsync();
    return Results.NoContent();
}).WithSummary("Удалить отдел и снять назначения").Produces(204).ProducesProblem(400).ProducesProblem(404);

static async Task SeedDemoProfiles(EmployeeDb db)
{
    var manager = new EmployeeProfile(2, "Руководитель-ОСНОВА", "Разработка", null);
    var employee = new EmployeeProfile(1, "Пользователь-ОСНОВА", "Разработка", 2);
    var hr = new EmployeeProfile(3, "HR-ОСНОВА", "Кадры", null);
    if (!await db.Employees.AnyAsync())
        db.Employees.AddRange(manager, employee, hr);
    else
    {
        foreach (var (profile, oldName) in new[] { (manager, "Анна Смирнова"), (employee, "Иван Петров"), (hr, "Ольга Соколова") })
        {
            await db.Employees.Where(current => current.Id == profile.Id && current.Name == oldName)
                .ExecuteUpdateAsync(update => update.SetProperty(current => current.Name, profile.Name));
        }
    }
    await db.SaveChangesAsync();
}

static string DepartmentKey(string name) => name.Normalize().ToUpperInvariant();

static async Task<Department?> LockDepartment(EmployeeDb db, string name)
{
    // Use the same database row lock for assignments and deletion.
    var key = DepartmentKey(name);
    var query = db.Departments.Where(department => department.Key == key);
    if (await query.ExecuteUpdateAsync(update => update.SetProperty(department => department.Name, department => department.Name)) == 0)
        return null;
    return await query.AsNoTracking().SingleAsync();
}

static async Task<bool> InsertDepartment(EmployeeDb db, string name,
    string? createdByLogin = null, DateTimeOffset? createdAt = null) =>
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO "Departments" ("Key", "Name", "CreatedByLogin", "CreatedAt")
        VALUES ({DepartmentKey(name)}, {name}, {createdByLogin}, {createdAt})
        ON CONFLICT ("Key") DO NOTHING
        """) == 1;

var employees = app.MapGroup("/api/employees").RequireAuthorization();
employees.MapPost("/me/department", async (DepartmentInput input, ClaimsPrincipal user, EmployeeDb db) =>
{
    var name = input.Name?.Trim() ?? "";
    if (name.Length is < 1 or > 80)
        return Results.Problem(statusCode: 400, detail: "Выберите отдел из справочника.");

    await using var transaction = await db.Database.BeginTransactionAsync();
    var department = await LockDepartment(db, name);
    if (department == null)
        return Results.Problem(statusCode: 400, detail: "Отдел больше недоступен. Выберите другой.");

    var employeeId = user.EmployeeId();
    var updated = await db.Employees.Where(profile => profile.Id == employeeId)
        .ExecuteUpdateAsync(update => update.SetProperty(profile => profile.Department, department.Name));
    if (updated == 0) return Results.NotFound();
    await transaction.CommitAsync();
    return Results.Ok(new DepartmentInput(department.Name));
}).RequireAuthorization(policy => policy.RequireRole(Hosting.Employee))
    .WithSummary("Выбрать свой отдел").Produces<DepartmentInput>().ProducesProblem(400).ProducesProblem(404);

employees.MapGet("/{id:int}", async (int id, ClaimsPrincipal user, EmployeeDb db) =>
{
    var profile = await db.Employees.FindAsync(id);
    if (profile is null)
        return Results.NotFound();
    if (profile.Id != user.EmployeeId() && profile.ManagerId != user.EmployeeId() && !user.IsInRole(Hosting.Hr))
        return Results.Forbid();
    return Results.Ok(profile);
}).Produces<EmployeeProfile>().ProducesProblem(403).ProducesProblem(404);

employees.MapGet("/", async (EmployeeDb db) => await db.Employees.OrderBy(profile => profile.Id).ToListAsync())
    .RequireAuthorization(policy => policy.RequireRole(Hosting.Hr));

employees.MapPost("/{id:int}", async (int id, ProfileInput input, EmployeeDb db, HttpContext context,
    IHttpClientFactory clients) =>
{
    if (id <= 0 || string.IsNullOrWhiteSpace(input.Name) || input.Name.Length > 100 ||
        string.IsNullOrWhiteSpace(input.Department) || input.Department.Length > 80)
        return Results.Problem(statusCode: 400, detail: "Проверьте имя и отдел.");

    using var message = new HttpRequestMessage(HttpMethod.Get, "/api/admin/accounts");
    message.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
    using var response = await clients.CreateClient("identity").SendAsync(message);
    if (!response.IsSuccessStatusCode)
        return Results.Problem(statusCode: 503, detail: "Не удалось проверить учётную запись.");
    var accounts = await response.Content.ReadFromJsonAsync<AccountInfo[]>() ?? [];
    var account = accounts.SingleOrDefault(item => item.Id == id);
    if (account == null)
        return Results.NotFound();
    if (input.ManagerId is int manager && (account.Role != Hosting.Employee ||
        !accounts.Any(item => item.Id == manager && item.Role == Hosting.Manager && !item.Blocked) ||
        !await db.Employees.AnyAsync(item => item.Id == manager)))
        return Results.Problem(statusCode: 400, detail: "Выберите действующего руководителя.");

    await using var transaction = await db.Database.BeginTransactionAsync();
    var department = await LockDepartment(db, input.Department.Trim());
    if (department == null)
        return Results.Problem(statusCode: 400, detail: "Выберите отдел из справочника.");

    var profile = new EmployeeProfile(id, input.Name.Trim(), department.Name, input.ManagerId);
    var original = await db.Employees.FindAsync(id);
    if (original == null)
        db.Employees.Add(profile);
    else
        db.Entry(original).CurrentValues.SetValues(profile);
    await db.SaveChangesAsync();
    await transaction.CommitAsync();
    return Results.Ok(profile);
}).RequireAuthorization(policy => policy.RequireRole(Hosting.Hr))
  .WithSummary("Создать или изменить карточку сотрудника").Produces<EmployeeProfile>().ProducesProblem(400)
  .ProducesProblem(404).ProducesProblem(503);

await app.RunAsync();

record ProfileInput(string Name, string Department, int? ManagerId);
record DepartmentInput(string? Name);
record DepartmentInfo(string Name, string? CreatedByLogin, DateTimeOffset? CreatedAt);

sealed class Department
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? CreatedByLogin { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
}

sealed class EmployeeDb(DbContextOptions<EmployeeDb> options) : DbContext(options)
{
    public DbSet<EmployeeProfile> Employees => Set<EmployeeProfile>();
    public DbSet<Department> Departments => Set<Department>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<EmployeeProfile>().HasOne<EmployeeProfile>().WithMany().HasForeignKey(profile => profile.ManagerId);
        builder.Entity<Department>().HasKey(department => department.Key);
    }
}
