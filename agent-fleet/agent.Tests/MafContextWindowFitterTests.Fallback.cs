#pragma warning disable MAAI001

using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class MafContextWindowFitterTests
{
    // Fallback seam tests using CompactAsyncOverride.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fallback_seam_injected_exception_triggers_fallback(bool collapse)
    {
        var warnings = new ContextWindowTestHelper.CollectingLogger();
        var fitter = new MafContextWindowFitter(collapse, warnings)
        {
            CompactAsyncOverride = (_, _, _, _) => throw new InvalidOperationException("boom")
        };
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);
        var classic = ClassicContextWindowFitter.Instance;

        // Call FitAsync twice
        IReadOnlyList<ChatMessage> result1 = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
        IReadOnlyList<ChatMessage> result2 = await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);

        // Check fallback count
        Assert.Equal(2, fitter.FallbackCount);

        // Check exactly one warning
        Assert.Single(warnings.Warnings);

        // Check results match ClassicContextWindowFitter
        IReadOnlyList<ChatMessage> classicResult = await classic.FitAsync(input, null, 20_000, 1.0, CancellationToken.None);
        var result1Sigs = result1.Select(ContextWindowTestHelper.Signature).ToList();
        var result2Sigs = result2.Select(ContextWindowTestHelper.Signature).ToList();
        var classicSigs = classicResult.Select(ContextWindowTestHelper.Signature).ToList();

        Assert.Equal(classicSigs, result1Sigs);
        Assert.Equal(classicSigs, result2Sigs);
        Assert.NotSame(result1, input);
        Assert.NotSame(result2, input);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fallback_seam_cancellation_not_caught(bool collapse)
    {
        var warnings = new ContextWindowTestHelper.CollectingLogger();
        var fitter = new MafContextWindowFitter(collapse, warnings)
        {
            CompactAsyncOverride = (_, _, _, _) => throw new OperationCanceledException()
        };
        List<ChatMessage> input = ContextWindowTestHelper.BuildConversation(35);

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await fitter.FitAsync(input, null, 20_000, 1.0, CancellationToken.None));

        Assert.Equal(0, fitter.FallbackCount);
    }
}
