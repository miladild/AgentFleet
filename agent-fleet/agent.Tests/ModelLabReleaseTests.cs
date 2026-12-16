using System.Net;

namespace AgentFleet.Tests;

public sealed class ModelLabReleaseTests
{
    private static PyPiReleases Lookup(FakePyPi pypi) => new(new HttpClient(pypi));

    [Fact]
    public async Task The_newest_plain_unyanked_unsloth_and_the_zoo_its_release_requires_are_chosen()
    {
        var pypi = new FakePyPi
        {
            Pages =
            {
                ["unsloth/json"] = FakePyPi.Releases(("2026.12.8", false), ("2026.12.9", false), ("2026.12.10rc1", false), ("2026.12.11", true)),
                ["unsloth/2026.12.9/json"] = FakePyPi.Requirements("unsloth_zoo>=2026.12.7", "torch>=2.4; extra == 'cuda'"),
                ["unsloth_zoo/json"] = FakePyPi.Releases(("2026.12.6", false), ("2026.12.7", false), ("2026.12.8", false), ("2026.12.9rc1", false)),
            },
        };

        RuntimeReleases releases = await Lookup(pypi).LatestAsync(CancellationToken.None);

        Assert.Equal(new RuntimeReleases("2026.12.9", "2026.12.8"), releases);
    }

    [Fact]
    public async Task An_exact_zoo_pin_in_the_requirement_is_taken_even_when_a_newer_zoo_exists()
    {
        var pypi = new FakePyPi
        {
            Pages =
            {
                ["unsloth/json"] = FakePyPi.Releases(("2026.12.9", false)),
                ["unsloth/2026.12.9/json"] = FakePyPi.Requirements("unsloth_zoo==2026.12.7"),
                ["unsloth_zoo/json"] = FakePyPi.Releases(("2026.12.7", false), ("2026.12.8", false)),
            },
        };

        RuntimeReleases releases = await Lookup(pypi).LatestAsync(CancellationToken.None);

        Assert.Equal("2026.12.7", releases.UnslothZoo);
    }

    [Fact]
    public async Task A_release_without_an_unsloth_zoo_requirement_takes_the_newest_zoo()
    {
        var pypi = new FakePyPi
        {
            Pages =
            {
                ["unsloth/json"] = FakePyPi.Releases(("2026.12.9", false)),
                ["unsloth/2026.12.9/json"] = FakePyPi.Requirements("torch>=2.4"),
                ["unsloth_zoo/json"] = FakePyPi.Releases(("2026.12.7", false), ("2026.12.8", false)),
            },
        };

        RuntimeReleases releases = await Lookup(pypi).LatestAsync(CancellationToken.None);

        Assert.Equal("2026.12.8", releases.UnslothZoo);
    }

    [Fact]
    public async Task A_requirement_in_a_form_the_lab_does_not_read_is_refused_rather_than_guessed()
    {
        var pypi = new FakePyPi
        {
            Pages =
            {
                ["unsloth/json"] = FakePyPi.Releases(("2026.12.9", false)),
                ["unsloth/2026.12.9/json"] = FakePyPi.Requirements("unsloth_zoo~=2026.12"),
                ["unsloth_zoo/json"] = FakePyPi.Releases(("2026.12.8", false)),
            },
        };

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Lookup(pypi).LatestAsync(CancellationToken.None));

        Assert.Equal(ModelLabFailure.Upstream, failure.Failure);
        Assert.Contains("could not be read", failure.Message);
    }

    [Fact]
    public async Task A_release_whose_files_are_all_yanked_is_not_offered()
    {
        var pypi = new FakePyPi
        {
            Pages =
            {
                ["unsloth/json"] = FakePyPi.Releases(("2026.12.9", false), ("2026.12.10", true)),
                ["unsloth/2026.12.9/json"] = FakePyPi.Requirements("unsloth_zoo>=2026.12.7"),
                ["unsloth_zoo/json"] = FakePyPi.Releases(("2026.12.7", false)),
            },
        };

        RuntimeReleases releases = await Lookup(pypi).LatestAsync(CancellationToken.None);

        Assert.Equal("2026.12.9", releases.Unsloth);
    }

    [Fact]
    public async Task An_error_answer_from_PyPI_is_reported_with_its_status()
    {
        var pypi = new FakePyPi();

        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() => Lookup(pypi).LatestAsync(CancellationToken.None));

        Assert.Equal(ModelLabFailure.Upstream, failure.Failure);
        Assert.Contains(((int)HttpStatusCode.NotFound).ToString(), failure.Message);
    }

    [Fact]
    public async Task Offline_the_lookup_says_so_in_plain_words()
    {
        ModelLabException failure = await Assert.ThrowsAsync<ModelLabException>(() =>
            Lookup(new FakePyPi { Offline = true }).LatestAsync(CancellationToken.None));

        Assert.Equal("Could not reach PyPI to look for updates. Check the internet connection and try again.", failure.Message);
    }

    [Theory]
    [InlineData("2026.12.9", "2026.12.10", -1)]
    [InlineData("2026.12.10", "2026.12.9", 1)]
    [InlineData("2026.12", "2026.12.0", 0)]
    [InlineData("2026.12.9", "2026.12.9", 0)]
    public void Versions_are_ordered_part_by_part_as_numbers(string left, string right, int sign)
    {
        Assert.Equal(sign, Math.Sign(ReleaseVersions.Compare(left, right)));
    }

    [Theory]
    [InlineData("2026.12.9", true)]
    [InlineData("1", true)]
    [InlineData("2026.12.10rc1", false)]
    [InlineData("2026.12.9.post1", false)]
    [InlineData("2026.12.9; touch /tmp/x", false)]
    [InlineData("../venv", false)]
    [InlineData("", false)]
    [InlineData("1234567890", false)]
    [InlineData(null, false)]
    public void Only_plain_release_numbers_are_plain(string? text, bool plain)
    {
        Assert.Equal(plain, ReleaseVersions.IsPlain(text));
    }

    [Theory]
    [InlineData(">=", "2026.12.7", true)]
    [InlineData(">=", "2026.12.8", false)]
    [InlineData("==", "2026.12.7", true)]
    [InlineData("!=", "2026.12.7", false)]
    [InlineData("<", "2026.12.8", true)]
    [InlineData("~=", "2026.12.7", false)]
    public void A_version_meets_a_bound_by_its_operator(string op, string bound, bool met)
    {
        Assert.Equal(met, ReleaseVersions.Satisfies("2026.12.7", op, bound));
    }
}
