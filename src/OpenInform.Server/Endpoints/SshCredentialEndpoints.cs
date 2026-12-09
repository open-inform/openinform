using OpenInform.Server.Services.SshCredentials;

namespace OpenInform.Server.Endpoints;

public static class SshCredentialEndpoints
{
    public const string OperatorPolicy = "Operator";
    public const string SecurityAdminStepUpPolicy = "SecurityAdminStepUp";

    public static void MapSshCredentialEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/devices/{mac}/ssh/credentials/observe", ObserveAsync)
            .RequireAuthorization(OperatorPolicy);
        app.MapGet("/api/devices/{mac}/ssh/credentials", GetAsync)
            .RequireAuthorization(OperatorPolicy);
        app.MapPost("/api/devices/{mac}/ssh/credentials", CreateAsync)
            .RequireAuthorization(SecurityAdminStepUpPolicy);
        app.MapDelete("/api/devices/{mac}/ssh/credentials", RevokeAsync)
            .RequireAuthorization(SecurityAdminStepUpPolicy);
    }

    private static async Task<IResult> ObserveAsync(
        string mac,
        SshCredentialService service,
        CancellationToken cancellationToken) =>
        await RunAsync(async () =>
        {
            var observation = await service.ObserveAsync(mac, cancellationToken);
            return new SshHostKeyObservationResponse(observation.Algorithm, observation.Fingerprint.Value);
        });

    private static async Task<IResult> GetAsync(
        string mac,
        SshCredentialService service,
        CancellationToken cancellationToken) =>
        await RunAsync(() => service.GetAsync(mac, cancellationToken));

    private static async Task<IResult> CreateAsync(
        string mac,
        CreateSshCredentialRequest request,
        SshCredentialService service,
        CancellationToken cancellationToken) =>
        await RunAsync(() => service.CreateAsync(mac, request, cancellationToken));

    private static async Task<IResult> RevokeAsync(
        string mac,
        SshCredentialService service,
        CancellationToken cancellationToken) =>
        await RunAsync(() => service.RevokeAsync(mac, cancellationToken));

    private static async Task<IResult> RunAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return Results.Ok(await operation());
        }
        catch (SshCredentialException exception)
        {
            return Results.Problem(
                title: exception.Message,
                statusCode: exception.StatusCode);
        }
    }
}
