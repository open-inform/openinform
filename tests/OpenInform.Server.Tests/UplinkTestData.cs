namespace OpenInform.Server.Tests;

internal static class UplinkTestData
{
    internal static readonly Guid BoxId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal const string KeyId = "test-key";
    internal const string Secret = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
    internal const string EventUrl = "https://controller.test:8443/api/uplink-events";
}
