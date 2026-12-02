using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>Reads and writes a plan evidence value as its hyphenated word in a saved plan.</summary>
internal sealed class PlanEvidenceJsonConverter : JsonConverter<PlanEvidence>
{
    /// <summary>Reads the saved word back to its evidence value; an unknown word is a JSON error.</summary>
    public override PlanEvidence Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString() switch
        {
            "own-check-only" => PlanEvidence.OwnCheckOnly,
            "second-opinion-agreed" => PlanEvidence.SecondOpinionAgreed,
            _ => throw new JsonException("Unknown plan evidence value.")
        };

    /// <summary>Writes an evidence value as its saved word.</summary>
    public override void Write(Utf8JsonWriter writer, PlanEvidence value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            PlanEvidence.OwnCheckOnly => "own-check-only",
            PlanEvidence.SecondOpinionAgreed => "second-opinion-agreed",
            _ => throw new JsonException("Unknown plan evidence value.")
        });
}

/// <summary>As PlanEvidenceJsonConverter, but a missing or unknown word reads as null.</summary>
internal sealed class NullablePlanEvidenceJsonConverter : JsonConverter<PlanEvidence?>
{
    /// <summary>Reads the saved word, or null when the value is not a string or names no evidence level.</summary>
    public override PlanEvidence? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() switch
        {
            "own-check-only" => PlanEvidence.OwnCheckOnly,
            "second-opinion-agreed" => PlanEvidence.SecondOpinionAgreed,
            _ => null
        } : null;

    /// <summary>Writes the evidence value as its saved word, or null when there is none.</summary>
    public override void Write(Utf8JsonWriter writer, PlanEvidence? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(value.Value switch
        {
            PlanEvidence.OwnCheckOnly => "own-check-only",
            PlanEvidence.SecondOpinionAgreed => "second-opinion-agreed",
            _ => throw new JsonException("Unknown plan evidence value.")
        });
    }
}
