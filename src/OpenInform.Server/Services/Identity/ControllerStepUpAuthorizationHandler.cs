using Microsoft.AspNetCore.Authorization;
using OpenInform.Server.Security;

namespace OpenInform.Server.Services.Identity;

public sealed class ControllerStepUpRequirement : IAuthorizationRequirement;

public sealed class ControllerStepUpAuthorizationHandler(TimeProvider time)
    : AuthorizationHandler<ControllerStepUpRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ControllerStepUpRequirement requirement)
    {
        if (context.User.Identity?.AuthenticationType != ControllerIdentityDefaults.AuthenticationScheme)
            return Task.CompletedTask;
        var value = context.User.FindFirst(ControllerIdentityClaimTypes.SteppedUpAt)?.Value;
        if (long.TryParse(value, out var step)
            && DateTimeOffset.FromUnixTimeSeconds(step) + ControllerIdentityDefaults.StepUpLifetime
            > time.GetUtcNow())
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
