using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace EveLens.Tests.Architecture;

public sealed class ReleaseSafetyTests
{
    private static string Root
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "EveLens.sln")))
                    return dir.FullName;

            throw new InvalidOperationException("Repository required for release policy tests.");
        }
    }

    private static string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    [Fact]
    public void Release_dependency_locks_cover_the_application_and_tests()
    {
        foreach (string path in new[]
        {
            "src/EveLens.Avalonia/packages.lock.json",
            "src/EveLens.Avalonia/packages.osx-arm64.lock.json",
            "src/EveLens.Common/packages.lock.json",
            "tests/EveLens.Tests/packages.lock.json"
        })
        {
            using var doc = JsonDocument.Parse(Read(path));
            var packages = doc.RootElement.GetProperty("dependencies").GetProperty("net10.0");
            Assert.Equal("18.1.2", packages.GetProperty("YamlDotNet").GetProperty("resolved").GetString());
            Assert.Equal("10.0.16", packages.GetProperty("Microsoft.Bcl.Cryptography").GetProperty("resolved").GetString());
            Assert.Equal("10.0.16", packages.GetProperty("System.Security.Cryptography.Pkcs").GetProperty("resolved").GetString());
            foreach (var package in packages.EnumerateObject())
            {
                if (package.Value.GetProperty("type").GetString() == "Project")
                    continue;
                Assert.Equal(64, Convert.FromBase64String(package.Value.GetProperty("contentHash").GetString()!).Length);
            }
        }
    }

    [Fact]
    public void Runtime_and_NuGet_inputs_are_reviewed_and_authenticated()
    {
        using var doc = JsonDocument.Parse(Read("scripts/packaging/toolchain.json"));
        var pins = doc.RootElement;
        var props = XDocument.Parse(Read("Directory.Build.props"));
        Assert.Equal("10.0.16", pins.GetProperty("runtime").GetString());
        Assert.Equal(pins.GetProperty("runtime").GetString(), props.Descendants("RuntimeFrameworkVersion").Single().Value);
        Assert.Equal("true", props.Descendants("RestorePackagesWithLockFile").Single().Value);
        Assert.Equal("all", props.Descendants("NuGetAuditMode").Single().Value);
        foreach (string rid in new[] { "win-x64", "linux-x64", "osx-arm64" })
        {
            var hash = pins.GetProperty("runtimePacks").GetProperty("microsoft.netcore.app.runtime." + rid);
            Assert.Equal(64, Convert.FromBase64String(hash.GetString()!).Length);
        }
        var app = XDocument.Parse(Read("src/EveLens.Avalonia/EveLens.Avalonia.csproj"));
        var packer = app.Descendants("PackageReference").Single(x => (string?)x.Attribute("Include") == "Velopack");
        Assert.Equal(pins.GetProperty("vpkVersion").GetString(), (string?)packer.Attribute("Version"));
        Assert.Matches("^[0-9a-f]{64}$", pins.GetProperty("vpkSha256").GetString()!);
        var config = XDocument.Parse(Read("nuget.config")).Root!;
        foreach (var section in new[] { "packageSources", "auditSources" })
        {
            var sources = config.Element(section)!;
            Assert.Equal("clear", sources.Elements().First().Name.LocalName);
            Assert.Equal("https://api.nuget.org/v3/index.json", (string?)sources.Elements("add").Single().Attribute("value"));
        }
        Assert.Equal("require", (string?)config.Element("config")!.Elements("add")
            .Single(x => (string?)x.Attribute("key") == "signatureValidationMode").Attribute("value"));
        var signers = Assert.Single(config.Element("trustedSigners")!.Elements());
        Assert.Equal("https://api.nuget.org/v3/index.json", (string?)signers.Attribute("serviceIndex"));
        Assert.NotEmpty(signers.Elements("certificate"));
        Assert.All(signers.Elements("certificate"), cert =>
        {
            Assert.Equal("false", (string?)cert.Attribute("allowUntrustedRoot"));
            Assert.Equal("SHA256", (string?)cert.Attribute("hashAlgorithm"));
            Assert.Matches("^[A-F0-9]{64}$", (string?)cert.Attribute("fingerprint") ?? "");
        });
    }

    [Fact]
    public void Release_and_promotion_keep_validation_before_any_publication()
    {
        string promote = Read("scripts/promote.ps1");
        string release = Read("scripts/release.ps1");
        string checks = Read("scripts/release-checks.ps1");
        Assert.DoesNotContain("SkipBuild", promote, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--no-verify", promote);
        Assert.DoesNotContain("-X theirs", promote);
        Assert.Contains("--match-head-commit $tested", promote);
        Assert.Contains("Invoke-VerifiedCandidate -Commit $tested", promote);
        Assert.True(promote.IndexOf("Invoke-VerifiedCandidate -Commit $tested", StringComparison.Ordinal) <
                    promote.IndexOf("Invoke-CheckedGit push", StringComparison.Ordinal));
        Assert.DoesNotContain("release delete", release, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--clobber", release);
        Assert.Contains("Assert-UploadedAssets", release);
        Assert.Contains("Assert-TagAvailable", release);
        Assert.Contains("Invoke-VerifiedCandidate", release);
        Assert.True(release.IndexOf("Invoke-VerifiedCandidate", StringComparison.Ordinal) <
                    release.IndexOf("$packager = Get-VerifiedPackager", StringComparison.Ordinal));
        Assert.Contains("Invoke-FullTestRun $results", checks);
        Assert.Contains("--locked-mode", checks);
        Assert.Contains("--include-transitive", checks);
        Assert.DoesNotContain("--filter", checks);
        Assert.DoesNotContain("/api/push", Read("scripts/promote-dashboard.ps1"));
    }

    [Fact]
    public void Release_never_packages_local_credentials()
    {
        var app = XDocument.Parse(Read("src/EveLens.Avalonia/EveLens.Avalonia.csproj"));
        var credentials = app.Descendants("None")
            .Single(x => ((string?)x.Attribute("Include"))?.EndsWith("esi-credentials.json", StringComparison.Ordinal) == true);
        Assert.Equal("Never", credentials.Element("CopyToPublishDirectory")?.Value);
        Assert.Contains("Debug", (string?)credentials.Attribute("Condition") ?? "");
    }

    [Fact]
    public void External_review_uses_only_trusted_policy_and_no_token_permissions()
    {
        var workflow = Read(".github/workflows/contribution-policy.yml");
        Assert.Contains("permissions: {}", workflow);
        Assert.Contains("git init --bare", workflow);
        Assert.Contains("git show \"$BASE:scripts/check-contribution.py\"", workflow);
        Assert.DoesNotContain("uses:", workflow);
        Assert.DoesNotContain("secrets.", workflow, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("git checkout", workflow);
        Assert.DoesNotContain("git switch", workflow);
    }
}
