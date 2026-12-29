using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi.Models;
using System.Security.Claims;

namespace Hr.Shared;

public static class Hosting
{
    public const string Bearer = BearerTokenDefaults.AuthenticationScheme;
    public const string Employee = "Employee";
    public const string Manager = "Manager";
    public const string Hr = "HR";

    public static void ConfigureApi(this WebApplicationBuilder builder)
    {
        Telemetry.Configure(builder);
        var keyPath = builder.Configuration["HR_KEYS"]
            ?? Path.Combine(builder.Environment.ContentRootPath, "..", "data", "keys");
        Directory.CreateDirectory(keyPath);
        builder.Services.AddDataProtection()
            .SetApplicationName("HR.Backend").PersistKeysToFileSystem(new DirectoryInfo(keyPath));
        builder.Services.AddAuthentication(Bearer).AddBearerToken();
        builder.Services.AddHttpClient("identity", client =>
        {
            client.BaseAddress = new Uri(builder.Configuration["HR_IDENTITY_URL"] ?? "http://localhost:5301");
            client.Timeout = TimeSpan.FromSeconds(4);
        });
        builder.Services.AddAuthorization();
        builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
            .WithOrigins("http://localhost:5301", "http://127.0.0.1:5301")
            .WithHeaders("Authorization", "Content-Type").WithMethods("GET", "POST")));
        builder.Services.AddProblemDetails();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options =>
        {
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer"
            });
            options.OperationFilter<AccessDocumentation>();
        });
    }

    public static void ConfigureDatabase<T>(this WebApplicationBuilder builder, string name)
        where T : DbContext
    {
        var connection = builder.Configuration.GetSection("ConnectionStrings")[name];
        if (!string.IsNullOrWhiteSpace(connection))
        {
            builder.Services.AddDbContext<T>(options => options.UseNpgsql(connection));
            return;
        }
#if POSTGRES_ONLY
        throw new InvalidOperationException($"Configure ConnectionStrings__{name}.");
#else
        var directory = builder.Configuration["HR_DATA"]
            ?? Path.Combine(builder.Environment.ContentRootPath, "..", "data");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, name + ".db");
        builder.Services.AddDbContext<T>(options => options.UseSqlite($"Data Source={file}"));
#endif
    }

    public static void UseApi(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseSwagger();
        app.UseSwaggerUI();
        app.UseCors();
        app.UseAuthentication();
        if (app.Environment.ApplicationName != "Identity")
            app.UseMiddleware<SessionCheck>();
        app.UseAuthorization();
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
    }

    public static async Task InitializeAsync<T>(this WebApplication app, Func<T, Task> seed)
        where T : DbContext
    {
        using var scope = app.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<T>();
        await database.Database.EnsureCreatedAsync();
        await seed(database);
    }

    public static int EmployeeId(this ClaimsPrincipal user) =>
        int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!, System.Globalization.CultureInfo.InvariantCulture);
}

public sealed record EmployeeProfile(int Id, string Name, string Department, int? ManagerId);
