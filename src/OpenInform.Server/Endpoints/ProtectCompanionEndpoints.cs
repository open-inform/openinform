using Microsoft.Extensions.Options;
using OpenInform.Server.Security;
using OpenInform.Server.Services;
using OpenInform.Unifi.Protect;

namespace OpenInform.Server.Endpoints;

public static class ProtectCompanionEndpoints
{
    public static void MapProtectCompanionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/protect-companion/inventory", GetInventory)
            .RequireAuthorization(ControllerIdentityPolicies.Viewer);
    }

    private static IResult GetInventory(
        IOptions<ProtectCompanionOptions> options,
        ProtectCompanionSnapshotStore store)
    {
        if (!options.Value.Enabled)
        {
            return Results.Json(
                new { enabled = false, error = "The Protect companion is disabled." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var state = store.Read();
        var payload = new
        {
            enabled = true,
            stale = state.LastError is not null,
            state.LastAttemptUtc,
            state.LastSuccessUtc,
            error = state.LastError,
            snapshot = state.Snapshot,
        };
        return state.Snapshot is null
            ? Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.Ok(payload);
    }
}
