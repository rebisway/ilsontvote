using System.Globalization;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace IlsOntVote.Web.Mcp;

/// <summary>
/// Contrôle des appels d'outils. Une demande invalide (robot, assistant qui devine) n'est pas une panne : le client reçoit la raison dans une
/// réponse <c>isError</c> et le journal garde une ligne d'information, sans pile d'appels. Seules les vraies pannes restent des erreurs.
/// </summary>
public static class ControleAppels
{
    /// <summary>Filtre placé devant tous les outils : contrôle le nom et les paramètres, puis convertit les refus de valeur.</summary>
    public static McpRequestFilter<CallToolRequestParams, CallToolResult> Filtre => suivant => async (requete, annulation) =>
    {
        var journal = requete.Services!.GetRequiredService<ILogger<McpOutils>>();
        // Ni le nom inconnu ni les valeurs ne sont journalisés : texte libre venu du client.
        if (requete.MatchedPrimitive is not McpServerTool outil)
        {
            journal.LogInformation("MCP : appel refusé (outil inconnu)");
            var noms = requete.Server.ServerOptions.ToolCollection?.Select(t => t.ProtocolTool.Name).Order() ?? Enumerable.Empty<string>();
            return Refus($"Unknown tool. Tools: {string.Join(", ", noms)}.");
        }

        var nom = outil.ProtocolTool.Name;
        if (Verifier(outil.ProtocolTool.InputSchema, requete.Params?.Arguments) is { } raison)
        {
            journal.LogInformation("MCP : appel refusé : outil {Outil} (paramètres)", nom);
            return Refus(raison);
        }

        try { return await suivant(requete, annulation); }
        // McpException = refus écrit par les outils pour une valeur qui dépend des données (type, pays, thème, date, identifiant).
        catch (McpException ex)
        {
            journal.LogInformation("MCP : appel refusé : outil {Outil} (valeur)", nom);
            return Refus(ex.Message);
        }
    };

    private static CallToolResult Refus(string message) => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };

    /// <summary>
    /// Compare les paramètres reçus au schéma de l'outil : noms connus, obligatoires présents, types lisibles.
    /// Rend le message destiné au client, ou null si tout est correct.
    /// </summary>
    public static string? Verifier(JsonElement schema, IEnumerable<KeyValuePair<string, JsonElement>>? arguments)
    {
        var recus = arguments?.ToDictionary(a => a.Key, a => a.Value) ?? [];
        var connus = schema.TryGetProperty("properties", out var p) ? p.EnumerateObject().ToDictionary(x => x.Name, x => x.Value) : [];

        // Un paramètre inconnu est refusé : l'ignorer ferait croire qu'il a été pris en compte.
        var inconnus = recus.Keys.Where(k => !connus.ContainsKey(k)).Count();
        if (inconnus > 0)
            return connus.Count == 0 ? "This tool takes no parameter." : $"Unknown parameter(s). Parameters: {string.Join(", ", connus.Keys)}.";

        if (schema.TryGetProperty("required", out var obligatoires))
            foreach (var o in obligatoires.EnumerateArray().Select(x => x.GetString()!))
                if (!recus.TryGetValue(o, out var v) || v.ValueKind == JsonValueKind.Null || (v.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetString())))
                    return $"Missing required parameter: {o}.";

        foreach (var (cle, valeur) in recus)
        {
            var types = Types(connus[cle]);
            if (types.Count > 0 && !types.Any(t => Convient(t, valeur)))
                return $"Invalid value for '{cle}': expected {string.Join(" or ", types.Where(t => t != "null"))}.";
        }
        return null;
    }

    /// <summary>« type » d'une propriété du schéma : une chaîne ou une liste (paramètre facultatif).</summary>
    private static IReadOnlyList<string> Types(JsonElement propriete) =>
        !propriete.TryGetProperty("type", out var t) ? []
        : t.ValueKind == JsonValueKind.Array ? [.. t.EnumerateArray().Select(x => x.GetString()!)]
        : [t.GetString()!];

    private static bool Convient(string type, JsonElement v) => type switch
    {
        "null" => v.ValueKind == JsonValueKind.Null,
        "string" => v.ValueKind == JsonValueKind.String,
        "boolean" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
        // Un nombre écrit entre guillemets est accepté par la désérialisation : certains clients en envoient.
        "integer" => v.ValueKind == JsonValueKind.Number ? v.TryGetInt32(out _)
            : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
        _ => true,
    };
}
