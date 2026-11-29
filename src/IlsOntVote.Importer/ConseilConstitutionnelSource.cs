using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace IlsOntVote.Importer;

/// <summary>Une décision du Conseil constitutionnel sur une loi : DC (avant promulgation) ou QPC (loi en vigueur).</summary>
public sealed record DecisionCcRow(string Id, string Nature, string Numero, DateOnly Date, string? Titre, string? Solution, string Url, string? LoiTitre, string? Disposition);

/// <summary>
/// Jeu officiel CONSTIT de la DILA (echanges.dila.gouv.fr, Licence Ouverte) : une archive globale puis des archives de mise à jour, à appliquer dans
/// l'ordre. Chaque décision est un fichier XML ; les décisions retirées sont listées dans des fichiers « liste_suppression ». Seules les natures
/// DC et QPC sont gardées (les contentieux électoraux, majoritaires dans le jeu, ne portent pas sur des lois).
/// </summary>
public static class ConseilConstitutionnelSource
{
    public const string Racine = "https://echanges.dila.gouv.fr/OPENDATA/CONSTIT/";

    /// <summary>Longueur maximale de la disposition citée ; au-delà elle est coupée avec « … ».</summary>
    private const int DispositionMax = 600;

    /// <summary>
    /// Noms des archives à appliquer d'après la page du dépôt : la globale la plus récente puis les mises à jour postérieures, par date.
    /// Les noms portent l'horodatage (AAAAMMJJ-HHMMSS) qui les ordonne.
    /// </summary>
    public static IReadOnlyList<string> Archives(string page)
    {
        var noms = Regex.Matches(page, @"href=""((?:Freemium_constit_global|CONSTIT)_(\d{8}-\d{6})\.tar\.gz)""")
            .Select(m => (Nom: m.Groups[1].Value, Quand: m.Groups[2].Value)).Distinct().ToList();
        var globale = noms.Where(n => n.Nom.StartsWith("Freemium", StringComparison.Ordinal)).MaxBy(n => n.Quand);
        if (globale.Nom is null) throw new InvalidDataException("Archive globale CONSTIT introuvable sur la page de la DILA.");
        return [globale.Nom, .. noms.Where(n => !n.Nom.StartsWith("Freemium", StringComparison.Ordinal) && string.CompareOrdinal(n.Quand, globale.Quand) > 0).OrderBy(n => n.Quand).Select(n => n.Nom)];
    }

    /// <summary>
    /// Applique une archive aux décisions déjà lues : ajoute ou remplace, retire celles des listes de suppression. Lecture en mémoire, rien n'est
    /// extrait sur le disque (les chemins de l'archive ne sont jamais utilisés comme chemins de fichiers).
    /// </summary>
    public static void Appliquer(Stream archive, IDictionary<string, DecisionCcRow> decisions, ISet<string> retirees)
    {
        using var gz = new GZipStream(archive, CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        while (tar.GetNextEntry() is { } e)
        {
            if (e.DataStream is null) continue;
            if (e.Name.Contains("liste_suppression", StringComparison.OrdinalIgnoreCase))
            {
                // Une ligne par fichier retiré : le nom du fichier est l'identifiant de la décision.
                using var lecteur = new StreamReader(e.DataStream);
                while (lecteur.ReadLine() is { } ligne)
                    if (Regex.Match(ligne, @"CONSTEXT\d+") is { Success: true } m) { decisions.Remove(m.Value); retirees.Add(m.Value); }
            }
            else if (e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && Lire(XDocument.Load(e.DataStream)) is { } d)
            {
                decisions[d.Id] = d;
                retirees.Remove(d.Id);
            }
        }
    }

    /// <summary>Convertit un fichier XML ; null pour une autre nature ou une décision sans identifiant, numéro, date ou adresse officielle.</summary>
    public static DecisionCcRow? Lire(XDocument doc)
    {
        // La source échappe certains textes deux fois (« &nbsp; » littéral après lecture du XML) : on décode, puis les espaces insécables deviennent ordinaires.
        string? V(string nom) => doc.Descendants(nom).FirstOrDefault()?.Value is { } brut && Propre(brut) is { Length: > 0 } v ? v : null;
        var nature = V("NATURE");
        if (nature is not ("DC" or "QPC") || V("ID") is not { } id || V("NUMERO") is not { } numero || V("URL_CC") is not { } url) return null;
        if (!DateOnly.TryParseExact(V("DATE_DEC"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        // Les décisions anciennes sont publiées avec une adresse en « http » : même page en https. Toute autre forme est refusée.
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://" + url[7..];
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        var texte = doc.Descendants("BLOC_TEXTUEL").FirstOrDefault() is { } bloc ? string.Join(' ', bloc.DescendantNodes().OfType<XText>().Select(t => t.Value)) : "";
        return new DecisionCcRow(id, nature, numero, date, V("TITRE"), V("SOLUTION"), url, V("LOI_DEF"), nature == "QPC" ? Disposition(texte) : null);
    }

    /// <summary>Entités HTML résiduelles décodées, espaces insécables remplacées, bords retirés.</summary>
    private static string Propre(string s) => WebUtility.HtmlDecode(s).Replace(' ', ' ').Trim();

    /// <summary>
    /// Disposition contestée d'une QPC, citée MOT POUR MOT depuis la décision (« relative à la conformité aux droits et libertés que la Constitution
    /// garantit … »), jusqu'aux visas. Null si la formule habituelle n'est pas trouvée : rien n'est reformulé ni deviné.
    /// </summary>
    public static string? Disposition(string texte)
    {
        var plat = Regex.Replace(Propre(texte), @"\s+", " ");
        var m = Regex.Match(plat, @"conformité aux droits et libertés que la Constitution garantit (?<d>(?:d[eu]s? |de l['’]).{3,1500}?)\s*\.\s*(?=Au vu|Vu |LE CONSEIL|Considérant|$)");
        if (!m.Success) return null;
        var d = m.Groups["d"].Value.Trim();
        return d.Length <= DispositionMax ? d : d[..DispositionMax].TrimEnd() + " …";
    }
}
