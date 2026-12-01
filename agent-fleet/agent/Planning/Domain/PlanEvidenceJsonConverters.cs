using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentFleet;

internal sealed class PlanEvidenceJsonConverter : JsonConverter<PlanEvidence>
{
    public override PlanEvidence Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString() switch
        {
            "own-check-only" => PlanEvidence.OwnCheckOnly,
            "second-opinion-agreed" => PlanEvidence.SecondOpinionAgreed,
            _ => throw new JsonException("Unknown plan evidence value.")
        };

    public override void Write(Utf8JsonWriter writer, PlanEvidence value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            PlanEvidence.OwnCheckOnly => "own-check-only",
            PlanEvidence.SecondOpinionAgreed => "second-opinion-agreed",
            _ => throw new JsonException("Unknown plan evidence value.")
        });
}

internal sealed class NullablePlanEvidenceJsonConverter : JsonConverter<PlanEvidence?>
{
    public override PlanEvidence? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? reader.GetString() switch
        {
            "own-check-only" => PlanEvidence.OwnCheckOnly,
            "second-opinion-agreed" => PlanEvidence.SecondOpinionAgreed,
            _ => null
        } : null;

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
