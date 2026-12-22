using System.Text.Json;

namespace OpenInform.Core.Tests;

internal static class GoldenFixture
{
    internal static JsonDocument LoadDocument(string name)
    {
        var path = Path.Combine(FixturesDir(), name + ".json");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    internal static string LoadSystemCfg(string name)
    {
        using var doc = LoadDocument(name);
        return doc.RootElement.GetProperty("system_cfg").GetString()!;
    }

    internal static void AssertSystemCfg(string fixtureName, string actual)
    {
        var expected = LoadSystemCfg(fixtureName)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var actualLines = actual.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var mismatches = new List<string>();
        var count = Math.Max(expected.Length, actualLines.Length);
        for (var i = 0; i < count; i++)
        {
            var exp = i < expected.Length ? expected[i] : "<missing>";
            var act = i < actualLines.Length ? actualLines[i] : "<missing>";
            if (exp.Contains("<scrubbed", StringComparison.Ordinal))
            {
                if (KeyOf(exp) != KeyOf(act))
                    mismatches.Add($"line {i}: expected key {KeyOf(exp)}, got {act}");
                else if (act.Length == KeyOf(act).Length + 1)
                    mismatches.Add($"line {i}: empty value for {KeyOf(exp)}");
            }
            else if (exp != act)
            {
                mismatches.Add($"line {i}: expected '{exp}', got '{act}'");
            }

            if (mismatches.Count >= 20)
                break;
        }

        Assert.True(mismatches.Count == 0,
            $"{fixtureName}: {mismatches.Count} mismatch(es) " +
            $"(expected {expected.Length} lines, got {actualLines.Length}):\n" +
            string.Join('\n', mismatches));
    }

    private static string KeyOf(string line) => line.Split('=', 2)[0];

    private static string FixturesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenInform.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "tests", "fixtures");
    }
}
