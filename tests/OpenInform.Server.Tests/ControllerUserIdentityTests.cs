using System.Net;
using System.Text.Json;
using OpenInform.Data.Entities;
using OpenInform.Server.Services.Identity;

namespace OpenInform.Server.Tests;

public sealed class ControllerUserIdentityTests
{
    [Fact]
    public async Task Bootstrap_RequiresSecurityAdminAndLegacyKeyCannotCreateLaterUsers()
    {
        await using var host = new IdentityTestHost();
        using (var wrongRole = await host.RequestAsync(HttpMethod.Post, "/api/auth/users",
                   new { username = "viewer", password = IdentityTestHost.StrongPassword, role = "Viewer" },
                   false, IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.BadRequest, wrongRole.StatusCode);

        var id = await host.BootstrapAsync("Admin");
        var user = await host.UserAsync(id);
        Assert.Equal("admin", user.Username);
        Assert.Equal(ControllerUserRoles.SecurityAdmin, user.Role);
        Assert.StartsWith("pbkdf2-sha256$210000$", user.PasswordHash);
        Assert.DoesNotContain(IdentityTestHost.StrongPassword, user.PasswordHash);
        Assert.False(user.TotpEnabled);

        using (var second = await host.RequestAsync(HttpMethod.Post, "/api/auth/users",
                   new { username = "other", password = IdentityTestHost.StrongPassword, role = "Viewer" },
                   false, IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        using (var list = await host.RequestAsync(HttpMethod.Get, "/api/auth/users",
                   includeCookie: false, legacyKey: IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        using (var update = await host.RequestAsync(HttpMethod.Patch, $"/api/auth/users/{id}",
                   new { role = "Viewer" }, false, IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
    }

    [Fact]
    public async Task Login_OverHttp_DefaultsToSecureCookieAndDoesNotStick()
    {
        await using var host = new IdentityTestHost();
        await host.BootstrapAsync();
        host.UseHttpBaseAddress();

        var cookie = await host.LoginAndCaptureSessionAsync();
        Assert.Contains("Secure", cookie, StringComparison.OrdinalIgnoreCase);

        // Simulate a browser dropping a Secure cookie on an http:// origin.
        host.ClearCookie();
        using var me = await host.RequestAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task Login_OverHttp_AllowInsecureCookiesKeepsSessionAuthenticated()
    {
        await using var host = new IdentityTestHost(allowInsecureCookies: true);
        await host.BootstrapAsync();
        host.UseHttpBaseAddress();

        var cookie = await host.LoginAndCaptureSessionAsync();
        Assert.DoesNotContain("Secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HttpOnly", cookie, StringComparison.OrdinalIgnoreCase);

        using var me = await host.RequestAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }

    [Fact]
    public async Task Login_IssuesSecureSessionAndLogoutClearsIt()
    {
        await using var host = new IdentityTestHost();
        await host.BootstrapAsync();
        await host.LoginAsync("ADMIN");

        Assert.Contains("HttpOnly", host.LastSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secure", host.LastSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SameSite=Strict", host.LastSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Expires=", host.LastSetCookie, StringComparison.OrdinalIgnoreCase);

        using var me = await host.RequestAsync(HttpMethod.Get, "/api/auth/me");
        me.EnsureSuccessStatusCode();
        Assert.Equal("no-store", me.Headers.CacheControl?.ToString());
        using var json = await ReadJsonAsync(me);
        Assert.Equal("cookie", json.RootElement.GetProperty("authentication").GetString());
        Assert.Equal("admin", json.RootElement.GetProperty("username").GetString());
        Assert.False(json.RootElement.GetProperty("stepUpValid").GetBoolean());

        using var logout = await host.RequestAsync(HttpMethod.Post, "/api/auth/logout");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Null(host.Cookie);
        using var afterLogout = await host.RequestAsync(HttpMethod.Get, "/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public async Task CookieWrites_RejectCrossOriginRequests()
    {
        await using var host = new IdentityTestHost();
        await host.BootstrapAsync();
        await host.LoginAsync();

        using var rejected = await host.RequestAsync(HttpMethod.Post, "/api/probe/write",
            origin: "https://attacker.invalid");
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);

        using var accepted = await host.RequestAsync(HttpMethod.Post, "/api/probe/write",
            origin: "https://localhost");
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        using var legacyAutomation = await host.RequestAsync(HttpMethod.Post, "/api/probe/write",
            includeCookie: false, legacyKey: IdentityTestHost.LegacyKey, origin: "https://attacker.invalid");
        Assert.Equal(HttpStatusCode.OK, legacyAutomation.StatusCode);
    }

    [Fact]
    public async Task LoginFailures_AreGenericAndThrottled()
    {
        await using var host = new IdentityTestHost();
        await host.BootstrapAsync();
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            using var response = await host.RequestAsync(HttpMethod.Post, "/api/auth/login",
                new { username = "admin", password = "wrong-password" }, false);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            using var json = await ReadJsonAsync(response);
            Assert.Equal("Invalid username or password", json.RootElement.GetProperty("error").GetString());
        }

        using (var fifth = await host.RequestAsync(HttpMethod.Post, "/api/auth/login",
                   new { username = "admin", password = "wrong-password" }, false))
            Assert.Equal(HttpStatusCode.TooManyRequests, fifth.StatusCode);
        using (var locked = await host.RequestAsync(HttpMethod.Post, "/api/auth/login",
                   new { username = "admin", password = IdentityTestHost.StrongPassword }, false))
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);

        host.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await host.LoginAsync();
    }

    [Fact]
    public async Task TotpEnrollment_StepUpExpiryAndReplay_AreEnforced()
    {
        await using var host = new IdentityTestHost();
        var id = await host.BootstrapAsync();
        await host.LoginAsync();
        using (var beforeEnrollment = await host.RequestAsync(HttpMethod.Post, "/api/auth/step-up",
                   new { code = "000000" }))
            Assert.Equal(HttpStatusCode.Conflict, beforeEnrollment.StatusCode);

        var secret = await host.EnrollAndConfirmTotpAsync();
        var stored = await host.UserAsync(id);
        Assert.True(stored.TotpEnabled);
        Assert.NotNull(stored.ProtectedTotpSecret);
        Assert.NotEqual(secret, stored.ProtectedTotpSecret);
        Assert.DoesNotContain(secret, stored.ProtectedTotpSecret);

        using (var replayConfirmationCode = await host.RequestAsync(HttpMethod.Post, "/api/auth/step-up",
                   new { code = host.CurrentCode(secret) }))
            Assert.Equal(HttpStatusCode.Unauthorized, replayConfirmationCode.StatusCode);

        host.Time.Advance(TimeSpan.FromSeconds(30));
        var stepUpCode = host.CurrentCode(secret);
        using (var stepUp = await host.RequestAsync(HttpMethod.Post, "/api/auth/step-up",
                   new { code = stepUpCode }))
        {
            stepUp.EnsureSuccessStatusCode();
            using var json = await ReadJsonAsync(stepUp);
            Assert.True(json.RootElement.GetProperty("stepUpValid").GetBoolean());
            Assert.NotNull(json.RootElement.GetProperty("stepUpExpiresAt").GetString());
        }
        using (var authorized = await host.RequestAsync(HttpMethod.Get, "/api/probe/ssh"))
            Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
        using (var replay = await host.RequestAsync(HttpMethod.Post, "/api/auth/step-up",
                   new { code = stepUpCode }))
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        host.Time.Advance(TimeSpan.FromMinutes(6));
        using (var expired = await host.RequestAsync(HttpMethod.Get, "/api/probe/ssh"))
            Assert.Equal(HttpStatusCode.Forbidden, expired.StatusCode);
        using (var me = await host.RequestAsync(HttpMethod.Get, "/api/auth/me"))
        {
            using var meJson = await ReadJsonAsync(me);
            Assert.False(meJson.RootElement.GetProperty("stepUpValid").GetBoolean());
        }
        using (var logout = await host.RequestAsync(HttpMethod.Post, "/api/auth/logout"))
            logout.EnsureSuccessStatusCode();
        using (var legacy = await host.RequestAsync(HttpMethod.Get, "/api/probe/ssh",
                   includeCookie: false, legacyKey: IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.Forbidden, legacy.StatusCode);
    }

    [Fact]
    public async Task LegacyKey_RetainsAutomationAccessButNeverSatisfiesStepUp()
    {
        await using var host = new IdentityTestHost();
        using (var missing = await host.RequestAsync(HttpMethod.Get, "/api/probe/read", includeCookie: false))
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        using (var wrong = await host.RequestAsync(HttpMethod.Get, "/api/probe/read",
                   includeCookie: false, legacyKey: "definitely-wrong"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.DoesNotContain("definitely-wrong", await wrong.Content.ReadAsStringAsync());
        }
        using (var read = await host.RequestAsync(HttpMethod.Get, "/api/probe/read",
                   includeCookie: false, legacyKey: IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using (var write = await host.RequestAsync(HttpMethod.Post, "/api/probe/write",
                   includeCookie: false, legacyKey: IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        using (var ssh = await host.RequestAsync(HttpMethod.Get, "/api/probe/ssh",
                   includeCookie: false, legacyKey: IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.Forbidden, ssh.StatusCode);
        using (var stepUp = await host.RequestAsync(HttpMethod.Post, "/api/auth/step-up",
                   new { code = "123456" }, false, IdentityTestHost.LegacyKey))
            Assert.Equal(HttpStatusCode.Forbidden, stepUp.StatusCode);
        using (var status = await host.RequestAsync(HttpMethod.Get, "/status", includeCookie: false))
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }

    [Fact]
    public async Task MissingServerKey_FailsClosedWithoutStoppingDeviceStatus()
    {
        await using var host = new IdentityTestHost(configureLegacyKey: false);
        using (var admin = await host.RequestAsync(HttpMethod.Get, "/api/probe/read", includeCookie: false))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, admin.StatusCode);
            Assert.Equal("not-configured", admin.Headers.GetValues("X-OpenInform-Admin-Auth").Single());
        }
        using (var login = await host.RequestAsync(HttpMethod.Post, "/api/auth/login",
                   new { username = "admin", password = "anything" }, false))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, login.StatusCode);
        using (var status = await host.RequestAsync(HttpMethod.Get, "/status", includeCookie: false))
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }

    [Fact]
    public async Task ViewerAndOperatorRoles_AreSeparatedFromAdministration()
    {
        await using var host = new IdentityTestHost();
        await host.BootstrapAsync();
        await host.LoginAsync();
        using (var viewer = await host.RequestAsync(HttpMethod.Post, "/api/auth/users",
                   new { username = "viewer", password = IdentityTestHost.StrongPassword, role = "Viewer" }))
            viewer.EnsureSuccessStatusCode();
        using (var @operator = await host.RequestAsync(HttpMethod.Post, "/api/auth/users",
                   new { username = "operator", password = IdentityTestHost.StrongPassword, role = "Operator" }))
            @operator.EnsureSuccessStatusCode();

        using (var logout = await host.RequestAsync(HttpMethod.Post, "/api/auth/logout"))
            logout.EnsureSuccessStatusCode();
        await host.LoginAsync("viewer");
        using (var read = await host.RequestAsync(HttpMethod.Get, "/api/probe/read"))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using (var write = await host.RequestAsync(HttpMethod.Post, "/api/probe/write"))
            Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        using (var users = await host.RequestAsync(HttpMethod.Get, "/api/auth/users"))
            Assert.Equal(HttpStatusCode.Forbidden, users.StatusCode);

        using (var logout = await host.RequestAsync(HttpMethod.Post, "/api/auth/logout"))
            logout.EnsureSuccessStatusCode();
        await host.LoginAsync("operator");
        using (var read = await host.RequestAsync(HttpMethod.Get, "/api/probe/read"))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using (var write = await host.RequestAsync(HttpMethod.Post, "/api/probe/write"))
            Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        using (var users = await host.RequestAsync(HttpMethod.Get, "/api/auth/users"))
            Assert.Equal(HttpStatusCode.Forbidden, users.StatusCode);
    }

    [Fact]
    public async Task DisabledUserAndPasswordChange_RevokeExistingCookie()
    {
        await using var host = new IdentityTestHost();
        var adminId = await host.BootstrapAsync();
        await host.LoginAsync();
        var adminCookie = host.Cookie;
        int viewerId;
        using (var response = await host.RequestAsync(HttpMethod.Post, "/api/auth/users",
                   new { username = "viewer", password = IdentityTestHost.StrongPassword, role = "Viewer" }))
        {
            response.EnsureSuccessStatusCode();
            using var json = await ReadJsonAsync(response);
            viewerId = json.RootElement.GetProperty("id").GetInt32();
        }

        using (var logout = await host.RequestAsync(HttpMethod.Post, "/api/auth/logout"))
            logout.EnsureSuccessStatusCode();
        await host.LoginAsync("viewer");
        var viewerCookie = host.Cookie;
        host.UseSession(adminCookie);
        using (var disable = await host.RequestAsync(HttpMethod.Patch, $"/api/auth/users/{viewerId}",
                   new { disabled = true }))
            disable.EnsureSuccessStatusCode();
        host.UseSession(viewerCookie);
        using (var disabled = await host.RequestAsync(HttpMethod.Get, "/api/auth/me"))
            Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);

        host.UseSession(adminCookie);
        using (var enable = await host.RequestAsync(HttpMethod.Patch, $"/api/auth/users/{viewerId}",
                   new { disabled = false }))
            enable.EnsureSuccessStatusCode();
        using (var password = await host.RequestAsync(HttpMethod.Patch, $"/api/auth/users/{viewerId}",
                   new { password = "a-new-strong-password" }))
            password.EnsureSuccessStatusCode();
        host.UseSession(viewerCookie);
        using (var oldPasswordSession = await host.RequestAsync(HttpMethod.Get, "/api/auth/me"))
            Assert.Equal(HttpStatusCode.Unauthorized, oldPasswordSession.StatusCode);

        host.UseSession(adminCookie);
        using (var ownAdmin = await host.RequestAsync(HttpMethod.Get, "/api/auth/me"))
        {
            ownAdmin.EnsureSuccessStatusCode();
            using var json = await ReadJsonAsync(ownAdmin);
            Assert.Equal(adminId, json.RootElement.GetProperty("id").GetInt32());
        }
    }

    [Fact]
    public async Task LastEnabledSecurityAdmin_CannotBeDisabledOrDemoted()
    {
        await using var host = new IdentityTestHost();
        var id = await host.BootstrapAsync();
        await host.LoginAsync();
        using (var disable = await host.RequestAsync(HttpMethod.Patch, $"/api/auth/users/{id}",
                   new { disabled = true }))
            Assert.Equal(HttpStatusCode.Conflict, disable.StatusCode);
        using (var demote = await host.RequestAsync(HttpMethod.Patch, $"/api/auth/users/{id}",
                   new { role = "Viewer" }))
            Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
    }

    [Fact]
    public async Task ResettingTotp_RevokesStepUpSessionAndClearsSecret()
    {
        await using var host = new IdentityTestHost();
        var id = await host.BootstrapAsync();
        await host.LoginAsync();
        var secret = await host.EnrollAndConfirmTotpAsync();
        host.Time.Advance(TimeSpan.FromSeconds(30));
        using (var stepUp = await host.RequestAsync(HttpMethod.Post, "/api/auth/step-up",
                   new { code = host.CurrentCode(secret) }))
            stepUp.EnsureSuccessStatusCode();
        using (var reset = await host.RequestAsync(HttpMethod.Delete, $"/api/auth/users/{id}/totp"))
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        using (var me = await host.RequestAsync(HttpMethod.Get, "/api/auth/me"))
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        var user = await host.UserAsync(id);
        Assert.False(user.TotpEnabled);
        Assert.Null(user.ProtectedTotpSecret);
        Assert.Null(user.LastUsedTotpStep);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response) =>
        await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
}

public sealed class ControllerIdentityPrimitiveTests
{
    [Fact]
    public void PasswordHash_VerifiesWithoutRetainingPlaintextAndRejectsMalformedValues()
    {
        const string password = "a-long-test-password";
        var hash = ControllerPasswordHasher.Hash(password);
        Assert.True(ControllerPasswordHasher.Verify(password, hash));
        Assert.False(ControllerPasswordHasher.Verify("incorrect-password", hash));
        Assert.False(ControllerPasswordHasher.Verify(password, "not-a-password-hash"));
        Assert.DoesNotContain(password, hash);
    }

    [Fact]
    public async Task DuplicateUsernames_AreRejectedCaseInsensitively()
    {
        await using var host = new IdentityTestHost();
        await host.BootstrapAsync("Admin");
        await host.LoginAsync("admin");
        using var response = await host.RequestAsync(HttpMethod.Post, "/api/auth/users",
            new { username = "ADMIN", password = IdentityTestHost.StrongPassword, role = "Viewer" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
}
