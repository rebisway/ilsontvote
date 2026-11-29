using System.Text.Json;
using IlsOntVote.Web.Mcp;

namespace IlsOntVote.Tests;

/// <summary>Contrôle des paramètres d'un appel MCP avant l'exécution de l'outil.</summary>
public class ControleAppelsTests
{
    private static readonly JsonElement Schema = JsonSerializer.Deserialize<JsonElement>(
        """
        {"type":"object","required":["type"],"properties":{
          "type":{"type":"string"},"text":{"type":["string","null"]},"page":{"type":"integer"},"final_votes_only":{"type":"boolean"}}}
        """);

    private static string? Verifier(string json) => ControleAppels.Verifier(Schema, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json));

    [Theory]
    [InlineData("""{"type":"law"}""")]
    [InlineData("""{"type":"law","text":null,"page":2,"final_votes_only":true}""")]
    [InlineData("""{"type":"law","page":"2"}""")]
    public void Appel_correct(string json) => Assert.Null(Verifier(json));

    [Theory]
    [InlineData("""{}""", "Missing required parameter: type.")]
    [InlineData("""{"type":" "}""", "Missing required parameter: type.")]
    [InlineData("""{"type":"law","autre":1}""", "Unknown parameter(s).")]
    [InlineData("""{"type":3}""", "Invalid value for 'type'")]
    [InlineData("""{"type":"law","page":"deux"}""", "Invalid value for 'page'")]
    [InlineData("""{"type":"law","page":99999999999}""", "Invalid value for 'page'")]
    [InlineData("""{"type":"law","final_votes_only":"oui"}""", "Invalid value for 'final_votes_only'")]
    public void Appel_refuse(string json, string debut) => Assert.StartsWith(debut, Verifier(json));
}
