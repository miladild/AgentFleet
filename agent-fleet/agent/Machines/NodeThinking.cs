using System.ClientModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OllamaSharp;
using OllamaChatRequest = OllamaSharp.Models.Chat.ChatRequest;
using OpenAI;

namespace AgentFleet;

/// <summary>
/// The chat client for one machine. Ollama machines are spoken to through Ollama's native API, because that is the only
/// way to choose how much conversation the model sees: its OpenAI-compatible endpoint ignores num_ctx, and Ollama's
/// default of 4096 tokens is less than the fleet's instructions and tool list alone (measured: about 7000 tokens for a
/// plain "hello"). Ollama then silently drops the start of the request, and a plan step's model loses its task.
/// </summary>
internal static class NodeThinking
{
    /// <summary>A model that thinks first is told not to.</summary>
    public const string Off = "off";

    /// <summary>The model's own behaviour.</summary>
    public const string Model = "model";

    public static string Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? Off : value.Trim().ToLowerInvariant();
}
