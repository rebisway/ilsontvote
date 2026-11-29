using IlsOntVote.Web.Models;
using IlsOntVote.Web.Repositories;
using IlsOntVote.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace IlsOntVote.Web.Pages;

/// <summary>Décisions du Conseil constitutionnel sur des lois (DC et QPC) : liste triable, filtrable et exportable. Site français seulement.</summary>
public class ConseilConstitutionnelModel(IDecisionCcRepository decisions, Langue langue) : ListePageModel
{
    [BindProperty(SupportsGet = true, Name = "q")] public string? Recherche { get; set; }
    /// <summary>DC ou QPC ; vide = les deux.</summary>
    [BindProperty(SupportsGet = true)] public string? Type { get; set; }
    [BindProperty(SupportsGet = true)] public string? Solution { get; set; }
    [BindProperty(SupportsGet = true)] public string? Du { get; set; }
    [BindProperty(SupportsGet = true)] public string? Au { get; set; }

    public IReadOnlyList<(string Valeur, string? Traduite)> Solutions { get; private set; } = [];
    public Resultats<DecisionCc> Resultats { get; private set; } = new([], 0, 1, 30);
    public override int TotalLignes => Resultats.Total;

    protected override string TriDefaut => "date";
    protected override IReadOnlyCollection<string> ClesTri { get; } = [.. DecisionCcRepository.Tris.Keys];
    protected override bool DecroissantInitial(string cle) => cle is "date" or "numero";
    protected override IEnumerable<(string Nom, string? Valeur)> Filtres => [("q", Recherche), ("type", Type), ("solution", Solution), ("du", Du), ("au", Au)];

    private IReadOnlyList<Colonne<DecisionCc>> ColonnesExport() =>
    [
        new(langue.T("date"), d => d.DateDecision),
        new(langue.T("cc-numero"), d => d.Numero),
        new(langue.T("cc-type"), d => d.Nature),
        new(langue.T("cc-objet"), d => d.Titre),
        new(langue.T("cc-loi"), d => d.LoiTitre),
        new(langue.T("cc-disposition"), d => d.Disposition),
        new(langue.T("cc-solution"), d => d.Solution),
        new("URL", d => d.Url),
    ];

    public async Task<IActionResult> OnGetAsync()
    {
        if (langue.Pays is not null) return NotFound();
        if (Type is not ("DC" or "QPC")) Type = null;
        Solutions = await decisions.SolutionsAsync(langue.Code);
        if (Solution is not null && !Solutions.Any(s => s.Valeur == Solution)) Solution = null;
        var (du, au) = Services.Periode.Lire(Du, Au);
        if (ExportDemande)
        {
            var tout = await decisions.ListerAsync(Recherche, Type, Solution, du, au, TriEffectif, Decroissant, 1, 0, langue.Code);
            return Exporteur.Ecrire(Format!, "conseil-constitutionnel", ColonnesExport(), tout.Lignes);
        }
        Resultats = await decisions.ListerAsync(Recherche, Type, Solution, du, au, TriEffectif, Decroissant, NumeroPage, ParPage, langue.Code);
        return Page();
    }
}
