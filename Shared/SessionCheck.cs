using Microsoft.AspNetCore.Http;

namespace Hr.Shared;

public record AccountInfo(int Id, string Login, string Role, bool Blocked,
    string? CreatedByLogin = null, DateTimeOffset? CreatedAt = null);

public sealed class SessionCheck(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IHttpClientFactory clients)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
            request.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
            try
            {
                using var response = await clients.CreateClient("identity").SendAsync(request, context.RequestAborted);
                if (!response.IsSuccessStatusCode)
                {
                    context.Response.StatusCode = response.StatusCode == System.Net.HttpStatusCode.Unauthorized ? 401 : 503;
                    if (context.Response.StatusCode == 401 && response.Content.Headers.ContentType is { } contentType)
                    {
                        context.Response.ContentType = contentType.ToString();
                        await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
                    }
                    return;
                }
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
            {
                context.Response.StatusCode = 503;
                return;
            }
        }
        await next(context);
    }
}
