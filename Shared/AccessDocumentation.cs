using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Hr.Shared;

public sealed class AccessDocumentation : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var api = context.ApiDescription;
        operation.Summary = (api.HttpMethod, api.RelativePath?.TrimEnd('/')) switch
        {
            (_, "health") => "Проверить доступность сервиса",
            (_, "api/auth/login") => "Получить токен по логину и паролю",
            (_, "api/auth/me") => "Узнать идентификатор и роль пользователя",
            (_, "api/employees") => "Получить справочник сотрудников (HR)",
            (_, "api/employees/{id}") => "Посмотреть карточку сотрудника",
            (_, "api/leave/balance") => "Проверить доступный остаток дней",
            ("POST", "api/leave/requests") => "Подать заявку на отпуск (обе даты включительно)",
            ("GET", "api/leave/requests") => "Посмотреть доступные заявки",
            (_, "api/leave/requests/{id}") => "Получить заявку по идентификатору",
            (_, "api/leave/requests/{id}/decision") => "Принять решение по заявке подчинённого",
            (_, "api/notifications") => "Получить свои уведомления",
            _ => operation.Summary
        };
        if (!api.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any())
            return;

        operation.Security = [new OpenApiSecurityRequirement
        {
            [new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            }] = Array.Empty<string>()
        }];
        operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Требуется действующий токен" });
        operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Недостаточно прав" });
        if (api.HttpMethod == "POST")
            operation.Responses.TryAdd("400", new OpenApiResponse { Description = "Проверьте поля запроса" });
    }
}
