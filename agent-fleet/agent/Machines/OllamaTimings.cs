using OllamaSharp.Models.Chat;

namespace AgentFleet;

/// <summary>
/// One model call: tokens and seconds, split into reading the prompt and writing the answer. Ollama reports all of it at the end
/// of its reply (see OllamaTimings). An OpenAI-compatible engine reports token counts only, so the fleet fills the seconds from
/// what it measured itself (see EngineCallTimingChatClient).
/// </summary>
/// <param name="PromptTokens">The tokens in the prompt.</param>
/// <param name="PromptEvalSeconds">The time spent reading the prompt.</param>
/// <param name="EvalTokens">The tokens in the answer.</param>
/// <param name="EvalSeconds">The time spent writing the answer.</param>
/// <param name="LoadSeconds">The time spent loading the model.</param>
/// <param name="TotalSeconds">The whole call.</param>
/// <param name="CachedPromptTokens">How many of the prompt's tokens the engine said it already had in its cache; 0 when it says nothing.</param>
internal readonly record struct OllamaCallTiming(long PromptTokens, double PromptEvalSeconds, long EvalTokens, double EvalSeconds, double LoadSeconds,
    double TotalSeconds, long CachedPromptTokens = 0);

/// <summary>Reads the timings out of an Ollama reply.</summary>
internal static class OllamaTimings
{
    private const double NanosecondsPerSecond = 1_000_000_000d;

    /// <summary>The timings in an Ollama reply (the raw object of a chat response or of its last streamed update), or null for anything else.</summary>
    public static OllamaCallTiming? From(object? raw) => raw is ChatDoneResponseStream done
        ? new OllamaCallTiming(done.PromptEvalCount, done.PromptEvalDuration / NanosecondsPerSecond, done.EvalCount, done.EvalDuration / NanosecondsPerSecond,
            done.LoadDuration / NanosecondsPerSecond, done.TotalDuration / NanosecondsPerSecond)
        : null;
}
