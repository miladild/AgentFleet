using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet.Tests;

public sealed class EngineCatalogueTests
{
    private static readonly EngineGpu NewCard = new("Card", 24, new Version(581, 10), new Version(8, 9));

    private static EngineFacts Facts(string output, bool windows = false) => EngineFacts.Parse(windows, output);

    [Fact]
    public void Every_file_is_pinned_by_address_hash_and_size()
    {
        Assert.All(EngineCatalogue.Packages, package =>
        {
            Assert.NotEmpty(package.Files);
            Assert.All(package.Files, file =>
            {
                Assert.StartsWith("https://github.com/", file.Url, StringComparison.Ordinal);
                Assert.DoesNotContain("latest", file.Url, StringComparison.Ordinal);
                Assert.Matches("^[0-9a-f]{64}$", file.Sha256);
                Assert.True(file.Bytes > 1_000_000);
                // The names go into scripts, so they must hold nothing a shell would read as more than a name.
                Assert.Matches("^[A-Za-z0-9._-]+$", file.Name);
            });
        });
    }

    [Theory]
    [InlineData("581.10", "8.9", true, "windows-x86_64-cuda-cuda13")]
    [InlineData("580.65", "7.5", false, "linux-x86_64-cuda-cuda13")]
    [InlineData("581.10", "6.1", true, "windows-x86_64-cuda-cuda12")]
    [InlineData("576.02", "8.6", true, "windows-x86_64-cuda-cuda12")]
    [InlineData("575.51", "8.6", false, "linux-x86_64-cuda-cuda12")]
    [InlineData("575.51", "8.6", true, null)]
    [InlineData("581.10", "5.2", true, null)]
    public void Strata_gets_the_engine_files_of_the_card_and_driver(string driver, string capability, bool windows, string? expected)
    {
        EnginePackage? package = EngineCatalogue.PackageFor("strata", windows, new EngineGpu("Card", 12, Version.Parse(driver), Version.Parse(capability)));

        Assert.Equal(expected is null ? null : 2, package?.Files.Count(file => file.Name.Contains(expected!, StringComparison.Ordinal)));
    }

    [Fact]
    public void Junie_and_a_machine_without_a_card_have_no_package()
    {
        Assert.Null(EngineCatalogue.PackageFor("junie", true, NewCard));
        Assert.Null(EngineCatalogue.PackageFor("strata", true, null));
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("linux")]
    public void The_manual_steps_name_every_file_with_its_hash(string os)
    {
        foreach (string engine in new[] { "strata", "magnitude", "ollama" })
        {
            string steps = string.Join('\n', EngineCatalogue.ManualSteps(engine, os, NewCard));
            Assert.All(EngineCatalogue.PackageFor(engine, os == "windows", NewCard)!.Files, file =>
            {
                Assert.Contains(file.Url, steps, StringComparison.Ordinal);
                Assert.Contains(file.Sha256, steps, StringComparison.Ordinal);
            });
        }

        Assert.Single(EngineCatalogue.ManualSteps("ollama", "unknown", null));
    }

    [Fact]
    public void The_check_output_is_read_and_odd_versions_are_dropped()
    {
        EngineFacts facts = Facts("""
            arch=AMD64
            free=100
            ram=34359738368
            gpu=Small, 4096, 581.10, 8.9
            gpu=Big, 24576, 581.10, 8.9
            gpu=[N/A]
            found.ollama=0.40.25
            found.magnitude=<b>1.2.3</b>
            fleet.strata=installed 0.2.41
            fleet.ollama=installing
            """, windows: true);

        Assert.True(facts.X64);
        Assert.Equal(32, facts.RamGb);
        Assert.Equal("Big", facts.Gpu!.Name);
        Assert.Equal("0.40.25", facts.Found["ollama"].Version);
        Assert.Null(facts.Found["magnitude"].Version);
        Assert.Equal("0.2.41", Assert.Single(facts.FleetInstalled).Value);
    }

    [Theory]
    [InlineData("strata", EngineInstallFixture.FakeShells.GoodLinux, "fits")]
    [InlineData("junie", EngineInstallFixture.FakeShells.GoodLinux, "unknown")]
    [InlineData("ollama", "arch=aarch64\nfree=500000000000\nzstd=yes", "blocked")]
    [InlineData("ollama", "arch=x86_64\nfree=500000000000\ngpu=Card, 24576, 581.10, 8.9", "blocked")]
    [InlineData("ollama", "arch=x86_64\nfree=1000000000\nzstd=yes", "blocked")]
    [InlineData("ollama", "arch=x86_64\nfree=500000000000\nzstd=yes", "warning")]
    [InlineData("magnitude", "arch=x86_64\ngpu=Card, 24576, 581.10, 8.9", "warning")]
    [InlineData("magnitude", "arch=x86_64\nfree=500000000000\ngpu=Card, 4096, 581.10, 8.9", "warning")]
    [InlineData("strata", "arch=x86_64\nfree=500000000000", "blocked")]
    [InlineData("strata", "arch=x86_64\nfree=500000000000\ngpu=Card, 24576, 470.10, 8.9", "blocked")]
    public void The_fit_follows_the_hardware(string engine, string output, string expected)
    {
        EngineFit fit = EngineFit.Check(engine, Facts(output));

        Assert.Equal(expected, fit.Word);
        Assert.Equal(expected == "fits", fit.Reason is null);
    }

    [Fact]
    public void The_disk_space_does_not_count_for_an_engine_that_is_there() =>
        Assert.Equal("fits", EngineFit.Check("magnitude", Facts("arch=x86_64\nfree=1\nram=68719476736\ngpu=Card, 24576, 581.10, 8.9"), installed: true).Word);

    [Fact]
    public void Every_script_fits_in_one_command_line_and_leaves_the_system_alone()
    {
        Regex forbidden = new("netsh|Firewall|MpPreference|schtasks|sudo|systemctl|New-Service|Invoke-Expression|\\biex\\b|\\bcurl\\b|\\bwget\\b|Invoke-WebRequest|\\bserve\\b|SetEnvironmentVariable|RunAs", RegexOptions.IgnoreCase);
        foreach (bool windows in new[] { true, false })
        {
            EngineScripts scripts = EngineScripts.For(windows);
            List<string> all = [scripts.Facts()];
            foreach (EnginePackage package in EngineCatalogue.Packages.Where(package => package.Files[0].Name.Contains("windows", StringComparison.Ordinal) == windows))
            {
                all.AddRange([scripts.Prepare(package.Engine), scripts.ClearUnfinished(package.Engine), scripts.Uninstall(package.Engine)]);
                all.AddRange(scripts.Install(package).Select(step => step.Script));
            }

            Assert.All(all, script =>
            {
                Assert.DoesNotMatch(forbidden, script);
                Assert.DoesNotContain("{{", script, StringComparison.Ordinal);
                Assert.True(!windows || EngineShellFactory.Encode(script).Length < 8000, $"{EngineShellFactory.Encode(script).Length} characters: {script}");
            });
        }
    }

    [Fact]
    public async Task A_download_with_the_pinned_hash_is_kept_and_reports_its_progress()
    {
        using var folder = new ScratchFolder("engine-download-");
        long seen = 0;

        string path = await Downloader("good").DownloadAsync(FileOf("good"), folder, bytes => seen = bytes, CancellationToken.None);

        Assert.Equal("good", File.ReadAllText(path));
        Assert.Equal(4, seen);
    }

    [Theory]
    [InlineData("evil")]
    [InlineData("go")]
    [InlineData("good and more")]
    public async Task Another_file_than_the_pinned_one_is_deleted(string served)
    {
        using var folder = new ScratchFolder("engine-download-");

        await Assert.ThrowsAsync<EngineInstallException>(() => Downloader(served).DownloadAsync(FileOf("good"), folder, _ => { }, CancellationToken.None));

        Assert.Empty(Directory.GetFiles(folder));
    }

    private static EngineFile FileOf(string text) =>
        new("https://example.invalid/file.zip", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))), text.Length);

    private static EngineDownloader Downloader(string served) =>
        new(TestHttpClientFactory.Shared(new ReplyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(served) })));
}
