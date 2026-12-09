namespace OpenInform.Server.Services.Identity;

public sealed class ControllerIdentityException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
