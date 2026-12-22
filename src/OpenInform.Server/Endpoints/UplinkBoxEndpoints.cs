using OpenInform.Server.Security;
using OpenInform.Server.Services;

namespace OpenInform.Server.Endpoints;

public static class UplinkBoxEndpoints
{
    public static void MapUplinkBoxEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/uplink-boxes");
        group.MapGet("/", ListAsync).RequireAuthorization(ControllerIdentityPolicies.Viewer);
        group.MapPost("/", CreateAsync).RequireAuthorization(ControllerIdentityPolicies.SecurityAdminStepUp);
        group.MapPost("/{boxId:guid}/keys/rotate", RotateAsync)
            .RequireAuthorization(ControllerIdentityPolicies.SecurityAdminStepUp);
        group.MapPost("/{boxId:guid}/keys/{keyId}/revoke", RevokeAsync)
            .RequireAuthorization(ControllerIdentityPolicies.SecurityAdminStepUp);
        group.MapPost("/{boxId:guid}/disable", DisableAsync)
            .RequireAuthorization(ControllerIdentityPolicies.SecurityAdminStepUp);
    }

    private static async Task<IResult> ListAsync(UplinkBoxService boxes, CancellationToken ct) =>
        Results.Ok(await boxes.ListAsync(ct));

    private static Task<IResult> CreateAsync(
        UplinkBoxEnrollmentRequest request,
        HttpContext context,
        UplinkBoxService boxes,
        CancellationToken ct) => EnrollmentAsync(context, () => boxes.CreateAsync(request, ct));

    private static Task<IResult> RotateAsync(
        Guid boxId,
        HttpContext context,
        UplinkBoxService boxes,
        CancellationToken ct) => EnrollmentAsync(context, () => boxes.RotateAsync(boxId, ct));

    private static async Task<IResult> RevokeAsync(
        Guid boxId,
        string keyId,
        UplinkBoxService boxes,
        CancellationToken ct) => Result(await boxes.RevokeAsync(boxId, keyId, ct));

    private static async Task<IResult> DisableAsync(
        Guid boxId,
        UplinkBoxService boxes,
        CancellationToken ct) => Result(await boxes.DisableAsync(boxId, ct));

    private static async Task<IResult> EnrollmentAsync(
        HttpContext context,
        Func<Task<UplinkBoxResult>> operation)
    {
        var result = await operation();
        if (result.Enrollment is null)
            return Result(result.Result);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Ok(result.Enrollment);
    }

    private static IResult Result(UplinkResult result) => result.Error is null
        ? Results.Ok(new { accepted = true })
        : Results.Json(new { error = result.Error }, statusCode: result.StatusCode);
}
