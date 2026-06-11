namespace Ledger.Api;

/// <summary>
/// Authorizes mutating and admin endpoints with a shared secret in the <c>X-Api-Key</c> header, compared in
/// constant time. This is the trust boundary for money-moving routes; the key is supplied via configuration.
/// </summary>
internal sealed class ApiKeyEndpointFilter(IConfiguration configuration) : IEndpointFilter
{
    public const string HeaderName = "X-Api-Key";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var configured = configuration["Ledger:ApiKey"];
        var provided = context.HttpContext.Request.Headers[HeaderName].ToString();

        if (string.IsNullOrEmpty(configured) || !CryptographicEquals(provided, configured))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: $"A valid {HeaderName} header is required.");
        }

        return await next(context);
    }

    private static bool CryptographicEquals(string a, string b)
        => System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(a), System.Text.Encoding.UTF8.GetBytes(b));
}

internal static class ApiKeyFilterExtensions
{
    /// <summary>Requires a valid <c>X-Api-Key</c> header on the endpoint.</summary>
    public static RouteHandlerBuilder RequireApiKey(this RouteHandlerBuilder builder)
        => builder.AddEndpointFilter<ApiKeyEndpointFilter>();
}
