using System.Text.Json;
using IlsOntVote.Web.Mcp;

namespace IlsOntVote.Tests;

/// <summary>Contrôle des messages JSON-RPC avant la bibliothèque MCP.</summary>
public class ControleMessagesTests
{
    private static ControleMessages.Refus? Verifier(string json) => ControleMessages.Verifier(JsonSerializer.Deserialize<JsonElement>(json));

    [Theory]
    [InlineData("""{"id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""")]
    [InlineData("""{"id":1,"method":"initialize"}""")]
    [InlineData("""{"id":1,"method":"tools/call","params":{"name":"search","arguments":null}}""")]
    [InlineData("""{"method":"notifications/initialized"}""")]
    [InlineData("""[]""")]
    [InlineData("""{"id":1,"method":"server/discover","params":{}}""")]
    public void Message_transmis(string json) => Assert.Null(Verifier(json));

    [Theory]
    [InlineData("""{"id":1,"method":"initialize","params":{}}""")]
    [InlineData("""{"id":1,"method":"initialize","params":{"protocolVersion":1,"capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""")]
    [InlineData("""{"id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{}}}""")]
    [InlineData("""{"id":1,"method":"tools/list","params":"x"}""")]
    [InlineData("""{"id":1,"method":"tools/call"}""")]
    [InlineData("""{"id":1,"method":"tools/call","params":{"name":3}}""")]
    [InlineData("""{"id":1,"method":"tools/call","params":{"name":"search","arguments":[]}}""")]
    public void Message_refuse(string json) => Assert.StartsWith("Invalid params", Verifier(json)?.Message);

    [Theory]
    [InlineData("prompts/list")]
    [InlineData("resources/list")]
    public void Methode_inconnue(string methode) => Assert.Equal(-32601, Verifier($$"""{"id":1,"method":"{{methode}}"}""")?.Code);

    [Fact]
    public void Version_non_prise_en_charge() => Assert.Equal(-32022,
        Verifier("""{"id":1,"method":"initialize","params":{"protocolVersion":"2026-07-28","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""")?.Code);
}
