using System.Reflection;
using System.Text.Json.Serialization;
using OpenInform.Core.Config;
using OpenInform.Data.Entities;
using OpenInform.Server.Ssh;

namespace OpenInform.Server.Tests;

public class SshSecurityInvariantTests
{
    public static TheoryData<Type, string> SensitiveProperties => new()
    {
        { typeof(ControllerUser), nameof(ControllerUser.PasswordHash) },
        { typeof(ControllerUser), nameof(ControllerUser.ProtectedTotpSecret) },
        { typeof(DeviceSshCredential), nameof(DeviceSshCredential.ProtectedPrivateKey) },
    };

    [Theory]
    [MemberData(nameof(SensitiveProperties))]
    public void SensitivePersistenceProperties_AreExcludedFromJson(Type entityType, string propertyName)
    {
        var property = entityType.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);

        Assert.NotNull(property);
        Assert.NotNull(property.GetCustomAttribute<JsonIgnoreAttribute>());
    }

    [Fact]
    public void AuditModel_HasNoTerminalContentOrCredentialFields()
    {
        string[] forbiddenTerms =
        [
            "command", "content", "input", "output", "password", "privatekey",
            "recording", "terminal", "totpsecret", "transcript",
        ];

        var properties = typeof(SshSessionAudit)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name)
            .ToArray();

        foreach (var property in properties)
        {
            Assert.DoesNotContain(forbiddenTerms,
                term => property.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("MODEL-NOT-IN-THE-CAPTURED-CATALOG")]
    public void UnknownProvisioningModel_FailsClosed(string? model)
    {
        Assert.Null(DeviceModelProfile.ForModel(model));
    }

    [Fact]
    public void HostKeyPin_RejectsEmptyAndNonSha256Values()
    {
        Assert.Throws<ArgumentException>(() => SshHostKeyFingerprint.Parse(""));
        Assert.Throws<FormatException>(() => SshHostKeyFingerprint.Parse("MD5:not-a-sha256-pin"));
    }
}
