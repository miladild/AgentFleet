using System.Text.Json;

namespace AgentFleet.Tests;

public sealed class ModelLabSourceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "model-lab-source-" + Guid.NewGuid().ToString("N"));
    private readonly string _checkout;
    private readonly string _settings;

    public ModelLabSourceTests()
    {
        _checkout = Path.Combine(_folder, "checkout");
        _settings = Path.Combine(_folder, "lab", "model-lab-settings.json");
        Directory.CreateDirectory(Path.Combine(_checkout, "scripts"));
        File.WriteAllText(Path.Combine(_checkout, "scripts", "Test-CandidateModel.ps1"), "# stub, never run in tests\n");
        Directory.CreateDirectory(Path.GetDirectoryName(_settings)!);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static ModelLabSource NoNetworkDrives(string settings) => new(settings, _ => false);

    [Theory]
    [InlineData(@"\\server\share\checkout")]
    [InlineData("//server/share/checkout")]
    [InlineData(@"\\?\C:\checkout")]
    public void A_network_share_is_refused_in_either_slash_form(string share)
    {
        ModelLabSource source = NoNetworkDrives(_settings);

        ModelLabException refused = Assert.Throws<ModelLabException>(() => source.Save(share));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("network share", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(_settings));
    }

    [Theory]
    [InlineData(@"scripts\fleet")]
    [InlineData("checkout")]
    [InlineData(@"..\checkout")]
    [InlineData(@"\checkout")]
    [InlineData("C:checkout")]
    public void A_relative_path_is_refused(string relative)
    {
        ModelLabSource source = NoNetworkDrives(_settings);

        ModelLabException refused = Assert.Throws<ModelLabException>(() => source.Save(relative));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("full path", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mapped_network_drive_is_refused()
    {
        string root = Path.GetPathRoot(_checkout)!;
        var source = new ModelLabSource(_settings, drive => string.Equals(drive, root, StringComparison.OrdinalIgnoreCase));

        ModelLabException refused = Assert.Throws<ModelLabException>(() => source.Save(_checkout));

        Assert.Equal(ModelLabFailure.Invalid, refused.Failure);
        Assert.Contains("mapped network drive", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_local_checkout_is_saved_and_its_lab_folder_is_the_settings_folder()
    {
        ModelLabSource source = NoNetworkDrives(_settings);

        ModelLabSourceSettings saved = source.Save(_checkout);

        Assert.Equal(Path.GetFullPath(_checkout), saved.SourceDir);
        Assert.Equal(Path.GetFullPath(_checkout), source.RequireSourceDir());
        Assert.Equal(Path.GetFullPath(Path.GetDirectoryName(_settings)!), source.LabFolder);
    }

    [Fact]
    public void A_saved_network_share_is_refused_when_it_is_read()
    {
        File.WriteAllText(_settings, JsonSerializer.Serialize(new ModelLabSourceSettings(@"\\server\share\checkout"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        ModelLabSource source = NoNetworkDrives(_settings);

        Assert.Equal(ModelLabFailure.Invalid, Assert.Throws<ModelLabException>(() => source.Read()).Failure);
        Assert.Equal(ModelLabFailure.Invalid, Assert.Throws<ModelLabException>(() => source.RequireSourceDir()).Failure);
    }

    [Fact]
    public void A_saved_folder_on_a_drive_that_became_a_network_drive_is_refused_when_it_is_read()
    {
        NoNetworkDrives(_settings).Save(_checkout);
        string root = Path.GetPathRoot(_checkout)!;
        var later = new ModelLabSource(_settings, drive => string.Equals(drive, root, StringComparison.OrdinalIgnoreCase));

        ModelLabException refused = Assert.Throws<ModelLabException>(() => later.Read());

        Assert.Contains("mapped network drive", refused.Message, StringComparison.Ordinal);
    }
}
