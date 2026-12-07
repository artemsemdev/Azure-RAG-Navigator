using System.Security.Cryptography;
using System.Text;

namespace RAGNavigator.Knowledge.Service;

internal sealed class AdminKeyFilter(IConfiguration config) : IEndpointFilter
{
    private readonly string? _adminKey = config["Security:AdminApiKey"];

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (string.IsNullOrEmpty(_adminKey))
            return ValueTask.FromResult<object?>(TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable));

        var supplied = context.HttpContext.Request.Headers["X-Admin-Key"];
        if (supplied.Count != 1 || string.IsNullOrEmpty(supplied[0]) ||
            !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(supplied[0]!)),
                SHA256.HashData(Encoding.UTF8.GetBytes(_adminKey))))
        {
            return ValueTask.FromResult<object?>(TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized));
        }

        return next(context);
    }
}
