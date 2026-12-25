namespace AgentFleet.Tests;

/// <summary>What a reviewer is shown of a step's files: what the step changed, within the reviewer's own context window.</summary>
public sealed class ReviewMaterialTests
{
    private static string Lines(int count, string word = "line") => string.Join("\n", Enumerable.Range(1, count).Select(number => $"{word} {number}"));

    [Fact]
    public void A_file_that_fits_is_shown_whole()
    {
        string before = Lines(100);
        string now = before.Replace("line 50\n", "line 50\nnew line\n");

        ReviewMaterial material = ReviewMaterial.Fit([new ReviewFile("a.ts", now, before)], 10_000);

        Assert.Equal(now, Assert.Single(material.Shown).Text);
        Assert.Empty(material.LeftOut);
    }

    [Fact]
    public void A_file_that_does_not_fit_is_shown_by_what_the_step_changed_also_at_its_end()
    {
        string before = Lines(3000);
        string now = before + "\nopenDetailPanel();";

        string text = Assert.Single(ReviewMaterial.Fit([new ReviewFile("a.ts", now, before)], 5_000).Shown).Text;

        Assert.Contains("openDetailPanel();", text, StringComparison.Ordinal);
        Assert.Contains("[lines 1 to 2988: the step added nothing here]", text, StringComparison.Ordinal);
        Assert.True(text.Length < 1_000, $"{text.Length} characters");
    }

    [Fact]
    public void Lines_the_step_removed_are_named()
    {
        string before = Lines(3000);
        string now = before.Replace("line 1500\n", string.Empty);

        string text = Assert.Single(ReviewMaterial.Fit([new ReviewFile("a.ts", now, before)], 5_000).Shown).Text;

        Assert.Contains("[lines the step removed: line 1500]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_listed_file_that_the_step_left_alone_is_said_to_be_unchanged_when_there_is_no_room_for_it()
    {
        string content = Lines(500);

        ReviewMaterial material = ReviewMaterial.Fit([new ReviewFile("a.ts", content, content)], 1_000);

        Assert.StartsWith("[the step did not change this file", Assert.Single(material.Shown).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_files_never_take_more_than_the_budget_and_those_left_out_are_named()
    {
        ReviewFile[] files = [new("a.ts", Lines(300)), new("big.ts", Lines(800)), new("b.ts", Lines(100))];

        ReviewMaterial material = ReviewMaterial.Fit(files, 5_000);

        Assert.Equal(["a.ts", "b.ts"], material.Shown.Select(file => file.Path));
        Assert.Equal(["big.ts"], material.LeftOut);
        Assert.True(material.Shown.Sum(file => file.Text.Length) <= 5_000);
    }

    [Theory]
    [InlineData(16_384, 5_000, 11_720)]
    [InlineData(24_576, 5_000, 32_200)]
    [InlineData(65_536, 5_000, StepReview.MaxCharactersInTotal)]
    [InlineData(8_192, 5_000, 0)]
    [InlineData(null, 5_000, StepReview.MaxCharactersInTotal)]
    public void The_budget_leaves_room_for_the_answer_and_for_what_comes_with_the_prompt(int? window, int prompt, int expected) =>
        Assert.Equal(expected, StepReview.FileBudget(window, prompt));
}
