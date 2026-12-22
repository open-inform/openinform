using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenInform.Server.Tests;

public sealed class BrowserStaticAssetTests
{
    private static string ReadRepositoryFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException($"Could not locate {relativePath} from the test output directory.");
    }

    [Theory]
    [InlineData("app.js")]
    [InlineData("auth.js")]
    [InlineData("protect.js")]
    [InlineData("ssh.js")]
    [InlineData("terminal.js")]
    [InlineData("port-intent.js")]
    public void ApplicationScriptsDoNotUseBrowserStorage(string fileName)
    {
        var script = ReadRepositoryFile($"src/OpenInform.Server/wwwroot/{fileName}");

        Assert.DoesNotContain("sessionStorage", script);
        Assert.DoesNotContain("localStorage", script);
    }

    [Fact]
    public void IndexUsesOnlyExternalSelfHostedScriptsAndStyles()
    {
        var html = ReadRepositoryFile("src/OpenInform.Server/wwwroot/index.html");

        Assert.False(Regex.IsMatch(html, @"\son[a-z]+\s*=", RegexOptions.IgnoreCase));
        Assert.DoesNotContain("<script>", html);
        Assert.False(Regex.IsMatch(html, "<(?:script|link)\\b[^>]*(?:src|href)=[\"']https?://", RegexOptions.IgnoreCase));
        foreach (Match match in Regex.Matches(html, "<script src=\"([^\"]+)\"></script>"))
        {
            var relative = match.Groups[1].Value;
            Assert.False(string.IsNullOrWhiteSpace(ReadRepositoryFile($"src/OpenInform.Server/wwwroot/{relative}")));
        }
        Assert.Contains("vendor/xterm.css", html);
        Assert.Contains("Hardware validation pending", html);
    }

    [Fact]
    public void PortIntentPageUsesAccessibleControlsAndSafeDomUpdates()
    {
        var html = ReadRepositoryFile("src/OpenInform.Server/wwwroot/port-intent.html");
        var script = ReadRepositoryFile("src/OpenInform.Server/wwwroot/port-intent.js");
        var css = ReadRepositoryFile("src/OpenInform.Server/wwwroot/style.css");

        Assert.False(Regex.IsMatch(html, @"\son[a-z]+\s*=", RegexOptions.IgnoreCase));
        Assert.Contains("<script src=\"port-intent.js\"></script>", html);
        Assert.Contains("aria-live=\"polite\"", html);
        Assert.Contains("@media (prefers-color-scheme: dark)", css);
        Assert.Contains("document.createElement(\"label\")", script);
        Assert.Contains("label.htmlFor", script);
        Assert.Contains("credentials: \"same-origin\"", script);
        Assert.Contains("/api/port-sites", script);
        Assert.Contains("Inherit / model default", script);
        Assert.Contains("/etherlight-colors", script);
        Assert.DoesNotContain("<style>", html);
        Assert.Contains("rel=\"stylesheet\" href=\"style.css\"", html);
        Assert.Contains("Custom per-device colors", html);
        Assert.Contains("No network-color entries", html);
        Assert.Contains("createEtherlightEditor", script);
        Assert.Contains("field.type === \"poe\" || field.type === \"opmode\"", script);
        Assert.Contains("Queue provisioning separately", script);
        Assert.DoesNotContain("innerHTML", script);
        Assert.DoesNotContain("insertAdjacentHTML", script);
    }

    [Fact]
    public void StaticFilesRequireRevalidationSoUpgradesAreNotHiddenByCache()
    {
        var program = ReadRepositoryFile("src/OpenInform.Server/Program.cs");
        Assert.Contains("UseStaticFiles(new StaticFileOptions", program);
        Assert.Contains("\"no-cache\"", program);
    }

    [Fact]
    public void ProtectInventoryUsesReadOnlyRequestsAndExplicitStateElements()
    {
        var html = ReadRepositoryFile("src/OpenInform.Server/wwwroot/index.html");
        var script = ReadRepositoryFile("src/OpenInform.Server/wwwroot/protect.js");

        Assert.Contains("protect-inventory-body", html);
        Assert.Contains("protect-message", html);
        Assert.Contains("<script src=\"protect.js\"></script>", html);
        Assert.Contains("apiFetch(\"/api/protect-companion/inventory\")", script);
        Assert.DoesNotContain("sendJson(", script);
        Assert.DoesNotContain("method:", script);
        Assert.Contains("payload.stale", script);
        Assert.Contains("snapshot.isSimulated", script);
    }

    [Fact]
    public void TerminalUsesBinaryXtermTransportAndRequiredResizeFields()
    {
        var script = ReadRepositoryFile("src/OpenInform.Server/wwwroot/terminal.js");

        Assert.Contains("AttachAddon.AttachAddon", script);
        Assert.Contains("FitAddon.FitAddon", script);
        Assert.Contains("socket.binaryType = \"arraybuffer\"", script);
        Assert.Contains("const protocol = \"wss:\"", script);
        Assert.Contains("columns: terminal.cols", script);
        Assert.Contains("widthPixels:", script);
        Assert.Contains("heightPixels:", script);
        Assert.Contains("type: \"close\"", script);
        Assert.DoesNotContain("innerHTML", script);
        Assert.DoesNotContain("insertAdjacentHTML", script);
    }

    [Fact]
    public void SshControlsDoNotPresentQueuedStateAsSuccess()
    {
        var script = ReadRepositoryFile("src/OpenInform.Server/wwwroot/ssh.js");

        Assert.Contains("Queued - not started", script);
        Assert.Contains("independent hardware validation is still required", script);
        Assert.Contains("hostKeySha256Fingerprint: observedSshHostKey.fingerprint", script);
        Assert.Contains("withSshStepUp", script);
    }

    [Theory]
    [InlineData("@xterm/xterm", "6.0.0")]
    [InlineData("@xterm/addon-attach", "0.12.0")]
    [InlineData("@xterm/addon-fit", "0.11.0")]
    public void XtermPackagesAreLockedAndLicensed(string packageName, string expectedVersion)
    {
        var lockJson = ReadRepositoryFile("src/OpenInform.Server/ui/package-lock.json");
        using var lockDocument = JsonDocument.Parse(lockJson);
        var package = lockDocument.RootElement
            .GetProperty("packages")
            .GetProperty($"node_modules/{packageName}");
        Assert.Equal(expectedVersion, package.GetProperty("version").GetString());
        Assert.Equal("MIT", package.GetProperty("license").GetString());

        var notices = ReadRepositoryFile("src/OpenInform.Server/wwwroot/THIRD-PARTY-NOTICES.txt");
        Assert.Contains($"{packageName} {expectedVersion}", notices);
        Assert.Contains("License: MIT", notices);
    }
}
