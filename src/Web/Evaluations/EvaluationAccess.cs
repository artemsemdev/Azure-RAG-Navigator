using System.Net;
using RAGNavigator.Web.Configuration;

namespace RAGNavigator.Web.Evaluations;

internal static class EvaluationAccess
{
    public static bool CanRead(HttpContext context, IConfiguration settings) => settings.BindEndpointAuthOptions().UseIdentity
        ? context.User.Identity?.IsAuthenticated == true
        : context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address);

    public static void MapEvaluationEndpoints(this WebApplication app, EndpointAuthOptions auth)
    {
        var route = app.MapGet("/api/evaluations", async Task<IResult> (HttpContext context, EvaluationReader reader) =>
        {
            if (!CanRead(context, app.Configuration))
                return TypedResults.Unauthorized();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await reader.ReadAsync(context.RequestAborted));
        }).WithTags("Evaluation");
        if (auth.UseIdentity)
            route.RequireAuthorization("chat-user");
    }
}
