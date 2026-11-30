using System.Text.Json;

namespace IlsOntVote.Web.Mcp;

/// <summary>
/// Contrôle des messages JSON-RPC avant la bibliothèque MCP. Constat : <c>initialize</c> avec des paramètres incomplets provoquait une
/// erreur 500, et <c>tools/call</c> sans nom une « erreur interne » muette. Une version de protocole non prise en charge
/// levait aussi une exception. Le client reçoit désormais un code d'erreur et la raison.
/// Le JSON illisible et l'enveloppe invalide sont déjà refusés correctement par la bibliothèque.
/// </summary>
public static class ControleMessages
{
    /// <summary>Code JSON-RPC « paramètres invalides ».</summary>
    private const int ParametresInvalides = -32602;

    /// <summary>
    /// Versions acceptées par <c>initialize</c> dans la bibliothèque (2.4.0) ; toute autre y levait une exception journalisée.
    /// À revoir à chaque mise à jour de la bibliothèque : une version absente d'ici est refusée.
    /// </summary>
    private static readonly string[] Versions = ["2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"];
    /// <summary>Code de la bibliothèque pour une version refusée, conservé (avec la liste) : le client peut en proposer une autre.</summary>
    private const int VersionRefusee = -32022;

    /// <summary>Code JSON-RPC « méthode inconnue ».</summary>
    private const int MethodeInconnue = -32601;
    /// <summary>
    /// Méthodes transmises à la bibliothèque. Toute autre (<c>prompts/list</c>, <c>resources/list</c>… demandées par des robots) produisait
    /// deux avertissements. À compléter si le serveur offre un jour autre chose que des outils.
    /// </summary>
    private static readonly string[] Methodes =
        ["initialize", "ping", "tools/list", "tools/call", "logging/setLevel", "server/discover", "subscriptions/listen"];

    /// <summary>Refus à renvoyer au client.</summary>
    public sealed record Refus(string Message, int Code = ParametresInvalides, object? Data = null);

    public static async Task Middleware(HttpContext ctx, RequestDelegate suite)
    {
        if (!HttpMethods.IsPost(ctx.Request.Method)) { await suite(ctx); return; }

        // Corps lu ici puis rembobiné pour la bibliothèque.
        ctx.Request.EnableBuffering();
        JsonElement id = default;
        Refus? refus = null;
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            refus = Verifier(doc.RootElement);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id", out var v)) id = v.Clone();
        }
        catch (JsonException) { }   // illisible : laissé à la bibliothèque
        ctx.Request.Body.Position = 0;

        if (refus is null)
        {
            // Filet : un champ plus profond mal typé échappe au contrôle et fait échouer la désérialisation dans la bibliothèque.
            try { await suite(ctx); return; }
            catch (JsonException) when (!ctx.Response.HasStarted) { refus = new("Invalid params."); }
        }

        // Sans le contenu reçu : texte libre venu du client.
        ctx.RequestServices.GetRequiredService<ILogger<McpOutils>>().LogInformation("MCP : message refusé ({Motif})",
            refus.Code switch { VersionRefusee => "version du protocole", MethodeInconnue => "méthode inconnue", _ => "paramètres" });
        // Version ou méthode refusée : 200, comme la bibliothèque.
        ctx.Response.StatusCode = refus.Code == ParametresInvalides ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK;
        var erreur = new Dictionary<string, object> { ["code"] = refus.Code, ["message"] = refus.Message };
        if (refus.Data is not null) erreur["data"] = refus.Data;
        await ctx.Response.WriteAsJsonAsync(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.ValueKind is JsonValueKind.String or JsonValueKind.Number ? id : null,
            ["error"] = erreur,
        }, ctx.RequestAborted);
    }

    /// <summary>
    /// Vérifie la méthode et les paramètres d'une requête (message avec <c>method</c> et <c>id</c>). Rend le refus, ou null si le message peut
    /// être transmis.
    /// </summary>
    public static Refus? Verifier(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("id", out _)
            || !message.TryGetProperty("method", out var m) || m.ValueKind != JsonValueKind.String) return null;

        if (!Methodes.Contains(m.GetString())) return new("Method not found. This server only offers tools.", MethodeInconnue);

        var present = message.TryGetProperty("params", out var p) && p.ValueKind != JsonValueKind.Null;
        if (present && p.ValueKind != JsonValueKind.Object) return new("Invalid params: expected an object.");

        switch (m.GetString())
        {
            // Sans « params », la bibliothèque répond normalement : seul un objet incomplet pose problème.
            case "initialize" when present:
                if (!(A(p, "protocolVersion", JsonValueKind.String) && A(p, "capabilities", JsonValueKind.Object)
                    && A(p, "clientInfo", JsonValueKind.Object) && p.GetProperty("clientInfo") is var c
                    && A(c, "name", JsonValueKind.String) && A(c, "version", JsonValueKind.String)))
                    return new("Invalid params: initialize requires protocolVersion (string), capabilities (object) and clientInfo (name, version).");
                var version = p.GetProperty("protocolVersion").GetString()!;
                return Versions.Contains(version) ? null
                    : new($"Protocol version '{version}' is not available through the initialize handshake.", VersionRefusee,
                        new { supported = Versions, requested = version });
            case "logging/setLevel":
                return present && A(p, "level", JsonValueKind.String) ? null : new("Invalid params: logging/setLevel requires level (string).");
            case "tools/call":
                if (!present || !A(p, "name", JsonValueKind.String)) return new("Invalid params: tools/call requires name (string).");
                return p.TryGetProperty("arguments", out var a) && a.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)
                    ? new Refus("Invalid params: arguments must be an object.")
                    : null;
            default:
                return null;
        }
    }

    private static bool A(JsonElement objet, string nom, JsonValueKind genre) => objet.TryGetProperty(nom, out var v) && v.ValueKind == genre;
}
