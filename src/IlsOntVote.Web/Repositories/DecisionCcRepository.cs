using Dapper;
using IlsOntVote.Web.Data;
using IlsOntVote.Web.Models;

namespace IlsOntVote.Web.Repositories;

/// <summary>Une décision du Conseil constitutionnel telle qu'affichée.</summary>
public sealed class DecisionCc
{
    public string Id { get; set; } = "";
    /// <summary>DC (loi avant promulgation) ou QPC (loi en vigueur).</summary>
    public string Nature { get; set; } = "";
    public string Numero { get; set; } = "";
    public DateTime DateDecision { get; set; }
    public string? Titre { get; set; }
    public string? Solution { get; set; }
    public string Url { get; set; } = "";
    public string? LoiTitre { get; set; }
    /// <summary>QPC : disposition contestée, extraite mot pour mot de la décision.</summary>
    public string? Disposition { get; set; }
    /// <summary>Fiche de la loi sur le site, quand le numéro de décision y correspond ; null sinon.</summary>
    public string? TexteId { get; set; }
    /// <summary>Traductions AUTOMATIQUES dans la langue de la page ; null en français, sans modèle ou pas encore traduit.</summary>
    public string? TitreTraduit { get; set; }
    public string? LoiTraduite { get; set; }
    public string? SolutionTraduite { get; set; }
}

/// <summary>Décisions du Conseil constitutionnel (table <c>decisions_cc</c>, tâche « conseil_constitutionnel »).</summary>
public interface IDecisionCcRepository
{
    Task<Resultats<DecisionCc>> ListerAsync(string? recherche, string? nature, string? solution, DateTime? du, DateTime? au, string tri, bool decroissant, int page, int parPage, string langue);
    /// <summary>Solutions présentes (valeur publiée et sa traduction automatique), les plus fréquentes d'abord (liste du filtre).</summary>
    Task<IReadOnlyList<(string Valeur, string? Traduite)>> SolutionsAsync(string langue);
}

public sealed class DecisionCcRepository(DapperContext db) : IDecisionCcRepository
{
    /// <summary>Clés de tri autorisées -> expression SQL.</summary>
    public static readonly IReadOnlyDictionary<string, string> Tris = new Dictionary<string, string>
    {
        ["date"] = "d.date_decision",
        ["numero"] = "d.numero",
        ["type"] = "d.nature",
        ["titre"] = "COALESCE(d.titre, d.loi_titre)",
        ["solution"] = "d.solution",
    };

    public async Task<Resultats<DecisionCc>> ListerAsync(string? recherche, string? nature, string? solution, DateTime? du, DateTime? au, string tri, bool decroissant, int page, int parPage, string langue)
    {
        using var cx = db.CreateConnection();
        page = Math.Max(1, page);
        // La recherche porte sur le numéro, la loi et la disposition, PAS sur les titres des QPC : ils nomment le requérant.
        var filtre = """
            (@nature::text IS NULL OR d.nature = @nature)
            AND (@solution::text IS NULL OR d.solution = @solution)
            AND recherche_norm(concat_ws(' ', d.numero, d.loi_titre, d.disposition, regexp_replace(COALESCE(d.titre, ''), '^[^\[]*\[', ''))) ILIKE ALL (@mots)
            """;
        // Bornes de date ajoutées seulement si elles existent (paramètres de type date).
        if (du is not null) filtre += " AND d.date_decision >= @du::date";
        if (au is not null) filtre += " AND d.date_decision <= @au::date";
        var p = new { langue, nature, solution, mots = RechercheSql.Mots(recherche), du, au, limite = parPage, decalage = (page - 1) * parPage };
        var total = await cx.ExecuteScalarAsync<int>($"SELECT count(*)::int FROM decisions_cc d WHERE {filtre}", p);
        var lignes = (await cx.QueryAsync<DecisionCc>(
            $"""
             SELECT d.id, d.nature, d.numero, d.date_decision, d.titre, d.solution, d.url, d.loi_titre, d.disposition,
                    -- Loi du site portant ce numéro de décision (base du Sénat : « 2026-912 DC »), pour les DC seulement.
                    (SELECT t.id FROM textes t WHERE d.nature = 'DC' AND t.decision_cc_numero = d.numero || ' DC' LIMIT 1) AS texte_id,
                    -- Traductions automatiques (mémoire clé = texte français) : aucune ligne en français.
                    (SELECT tr.texte FROM traductions_cc tr WHERE md5(tr.original) = md5(d.titre) AND tr.original = d.titre AND tr.langue = @langue) AS titre_traduit,
                    (SELECT tr.texte FROM traductions_cc tr WHERE md5(tr.original) = md5(d.loi_titre) AND tr.original = d.loi_titre AND tr.langue = @langue) AS loi_traduite,
                    (SELECT tr.texte FROM traductions_cc tr WHERE md5(tr.original) = md5(d.solution) AND tr.original = d.solution AND tr.langue = @langue) AS solution_traduite
               FROM decisions_cc d WHERE {filtre}
              ORDER BY {Tris.GetValueOrDefault(tri, "d.date_decision")} {(decroissant ? "DESC" : "ASC")} NULLS LAST, d.date_decision DESC, d.numero DESC
              {(parPage > 0 ? "LIMIT @limite OFFSET @decalage" : "")}
             """, p)).ToList();
        return new Resultats<DecisionCc>(lignes, total, page, parPage > 0 ? parPage : Math.Max(1, total));
    }

    public async Task<IReadOnlyList<(string Valeur, string? Traduite)>> SolutionsAsync(string langue)
    {
        using var cx = db.CreateConnection();
        return (await cx.QueryAsync<(string, string?)>(
            """
            SELECT d.solution, max(tr.texte) FROM decisions_cc d LEFT JOIN traductions_cc tr ON md5(tr.original) = md5(d.solution) AND tr.original = d.solution AND tr.langue = @langue
             WHERE d.solution IS NOT NULL GROUP BY d.solution ORDER BY count(*) DESC, d.solution
            """, new { langue })).ToList();
    }
}
