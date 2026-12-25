namespace AgentFleet.Tests;

// The park causes as the run log writes them: each word, and whether a step parked for it is retried automatically.
public sealed class ParkCauseTests
{
    [Theory]
    [InlineData("no-tests-ran", false)]
    [InlineData("no-change", true)]
    [InlineData("review", true)]
    [InlineData("test-suspect", true)]
    [InlineData("check-kept-failing", true)]
    [InlineData("working-time", true)]
    [InlineData("environment", false)]
    [InlineData("unknown-failure", false)]
    [InlineData("check", false)]
    [InlineData("no-model-call", false)]
    [InlineData("hub-unavailable", false)]
    public void Each_named_cause_keeps_its_word_and_its_retry_rule(string text, bool retryable)
    {
        ParkCause cause = ParkCause.From(text);

        Assert.Equal(text, cause.Text);
        Assert.Equal(retryable, cause.Retryable);
        Assert.Equal(text, cause.ToString());
    }

    [Fact]
    public void The_named_values_have_the_words_and_retry_rules_the_runner_uses()
    {
        Assert.Equal("no-tests-ran", ParkCause.NoTestsRan.Text);
        Assert.Equal("no-change", ParkCause.NoChange.Text);
        Assert.Equal("review", ParkCause.Review.Text);
        Assert.Equal("test-suspect", ParkCause.TestSuspect.Text);
        Assert.Equal("check-kept-failing", ParkCause.CheckKeptFailing.Text);
        Assert.Equal("working-time", ParkCause.WorkingTime.Text);
        Assert.Equal("environment", ParkCause.EnvironmentIssue.Text);
        Assert.Equal("unknown-failure", ParkCause.UnknownFailure.Text);
        Assert.Equal("check", ParkCause.Check.Text);
        Assert.Equal("no-model-call", ParkCause.NoModelCall.Text);

        Assert.False(ParkCause.NoTestsRan.Retryable);
        Assert.True(ParkCause.NoChange.Retryable);
        Assert.True(ParkCause.Review.Retryable);
        Assert.True(ParkCause.TestSuspect.Retryable);
        Assert.True(ParkCause.CheckKeptFailing.Retryable);
        Assert.True(ParkCause.WorkingTime.Retryable);
        Assert.False(ParkCause.EnvironmentIssue.Retryable);
        Assert.False(ParkCause.UnknownFailure.Retryable);
        Assert.False(ParkCause.Check.Retryable);
        Assert.False(ParkCause.NoModelCall.Retryable);
    }

    [Theory]
    [InlineData("no-progress")]
    [InlineData("worker-unavailable")]
    [InlineData("Check-Kept-Failing")]
    [InlineData("")]
    public void A_word_no_named_cause_has_is_kept_as_it_is_and_is_not_retryable(string text)
    {
        ParkCause cause = ParkCause.From(text);

        Assert.Equal(text, cause.Text);
        Assert.False(cause.Retryable);
    }

    [Fact]
    public void A_saved_word_maps_to_the_named_value_and_a_longer_word_does_not()
    {
        Assert.Equal(ParkCause.NoChange, ParkCause.From("no-change"));
        Assert.NotEqual(ParkCause.NoChange, ParkCause.From("no-change-later"));
    }
}
