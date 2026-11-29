using IlsOntVote.Importer;
using Microsoft.Extensions.Configuration;

// Usage :
//   dotnet run -- an [--legislature 17 | 15,16,17 | all] [--scrutins-dir D --amo-dir D]
//   dotnet run -- senat [--senateurs-dir D --dosleg-sql F]
//
// Sans options *-dir, les jeux sont téléchargés (data.assemblee-nationale.fr, data.senat.fr)
// dans ./data (ignoré par Git), puis extraits.
// AN « all » = législatures complètes disponibles : 15, 16, 17 (la 14e n'a pas
// d'annuaire complet en open data : des députés manqueraient).
// En exploitation, rejouer chaque jour : `an` (17 seule) et `senat`.
//
// Connexion : clés ConnectionStrings:PostgreSQL_Debug (DOTNET_ENVIRONMENT=Development)
// ou PostgreSQL_Release, dans appsettings(.Development).json (jamais commités)
// ou variables d'environnement (ConnectionStrings__PostgreSQL_Release).

const int LegislatureEnCours = 17;
int[] LegislaturesCompletes = [15, 16, 17];

// Sortie en UTF-8 : le planificateur capture la console de chaque tâche pour le journal de /Admin (sinon accents illisibles sous Windows).
Console.OutputEncoding = System.Text.Encoding.UTF8;

var argv = args.ToList();
if (argv.Count == 0 || argv[0] is not ("an" or "senat" or "textes" or "ue" or "stats" or "dossiers" or "traductions" or "export" or "petitions" or "planificateur" or "amendements" or "communes" or "lords" or "us" or "italie" or "irlande" or "canada" or "suisse" or "votations" or "conseil-constitutionnel" or "themes" or "bills"))
{
    Console.Error.WriteLine("Usage : IlsOntVote.Importer an [--legislature 17|15,16,17|all] [--scrutins-dir D --amo-dir D]");
    Console.Error.WriteLine("        IlsOntVote.Importer senat [--senateurs-dir D --dosleg-sql F]");
    Console.Error.WriteLine("        IlsOntVote.Importer planificateur   (exécute les demandes de /Admin et le planning ; lancé chaque minute par systemd)");
    Console.Error.WriteLine("        IlsOntVote.Importer textes [--dosleg-sql F]   (cycle de vie des textes + rattachement des scrutins)");
    return 2;
}

string? Option(string name)
{
    var i = argv.IndexOf(name);
    return i >= 0 && i + 1 < argv.Count ? argv[i + 1] : null;
}

var env = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";
var config = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: true)
    .AddJsonFile($"appsettings.{env}.json", optional: true)
    // Production : mêmes secrets que le site. Le service d'import donne le chemin du fichier du site (variable
    // ILSONVOTE_LOCAL_CONFIG) : une seule copie du mot de passe de la base à tenir à jour.
    .AddJsonFile(Environment.GetEnvironmentVariable("ILSONVOTE_LOCAL_CONFIG") ?? "appsettings.Local.json", optional: true)
    .AddEnvironmentVariables()
    .Build();

var key = env == "Development" ? "PostgreSQL_Debug" : "PostgreSQL_Release";
var connectionString = config.GetConnectionString(key);
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine($"Connection string '{key}' introuvable (appsettings.{env}.json ou variable d'environnement).");
    return 2;
}

var repo = new ImportRepository(connectionString);
return argv[0] switch
{
    "an" => await ImporterAnAsync(),
    "senat" => await ImporterSenatAsync(),
    "ue" => await ImporterUeAsync(),
    "stats" => await RafraichirStatsAsync(),
    "themes" => await RecalculerThemesAsync(),
    "dossiers" => await ImporterDossiersAsync(),
    "traductions" => await TraduireTitresAsync(),
    "export" => await ExporterDonneesAsync(),
    "petitions" => await ImporterPetitionsAsync(),
    "planificateur" => await new Planificateur(connectionString).PasserAsync(),
    "amendements" => await ImporterAmendementsAsync(),
    "communes" => await ImporterCommunesAsync(),
    "lords" => await ImporterLordsAsync(),
    "us" => await ImporterEtatsUnisAsync(),
    "irlande" => await ImporterIrlandeAsync(),
    "suisse" => await ImporterSuisseAsync(),
    "canada" => Option("--chambre") == "senat" ? await ImporterCanadaSenatAsync() : await ImporterCanadaAsync(),
    "votations" => await ImporterVotationsAsync(),
    "conseil-constitutionnel" => await ImporterConseilConstitutionnelAsync(),
    "italie" => Option("--chambre") == "senat" ? await ImporterItalieSenatAsync() : await ImporterItalieAsync(),
    "bills" => await ImporterBillsRoyaumeUniAsync(),
    _ => await ImporterTextesAsync(),
};

// --------------------------------------------------------------------------

/// <summary>
/// Décisions DC et QPC du Conseil constitutionnel (jeu CONSTIT de la DILA). Les archives déjà téléchargées sont gardées dans <c>data/constit</c> ;
/// le jeu est relu en entier à chaque passage (quelques secondes), ce qui applique aussi les corrections et les retraits.
/// </summary>
async Task<int> ImporterConseilConstitutionnelAsync()
{
    Console.WriteLine("=== Conseil constitutionnel (jeu CONSTIT, DILA) ===");
    var runId = await repo.DemarrerAsync("CONSTIT");
    try
    {
        var dossier = Path.Combine(Directory.GetCurrentDirectory(), "data", "constit");
        Directory.CreateDirectory(dossier);
        IReadOnlyList<string> archives;
        using (var http = Telechargement.CreerClient(TimeSpan.FromMinutes(2)))
            archives = ConseilConstitutionnelSource.Archives(await http.GetStringAsync(ConseilConstitutionnelSource.Racine));
        var decisions = new Dictionary<string, DecisionCcRow>();
        var retirees = new HashSet<string>();
        foreach (var nom in archives)
        {
            var chemin = Path.Combine(dossier, nom);   // nom validé par l'expression de Archives : pas de séparateur possible
            if (!File.Exists(chemin))
            {
                await Telechargement.TelechargerFichierAsync(ConseilConstitutionnelSource.Racine + nom, chemin + ".partiel");
                File.Move(chemin + ".partiel", chemin, true);
            }
            await using var flux = File.OpenRead(chemin);
            ConseilConstitutionnelSource.Appliquer(flux, decisions, retirees);
        }
        // Les archives remplacées par une nouvelle globale ne servent plus.
        foreach (var vieux in Directory.GetFiles(dossier, "*.tar.gz").Where(f => !archives.Contains(Path.GetFileName(f)))) File.Delete(vieux);
        if (decisions.Count == 0) throw new InvalidDataException("Aucune décision DC ou QPC lue : format de la source modifié ?");
        var n = await repo.EcrireDecisionsCcAsync(decisions.Values.ToList(), retirees.ToList());
        Console.WriteLine($"  {archives.Count} archive(s), {decisions.Count} décisions DC et QPC, {n} écrites ou retirées.");
        await repo.TerminerAsync(runId, true, n, 0, $"{decisions.Count} décisions");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

async Task<int> ImporterAnAsync()
{
    var option = Option("--legislature") ?? LegislatureEnCours.ToString();
    int[] legislatures = option == "all"
        ? LegislaturesCompletes
        : option.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();

    var scrutinsDirOpt = Option("--scrutins-dir");
    var amoDirOpt = Option("--amo-dir");
    if ((scrutinsDirOpt is not null || amoDirOpt is not null) && legislatures.Length != 1)
    {
        Console.Error.WriteLine("--scrutins-dir / --amo-dir ne s'utilisent qu'avec une seule législature.");
        return 2;
    }

    var source = new AssembleeNationaleSource();
    var codeRetour = 0;

    foreach (var legislature in legislatures)
    {
        Console.WriteLine($"=== Assemblée nationale — législature {legislature} ===");
        var runId = await repo.DemarrerAsync($"AN-L{legislature}");
        try
        {
            var (scrutinsDir, amoDir) = await ResoudreDossiersAnAsync(legislature, scrutinsDirOpt, amoDirOpt);

            Console.WriteLine("Lecture de l'annuaire…");
            var annuaire = source.LireAnnuaire(amoDir, legislature, await repo.LireSlugsAsync());
            Console.WriteLine($"  {annuaire.Parlementaires.Count} députés, {annuaire.Groupes.Count} groupes, {annuaire.Mandats.Count} mandats.");
            await repo.EcrireAnnuaireAsync(annuaire, Chambres.AN, [legislature]);

            Console.WriteLine("Import des scrutins…");
            var (nbScrutins, nbVotes, ignores) = await repo.EcrireScrutinsAsync(source.LireScrutins(scrutinsDir), annuaire);
            Console.WriteLine($"  {nbScrutins} scrutins, {nbVotes} votes ({ignores} ignorés : député absent de l'annuaire).");

            await repo.TerminerAsync(runId, true, nbScrutins, nbVotes,
                ignores > 0 ? $"{ignores} votes ignorés (député absent de l'annuaire)" : null);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
            codeRetour = 1;
        }
    }
    return codeRetour;
}

/// <summary>
/// Parlement européen : INCRÉMENTAL (seuls les votes absents de la base sont lus, un appel d'API par vote : le premier import
/// prend du temps, les suivants quelques secondes). <c>--limit N</c> borne le nombre de votes lus (test).
/// </summary>
async Task<int> ImporterUeAsync()
{
    Console.WriteLine("=== Parlement européen (HowTheyVote) ===");
    var runId = await repo.DemarrerAsync("UE");
    try
    {
        using var source = new ParlementEuropeenSource();

        // Rattrapage : titres français (Observatoire législatif) des votes principaux déjà importés en anglais.
        if (argv.Contains("--titres"))
        {
            var refs = await repo.LireReferencesUeAsync();
            int traduits = 0, lignes = 0;
            foreach (var reference in refs)
            {
                var fr = await source.TitreFrancaisAsync(reference);
                if (fr is null) continue;
                lignes += await repo.MettreTitreUeAsync(reference, fr, ParlementEuropeenSource.NoteTitreFr);
                traduits++;
            }
            Console.WriteLine($"  {traduits}/{refs.Count} procédures traduites, {lignes} scrutins mis à jour.");
            // Titres anglais d'origine (HowTheyVote) : ils servent l'interface /en ; une seule série de pages de liste, pas un appel par vote.
            var anglais = (await source.ListerVotesAsync()).Select(v => (v.Id, v.Titre)).Where(v => v.Titre.Length > 0).ToList();
            Console.WriteLine($"  {await repo.MettreTitresEnUeAsync(anglais)} titres anglais de votes européens mis à jour.");
            await repo.TerminerAsync(runId, true, lignes, 0, $"titres français : {traduits}/{refs.Count} procédures");
            return 0;
        }

        var limite = int.TryParse(Option("--limit"), out var l) ? l : int.MaxValue;
        var (deja, _) = await repo.LireScrutinsUeAsync();
        var liste = await source.ListerVotesAsync();
        // Référence du texte voté des votes déjà en base (la liste la donne : aucun appel supplémentaire).
        var documents = await repo.MettreDocumentsUeAsync(liste.Where(v => v.Document.Length > 0).Select(v => (v.Id, v.Document)).ToList());
        if (documents > 0) Console.WriteLine($"  {documents} référence(s) de texte voté ajoutée(s).");
        var aLire = liste.Where(v => !deja.Contains($"EP-{v.Id}")).Take(limite).ToList();
        Console.WriteLine($"  {liste.Count} votes au total, {deja.Count} déjà en base, {aLire.Count} à lire.");

        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var groupes = new Dictionary<string, GroupeRow>();
        var parlementaires = new Dictionary<string, ParlementaireRow>();
        int nbScrutins = 0; long nbVotes = 0;

        foreach (var lot in aLire.Chunk(25))
        {
            var scrutins = new List<ScrutinAvecVotes>();
            // Vus dans CE lot seulement : les mandats sont écrits après chaque lot (et fusionnés avec l'existant), de sorte
            // qu'un import interrompu laisse toujours un état cohérent (sinon la liste des eurodéputés restait vide).
            var vus = new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();
            foreach (var (id, _, _, _) in lot)
            {
                var (sc, membres) = await source.LireVoteAsync(id);
                scrutins.Add(sc);
                foreach (var m in membres)
                {
                    groupes[m.GroupeId] = new GroupeRow(m.GroupeId, Chambres.UE, ParlementEuropeenSource.Legislature,
                        m.GroupeSigle, m.GroupeLibelle, CouleurUe(m.GroupeSigle), GroupeOrdre.Pour(m.GroupeSigle));
                    if (!parlementaires.ContainsKey(m.Id))
                    {
                        // Slug déjà attribué conservé (il fait l'adresse de la page) ; sinon nouveau slug unique.
                        var slug = existants.TryGetValue(m.Id, out var s0) ? s0 : Slugs.Unique(slugs, m.Prenom, m.Nom, m.Id);
                        parlementaires[m.Id] = new ParlementaireRow(m.Id, Chambres.UE, null, m.Prenom, m.Nom, slug,
                            ParlementEuropeenSource.Pays(m.PaysIso), m.PartiNational);
                    }
                    // Premier / dernier vote où l'élu figure, et son groupe à ce dernier vote.
                    vus[m.Id] = vus.TryGetValue(m.Id, out var v)
                        ? (m.Vu < v.Premier ? m.Vu : v.Premier, m.Vu >= v.Dernier ? m.Vu : v.Dernier, m.Vu >= v.Dernier ? m.GroupeId : v.GroupeId)
                        : (m.Vu, m.Vu, m.GroupeId);
                }
                await Task.Delay(500); // politesse envers une API bénévole qui limite le débit (429 au-delà de ~100 appels rapides)
            }
            await repo.EcrireMembresUeAsync(groupes.Values, parlementaires.Values);
            var annuaire = new Annuaire(groupes.Values.ToList(), parlementaires.Values.ToList(), [], []);
            var (_, ancienPlusRecent) = await repo.LireScrutinsUeAsync(); // plus récent vote connu AVANT ce lot
            var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
            await repo.EcrireMandatsUeAsync(vus, ancienPlusRecent);
            nbScrutins += n; nbVotes += v2;
            Console.WriteLine($"  {nbScrutins}/{aLire.Count} votes lus…");
        }

        // Titres officiels allemands et italiens (votes principaux, nouveaux et anciens) : un appel par procédure à qui il en manque.
        var titresDeIt = 0;
        foreach (var reference in await repo.LireProceduresSansTitreUeAsync())
        {
            var t = await source.TitresAsync(reference);
            if (t.ContainsKey("de") || t.ContainsKey("it")) titresDeIt += await repo.MettreTitresDeItUeAsync(reference, t.GetValueOrDefault("de"), t.GetValueOrDefault("it"));
        }
        if (titresDeIt > 0) Console.WriteLine($"  {titresDeIt} votes avec titre officiel allemand ou italien.");

        Console.WriteLine($"  {nbScrutins} scrutins, {nbVotes} votes, {parlementaires.Count} eurodéputés.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>Couleur initiale d'un groupe du PE (l'import ne l'écrase pas ensuite).</summary>
static string? CouleurUe(string sigle) => sigle.ToUpperInvariant() switch
{
    "THE LEFT" => "#a4123f", "GREENS/EFA" => "#5aa02c", "S&D" => "#e75480", "RENEW" => "#f2b705",
    "EPP" => "#3399cc", "ECR" => "#1f5f8b", "PFE" => "#6b3fa0", "ESN" => "#4a4a8a", "NI" => "#8d949a", _ => null,
};

/// <summary>
/// Étapes de lecture des textes à l'Assemblée, avec ou sans scrutin public (Dossiers législatifs de l'AN). Par défaut la législature en
/// cours ; <c>--legislature 15,16,17|all</c> pour l'historique. À lancer APRÈS « an » et « textes » (rattachement aux scrutins et aux textes).
/// </summary>
async Task<int> ImporterDossiersAsync()
{
    var option = Option("--legislature") ?? LegislatureEnCours.ToString();
    int[] legislatures = option == "all" ? LegislaturesCompletes
        : option.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
    var codeRetour = 0;
    foreach (var legislature in legislatures)
    {
        Console.WriteLine($"=== Dossiers législatifs — législature {legislature} ===");
        var runId = await repo.DemarrerAsync($"DOSSIERS-L{legislature}");
        try
        {
            var dossier = await Telechargement.TelechargerZipAsync(DossiersAnSource.Url(legislature),
                Path.Combine(Directory.GetCurrentDirectory(), "data", "an", $"dossiers-L{legislature}"));
            var etapes = DossiersAnSource.Lire(dossier).ToList();
            var (total, sans, rattachees) = await repo.EcrireEtapesAsync(etapes, legislature);
            Console.WriteLine($"  {total} décisions de séance, dont {sans} sans scrutin public ; {rattachees} rattachées à un texte.");
            await repo.TerminerAsync(runId, true, total, 0, $"{sans} sans scrutin public, {rattachees} rattachées à un texte");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
            codeRetour = 1;
        }
    }
    return codeRetour;
}

/// <summary>
/// Traduction automatique des titres avec OPUS-MT, via le script <c>tools/traduire_titres.py</c>, dans les DEUX sens :
///  - fr -> en : titres de lois et de votes français (interface /en) ;
///  - en -> fr : votes du Parlement européen sans titre français officiel (interface française).
/// Incrémental : une mémoire en base (traductions_titres / traductions_titres_fr) évite de retraduire ; chaque nuit, seuls les NOUVEAUX titres
/// passent par le modèle. ÉTAPE OPTIONNELLE : sans modèle ou sans Python, chaque sens est ignoré (code de sortie 0) : l'import nocturne ne doit
/// jamais échouer pour ça. Variables : ILSONVOTE_PYTHON (défaut « python3 »), ILSONVOTE_MODELE_TRADUCTION (fr-en, défaut ./models/opus-mt-fr-en),
/// ILSONVOTE_MODELE_TRADUCTION_EN_FR (défaut ./models/opus-mt-en-fr). <c>--limit N</c> pour tester.
/// </summary>
async Task<int> TraduireTitresAsync()
{
    Console.WriteLine("=== Traduction des titres (fr -> en, et en -> fr pour le Parlement européen) ===");
    var racine = Path.Combine(Directory.GetCurrentDirectory(), "models");
    var modeleFrEn = Environment.GetEnvironmentVariable("ILSONVOTE_MODELE_TRADUCTION") ?? Path.Combine(racine, "opus-mt-fr-en");
    var modeleEnFr = Environment.GetEnvironmentVariable("ILSONVOTE_MODELE_TRADUCTION_EN_FR") ?? Path.Combine(racine, "opus-mt-en-fr");
    var script = Path.Combine(AppContext.BaseDirectory, "tools", "traduire_titres.py");
    bool Disponible(string modele) => File.Exists(Path.Combine(modele, "model.bin")) && File.Exists(script);

    // Réapplique d'abord la mémoire en->fr : le ré-import du jour a remis les titres anglais de la source, même sans modèle installé.
    var reappliques = await repo.AppliquerTraductionsFrAsync();
    if (reappliques > 0) Console.WriteLine($"  {reappliques} titres européens retraduits depuis la mémoire.");

    var frEn = Disponible(modeleFrEn);
    var enFr = Disponible(modeleEnFr);
    if (!frEn) Console.WriteLine($"  fr -> en non configuré (modèle absent : {modeleFrEn}) : ignoré. Voir docs/TRADUCTION.md.");
    if (!enFr) Console.WriteLine($"  en -> fr non configuré (modèle absent : {modeleEnFr}) : ignoré. Voir docs/TRADUCTION.md.");
    // Italien vers anglais et français : modèles rangés à côté du modèle fr-en (variables facultatives pour les placer ailleurs).
    var dossierModeles = Path.GetDirectoryName(Path.GetFullPath(modeleFrEn))!;
    var italiens = new[] { "en", "fr" }.Select(langue => (Langue: langue,
        Modele: Environment.GetEnvironmentVariable($"ILSONVOTE_MODELE_TRADUCTION_IT_{langue.ToUpperInvariant()}") ?? Path.Combine(dossierModeles, $"opus-mt-it-{langue}"))).ToList();
    foreach (var (langue, modele) in italiens.Where(x => !Disponible(x.Modele)))
        Console.WriteLine($"  it -> {langue} non configuré (modèle absent : {modele}) : ignoré. Voir docs/TRADUCTION.md.");
    // Mémoire réappliquée même sans modèle : les nouveaux votes d'un titre déjà traduit le reprennent.
    var repris = await repo.AppliquerTraductionsItAsync();
    if (repris > 0) Console.WriteLine($"  {repris} titres italiens repris depuis la mémoire.");
    italiens = italiens.Where(x => Disponible(x.Modele)).ToList();
    // Vers l'allemand, depuis le français, l'anglais et l'italien (mêmes dossiers voisins, variables ILSONVOTE_MODELE_TRADUCTION_FR_DE, _EN_DE, _IT_DE).
    var allemands = new[] { "fr", "en", "it" }.Select(langue => (Langue: langue,
        Modele: Environment.GetEnvironmentVariable($"ILSONVOTE_MODELE_TRADUCTION_{langue.ToUpperInvariant()}_DE") ?? Path.Combine(dossierModeles, $"opus-mt-{langue}-de"))).ToList();
    foreach (var (langue, modele) in allemands.Where(x => !Disponible(x.Modele)))
        Console.WriteLine($"  {langue} -> de non configuré (modèle absent : {modele}) : ignoré. Voir docs/TRADUCTION.md.");
    var reprisDe = await repo.AppliquerTraductionsDeAsync();
    if (reprisDe > 0) Console.WriteLine($"  {reprisDe} titres allemands repris depuis la mémoire.");
    allemands = allemands.Where(x => Disponible(x.Modele)).ToList();
    if (!frEn && !enFr && italiens.Count == 0 && allemands.Count == 0) return 0;

    var runId = await repo.DemarrerAsync("TRADUCTIONS");
    try
    {
        var limite = int.TryParse(Option("--limit"), out var l) ? l : 20000;
        var messages = new List<string>();
        var total = 0;

        if (frEn)
        {
            var titres = await repo.LireTitresATraduireAsync(limite);
            Console.WriteLine($"  fr -> en : {titres.Count} titres à traduire.");
            if (titres.Count > 0)
            {
                var resultats = await LancerScriptTraductionAsync(modeleFrEn, "fr-en", titres);
                var n = await repo.EcrireTraductionsAsync(resultats, "opus-mt-fr-en");
                Console.WriteLine($"  {resultats.Count} titres traduits (fr -> en), {n} textes et scrutins mis à jour.");
                messages.Add($"{resultats.Count} fr->en"); total += n;
            }
        }
        if (enFr)
        {
            var titres = await repo.LireTitresATraduireFrAsync(limite);
            Console.WriteLine($"  en -> fr : {titres.Count} titres européens à traduire.");
            if (titres.Count > 0)
            {
                var resultats = await LancerScriptTraductionAsync(modeleEnFr, "en-fr", titres);
                var n = await repo.EcrireTraductionsFrAsync(resultats, "opus-mt-en-fr");
                Console.WriteLine($"  {resultats.Count} titres traduits (en -> fr), {n} votes mis à jour.");
                messages.Add($"{resultats.Count} en->fr"); total += n;
            }
        }
        foreach (var (langue, modele) in italiens)
        {
            var titres = await repo.LireTitresItaliensATraduireAsync(langue, limite);
            Console.WriteLine($"  it -> {langue} : {titres.Count} titres italiens à traduire.");
            if (titres.Count == 0) continue;
            var resultats = await LancerScriptTraductionAsync(modele, "it-" + langue, titres);
            await repo.EcrireTraductionsItAsync(resultats, langue, "opus-mt-it-" + langue);
            var n = await repo.AppliquerTraductionsItAsync();
            Console.WriteLine($"  {resultats.Count} titres traduits (it -> {langue}), {n} votes mis à jour.");
            messages.Add($"{resultats.Count} it->{langue}"); total += n;
        }
        foreach (var (langue, modele) in allemands)
        {
            var titres = await repo.LireTitresATraduireDeAsync(langue, limite);
            Console.WriteLine($"  {langue} -> de : {titres.Count} titres à traduire.");
            if (titres.Count == 0) continue;
            var resultats = await LancerScriptTraductionAsync(modele, langue + "-de", titres);
            await repo.EcrireTraductionsDeAsync(resultats, langue, $"opus-mt-{langue}-de");
            var n = await repo.AppliquerTraductionsDeAsync();
            Console.WriteLine($"  {resultats.Count} titres traduits ({langue} -> de), {n} votes mis à jour.");
            messages.Add($"{resultats.Count} {langue}->de"); total += n;
        }
        // Conseil constitutionnel : objets, lois et solutions, vers l'anglais et l'allemand (aucun modèle direct vers l'italien : le français reste).
        var modelesCc = new List<(string Langue, string Modele)>();
        if (frEn) modelesCc.Add(("en", modeleFrEn));
        modelesCc.AddRange(allemands.Where(x => x.Langue == "fr").Select(x => ("de", x.Modele)));
        foreach (var (langue, modele) in modelesCc)
        {
            var textes = await repo.LireTextesCcATraduireAsync(langue, limite);
            Console.WriteLine($"  Conseil constitutionnel, fr -> {langue} : {textes.Count} libellés à traduire.");
            if (textes.Count == 0) continue;
            var resultats = await LancerScriptTraductionAsync(modele, "fr-" + langue, textes);
            var n = await repo.EcrireTraductionsCcAsync(resultats, langue, "opus-mt-fr-" + langue);
            messages.Add($"{n} CC fr->{langue}"); total += n;
        }
        await repo.TerminerAsync(runId, true, total, 0, messages.Count == 0 ? "rien à traduire" : string.Join(", ", messages));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Passe une liste de titres au script Python (fichier JSON Lines en entrée, un autre en sortie) et renvoie les couples (source, traduction).
/// <paramref name="sens"/> : « fr-en » ou « en-fr ». L'identifiant échangé est l'indice dans la liste : le titre source sert de clé en base.
/// </summary>
async Task<IReadOnlyList<(string Source, string Cible)>> LancerScriptTraductionAsync(string modele, string sens, IReadOnlyList<string> titres)
{
    var script = Path.Combine(AppContext.BaseDirectory, "tools", "traduire_titres.py");
    var (langueSource, langueCible) = (sens[..2], sens[3..]);
    var dossier = Path.Combine(Path.GetTempPath(), "ilsontvote-trad-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dossier);
    var entree = Path.Combine(dossier, "entree.jsonl");
    var sortie = Path.Combine(dossier, "sortie.jsonl");
    try
    {
        // Première lettre en majuscule (comme à l'affichage) : le modèle traduit mieux une phrase qui commence par une majuscule.
        await File.WriteAllLinesAsync(entree, titres.Select((t, i) => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["id"] = i.ToString(),
            [langueSource] = t.Length == 0 ? t : char.ToUpperInvariant(t[0]) + t[1..],
        })));

        var psi = new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("ILSONVOTE_PYTHON") ?? "python3")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        psi.ArgumentList.Add(script); psi.ArgumentList.Add(modele); psi.ArgumentList.Add(entree); psi.ArgumentList.Add(sortie); psi.ArgumentList.Add(sens);
        using var proc = System.Diagnostics.Process.Start(psi)!;
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.WriteLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine(e.Data); };
        proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
        await proc.WaitForExitAsync();
        if (proc.ExitCode != 0) throw new InvalidOperationException($"Le script de traduction ({sens}) a échoué (code {proc.ExitCode}).");

        return (await File.ReadAllLinesAsync(sortie))
            .Where(x => x.Length > 0)
            .Select(x => System.Text.Json.JsonDocument.Parse(x).RootElement)
            .Select(e => (Source: titres[int.Parse(e.GetProperty("id").GetString()!)], Cible: e.GetProperty(langueCible).GetString()!))
            .Where(t => t.Cible.Length > 0)
            .ToList();
    }
    finally { try { Directory.Delete(dossier, true); } catch (IOException) { } }
}

/// <summary>
/// Chambre des Communes (Royaume-Uni), législature en cours (59e, depuis le 9 juillet 2024) ou, avec <c>--legislature N</c> (57, 58), une législature TERMINÉE
/// (historique : mandats figés, une seule écriture des mandats à la fin), via l'API publique des divisions. Incrémental : une division
/// déjà en base n'est relue que si elle a moins de 7 jours (l'API corrige listes et décomptes après publication). <c>--limit N</c> pour tester.
/// PROTOTYPE : la chambre est déclarée inactive dans <c>chambres</c> (migration 030) et le site n'a pas encore de pages pour elle ; ne pas planifier en production.
/// </summary>
async Task<int> ImporterCommunesAsync()
{
    Console.WriteLine("=== Chambre des Communes (Royaume-Uni) ===");
    var runId = await repo.DemarrerAsync("COMMONS");
    try
    {
        using var source = new CommonsSource();
        var limite = int.TryParse(Option("--limit"), out var l) ? l : int.MaxValue;
        var numLeg = int.TryParse(Option("--legislature"), out var nl) ? nl : CommonsSource.Legislature;
        var leg = CommonsSource.Legislatures.FirstOrDefault(x => x.Numero == numLeg)
                  ?? throw new ArgumentException($"Législature {numLeg} inconnue (connues : {string.Join(", ", CommonsSource.Legislatures.Select(x => x.Numero))}).");
        var terminee = leg.Fin is not null;
        var liste = await source.ListerAsync(leg.Debut, leg.Fin);
        var (deja, _) = await repo.LireScrutinsAsync(Chambres.Commons);
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        // Du plus ancien au plus récent : la reconstruction des mandats suit l'ordre du temps.
        var aLire = liste.Where(d => !deja.Contains(CommonsSource.IdScrutin(d.Id)) || d.Date >= seuil)
            .OrderBy(d => d.Date).ThenBy(d => d.Id).Take(limite).ToList();
        Console.WriteLine($"  {liste.Count} divisions depuis {leg.Debut:yyyy-MM-dd} (législature {leg.Numero}), {deja.Count} déjà en base, {aLire.Count} à lire.");

        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var groupes = new Dictionary<string, GroupeRow>();
        var parlementaires = new Dictionary<string, ParlementaireRow>();
        int nbScrutins = 0; long nbVotes = 0;
        // Législature terminée : les « vus » s'accumulent sur TOUS les lots et les mandats s'écrivent une fois à la fin (début = premier lot, fin = dernier).
        var vusTotal = new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();

        foreach (var lot in aLire.Chunk(25))
        {
            var scrutins = new List<ScrutinAvecVotes>();
            var vus = terminee ? vusTotal : new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();
            foreach (var (id, _) in lot)
            {
                var division = await source.LireAsync(id);
                scrutins.Add(CommonsSource.VersScrutin(division));
                // Tous les membres en exercice figurent dans l'une des trois listes : voté pour, contre, ou « sans vote enregistré ».
                foreach (var m in division.Pour.Concat(division.Contre).Concat(division.SansVote))
                {
                    var gid = CommonsSource.IdGroupe(m.PartiSigle);
                    groupes[gid] = new GroupeRow(gid, Chambres.Commons, leg.Numero, m.PartiSigle, m.PartiLibelle, m.Couleur, CommonsSource.OrdreParti(m.PartiSigle));
                    var pid = CommonsSource.IdMembre(m.MemberId);
                    if (!parlementaires.ContainsKey(pid))
                    {
                        var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, m.Prenom, m.Nom, pid);
                        parlementaires[pid] = new ParlementaireRow(pid, Chambres.Commons, null, m.Prenom, m.Nom, slug, null, m.Circonscription);
                    }
                    vus[pid] = vus.TryGetValue(pid, out var v)
                        ? (division.Date < v.Premier ? division.Date : v.Premier, division.Date >= v.Dernier ? division.Date : v.Dernier, division.Date >= v.Dernier ? gid : v.GroupeId)
                        : (division.Date, division.Date, gid);
                }
                await Task.Delay(250);   // politesse envers une API publique partagée
            }
            await repo.EcrireMembresUeAsync(groupes.Values, parlementaires.Values);   // upsert générique (le nom « Ue » est historique)
            if (!terminee) await repo.InitialiserGouvernementAsync(Chambres.Commons, CommonsSource.GroupeGouvernement);
            var annuaire = new Annuaire(groupes.Values.ToList(), parlementaires.Values.ToList(), [], []);
            var (_, ancienPlusRecent) = await repo.LireScrutinsAsync(Chambres.Commons);
            var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
            if (!terminee) await repo.EcrireMandatsDeduitsAsync(Chambres.Commons, leg.Numero, vus, ancienPlusRecent);
            nbScrutins += n; nbVotes += v2;
            Console.WriteLine($"  {nbScrutins}/{aLire.Count} divisions lues…");
        }
        if (terminee && vusTotal.Count > 0) await repo.EcrireMandatsDeduitsAsync(Chambres.Commons, leg.Numero, vusTotal, null, terminee: true);

        Console.WriteLine($"  {nbScrutins} divisions, {nbVotes} votes, {parlementaires.Count} députés.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Chambre des Lords (Royaume-Uni) : législature en cours, ou <c>--legislature N</c> (57, 58) pour l'historique. Une exécution : divisions (avec leurs votants), pairs de la
/// période (annuaire daté : mandats donc absents déduits), puis écriture. Incrémental : une division déjà en base n'est relue que si elle a moins de 7 jours.
/// </summary>
async Task<int> ImporterLordsAsync()
{
    Console.WriteLine("=== Chambre des Lords (Royaume-Uni) ===");
    var runId = await repo.DemarrerAsync("LORDS");
    try
    {
        using var source = new LordsSource();
        var limite = int.TryParse(Option("--limit"), out var l) ? l : int.MaxValue;
        var numLeg = int.TryParse(Option("--legislature"), out var nl) ? nl : CommonsSource.Legislature;
        var leg = CommonsSource.Legislatures.FirstOrDefault(x => x.Numero == numLeg)
                  ?? throw new ArgumentException($"Législature {numLeg} inconnue (connues : {string.Join(", ", CommonsSource.Legislatures.Select(x => x.Numero))}).");
        var (deja, plusRecent) = await repo.LireScrutinsAsync(Chambres.Lords);
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        // Passage courant : on ne relit que les dernières semaines (la source rend toutes les divisions d'une période en une seule série de pages) ; premier import ou historique : toute la période.
        var depuis = leg.Fin is null && plusRecent is { } pr && pr >= leg.Debut ? (pr.AddDays(-8) > leg.Debut ? pr.AddDays(-8) : leg.Debut) : leg.Debut;
        var divisions = (await source.ListerDivisionsAsync(depuis, leg.Fin))
            .Where(d => !deja.Contains(LordsSource.IdScrutin(d.Id)) || d.Date >= seuil).OrderBy(d => d.Date).ThenBy(d => d.Id).Take(limite).ToList();
        Console.WriteLine($"  {divisions.Count} divisions à écrire depuis {depuis:yyyy-MM-dd} (législature {leg.Numero}).");

        var fin = leg.Fin ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var pairs = (await source.ListerPairsAsync(leg.Debut, fin)).GroupBy(p => p.Id).Select(g => g.First()).ToDictionary(p => p.Id);
        Console.WriteLine($"  {pairs.Count} pairs en exercice sur la période.");

        // Un votant absent de l'annuaire (donnée manquante côté membres) reçoit un mandat réduit à ses votes observés : jamais de vote sans siège.
        foreach (var grp in divisions.SelectMany(d => d.Content.Concat(d.NonContent).Select(v => (v, d.Date))).GroupBy(x => x.v.MemberId))
            if (!pairs.ContainsKey(grp.Key))
            {
                var v = grp.First().v;
                pairs[grp.Key] = new PairLords(grp.Key, v.Nom, v.Sigle, v.Parti, v.Couleur, grp.Min(x => x.Date), grp.Max(x => x.Date));
            }

        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var groupes = new Dictionary<string, GroupeRow>();
        var parlementaires = new List<ParlementaireRow>();
        foreach (var p in pairs.Values)
        {
            var pid = LordsSource.IdMembre(p.Id);
            // Titre inclus dans le nom (« Baroness Adams of Craigielea ») : un pair est désigné par son titre ; prénom vide, adresse « baroness-adams-of-craigielea ».
            var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, "", p.Nom, pid);
            parlementaires.Add(new ParlementaireRow(pid, Chambres.Lords, null, "", p.Nom, slug, null, null));
            if (p.Sigle is { } sg)
            {
                var gid = LordsSource.IdGroupe(sg);
                groupes[gid] = new GroupeRow(gid, Chambres.Lords, null, sg, p.Parti ?? sg, p.Couleur, CommonsSource.OrdreParti(sg));
            }
        }
        foreach (var d in divisions)
            foreach (var v in d.Content.Concat(d.NonContent))
            {
                var gid = LordsSource.IdGroupe(v.Sigle);
                if (!groupes.ContainsKey(gid)) groupes[gid] = new GroupeRow(gid, Chambres.Lords, null, v.Sigle, v.Parti, v.Couleur, CommonsSource.OrdreParti(v.Sigle));
            }

        await repo.EcrireMembresUeAsync(groupes.Values, parlementaires);   // upsert générique (le nom « Ue » est historique)
        if (leg.Fin is null) await repo.InitialiserGouvernementAsync(Chambres.Lords, LordsSource.GroupeGouvernement);
        await repo.EcrirePairsAsync(pairs.Values.Select(p => (LordsSource.IdMembre(p.Id), p.Debut, p.Fin, p.Sigle is { } sg ? LordsSource.IdGroupe(sg) : null, p.Statut)).ToList());

        var annuaire = new Annuaire(groupes.Values.ToList(), parlementaires, [], []);
        int nbScrutins = 0; long nbVotes = 0;
        foreach (var lot in divisions.Chunk(50))
        {
            var (n, v2, _) = await repo.EcrireScrutinsAsync(lot.Select(LordsSource.VersScrutin).ToList(), annuaire);
            nbScrutins += n; nbVotes += v2;
            Console.WriteLine($"  {nbScrutins}/{divisions.Count} divisions écrites…");
        }
        Console.WriteLine($"  {nbScrutins} divisions, {nbVotes} votes, {pairs.Count} pairs.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Congrès des États-Unis (Chambre des représentants + Sénat) d'après Voteview : <c>--congress N</c> (119 par défaut) ou une plage <c>107-118</c> (historique). Pour chaque Congrès : élus, appels nominaux,
/// votes de chaque élu (3 fichiers CSV). Mandats DÉDUITS des votes : un élu figure dans la liste de chaque vote tant qu'il siège (même « not voting »), donc du premier au dernier vote où il apparaît ;
/// les non-votants ne sont pas stockés (absent = absent). Congrès en cours : seuls les votes nouveaux ou de moins de 7 jours sont réécrits ; Congrès terminé : tout, mandats figés.
/// </summary>
async Task<int> ImporterEtatsUnisAsync()
{
    Console.WriteLine("=== Congrès des États-Unis (Voteview) ===");
    var runId = await repo.DemarrerAsync("US");
    try
    {
        var spec = Option("--congress") ?? UsSource.Courant.ToString();
        var bornes = spec.Split('-', 2).Select(int.Parse).ToArray();
        var congres = Enumerable.Range(bornes[0], (bornes.Length > 1 ? bornes[1] : bornes[0]) - bornes[0] + 1).ToList();
        using var source = new UsSource();
        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        int nbScrutins = 0; long nbVotes = 0;

        foreach (var c in congres)
        {
            var terminee = c < UsSource.Courant;
            var (membres, appels, codes) = await source.LireCongresAsync(c);
            Console.WriteLine($"  {c}e Congrès : {membres.Count} élus, {appels.Count} votes nominaux, {codes.Count:N0} lignes de vote.");

            // Annuaire : groupes (partis) et élus par chambre.
            var groupes = new Dictionary<string, GroupeRow>();
            var parlementaires = new List<ParlementaireRow>();
            var groupeDe = new Dictionary<string, Dictionary<string, string>>();   // chambre -> icpsr -> groupe
            foreach (var m in membres)
            {
                var (idParti, sigle, libelle, couleur) = UsSource.Parti(m.CodeParti);
                var gid = UsSource.IdGroupe(m.Chambre, idParti);
                groupes[gid] = new GroupeRow(gid, m.Chambre, null, sigle, libelle, couleur, UsSource.OrdreParti(idParti));
                var pid = UsSource.IdMembre(m.Chambre, m.Icpsr);
                var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, m.Prenom, m.Nom, pid);
                parlementaires.Add(new ParlementaireRow(pid, m.Chambre, null, m.Prenom, m.Nom, slug, m.Etat, m.Circonscription));
                if (!groupeDe.TryGetValue(m.Chambre, out var d)) groupeDe[m.Chambre] = d = new();
                d[m.Icpsr] = gid;
            }
            await repo.EcrireMembresUeAsync(groupes.Values, parlementaires);   // upsert générique (le nom « Ue » est historique)
            var annuaire = new Annuaire(groupes.Values.ToList(), parlementaires, [], []);

            foreach (var chambre in new[] { Chambres.UsHouse, Chambres.UsSenate })
            {
                var (deja, plusRecent) = await repo.LireScrutinsAsync(chambre);
                // Chambre : SOURCE OFFICIELLE (XML du greffe, un fichier par vote) ; Sénat : Voteview (senate.gov refuse les robots).
                // 107e Congrès (2001-2002) : les XML du greffe n'ont pas d'identifiant d'élu (« name-id ») : aucun représentant ne peut y être relié à sa fiche. Repli sur Voteview pour cette seule période.
                if (chambre == Chambres.UsHouse && c >= 108)
                {
                    var gdH = groupeDe.GetValueOrDefault(chambre) ?? new();
                    var icpsrDe = membres.Where(m => m.Chambre == chambre && m.Bioguide.Length > 0).GroupBy(m => m.Bioguide).ToDictionary(g => g.Key, g => g.First().Icpsr, StringComparer.OrdinalIgnoreCase);
                    var vusH = new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();
                    var inconnusH = new HashSet<string>();
                    var ecritsH = 0;
                    using var clerk = new HouseClerkSource();
                    var annee1 = HouseClerkSource.PremiereAnnee(c);
                    for (var annee = annee1; annee <= Math.Min(annee1 + 1, DateTime.UtcNow.Year); annee++)
                    {
                        var (decalage, dernier) = await repo.NumerotationAsync(chambre, c, new DateOnly(annee, 1, 1));
                        var lot = new List<(AppelChambre A, int Numero)>();
                        async Task VerserAsync()
                        {
                            if (lot.Count == 0) return;
                            var sc = lot.Select(x => HouseClerkSource.VersScrutin(x.A, x.Numero, icpsrDe, gdH, inconnusH)).ToList();
                            var (n, v2, _) = await repo.EcrireScrutinsAsync(sc, annuaire);
                            nbScrutins += n; nbVotes += v2; ecritsH += n;
                            lot.Clear();
                        }
                        for (var roll = dernier + 1; ; roll++)
                        {
                            var a = await clerk.LireAsync(annee, roll);
                            if (a is null) break;
                            await Task.Delay(100);   // politesse envers le greffe
                            if (!HouseClerkSource.EstUnVotePourContre(a)) continue;
                            lot.Add((a, decalage + a.Numero));
                            foreach (var (bio, _) in a.Votes)
                            {
                                if (!icpsrDe.TryGetValue(bio, out var ic) || !gdH.TryGetValue(ic, out var g)) continue;
                                var pid = UsSource.IdMembre(chambre, ic);
                                vusH[pid] = vusH.TryGetValue(pid, out var v) ? (a.Date < v.Premier ? a.Date : v.Premier, a.Date >= v.Dernier ? a.Date : v.Dernier, g) : (a.Date, a.Date, g);
                            }
                            if (lot.Count >= 100) await VerserAsync();
                        }
                        await VerserAsync();
                    }
                    // Mandats déduits des seuls votes NOUVEAUX, fusionnés avec l'existant (plusRecent = date du dernier vote déjà en base).
                    if (vusH.Count > 0) await repo.EcrireMandatsDeduitsAsync(chambre, c, vusH, plusRecent, terminee);
                    Console.WriteLine($"    {chambre} : {ecritsH} votes écrits (greffe), {vusH.Count} élus avec mandat" + (inconnusH.Count > 0 ? $", {inconnusH.Count} représentant(s) du greffe sans fiche d'élu." : "."));
                    continue;
                }
                var appelsCh = appels.Where(a => a.Chambre == chambre).ToList();
                var codesParAppel = codes.Where(x => x.Chambre == chambre).GroupBy(x => x.Numero).ToDictionary(g => g.Key, g => (IReadOnlyList<CodeVoteUs>)g.ToList());
                var dates = appelsCh.ToDictionary(a => a.Numero, a => a.Date);
                var gd = groupeDe.GetValueOrDefault(chambre) ?? new();

                // Mandats déduits de TOUS les votes du Congrès (pas seulement ceux réécrits) : premier et dernier vote où l'élu figure.
                var vus = new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();
                var inconnus = new HashSet<string>();
                foreach (var x in codes.Where(x => x.Chambre == chambre && x.Code != 0))
                {
                    if (!dates.TryGetValue(x.Numero, out var date)) continue;
                    // Un identifiant de vote absent du fichier des élus (la source n'en fournit pas le nom) n'aura ni fiche ni mandat : écarté, compté plus bas.
                    if (!gd.TryGetValue(x.Icpsr, out var g)) { inconnus.Add(x.Icpsr); continue; }
                    var pid = UsSource.IdMembre(chambre, x.Icpsr);
                    vus[pid] = vus.TryGetValue(pid, out var v) ? (date < v.Premier ? date : v.Premier, date >= v.Dernier ? date : v.Dernier, g) : (date, date, g);
                }

                var aEcrire = appelsCh.Where(a => !deja.Contains(UsSource.IdScrutin(chambre, c, a.Numero)) || (!terminee && a.Date >= seuil)).OrderBy(a => a.Date).ThenBy(a => a.Numero).ToList();
                foreach (var lot in aEcrire.Chunk(200))
                {
                    var scrutins = lot.Select(a => UsSource.VersScrutin(a, codesParAppel.GetValueOrDefault(a.Numero) ?? [], gd)).ToList();
                    var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
                    nbScrutins += n; nbVotes += v2;
                }
                // Le fichier du Congrès est relu en ENTIER à chaque passage : les mandats déduits sont donc autoritaires (ancienPlusRecent = null : fin ouverte pour qui figure au dernier vote).
                if (vus.Count > 0) await repo.EcrireMandatsDeduitsAsync(chambre, c, vus, null, terminee);
                Console.WriteLine($"    {chambre} : {aEcrire.Count} votes écrits, {vus.Count} élus avec mandat" + (inconnus.Count > 0 ? $", {inconnus.Count} identifiant(s) de vote sans fiche d'élu ignoré(s)." : "."));
            }
        }
        Console.WriteLine($"  {nbScrutins} votes nominaux, {nbVotes:N0} votes individuels.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Sénat d'Italie (SPARQL officiel) : <c>italie --chambre senat [--legislature N|17-18] [--tout]</c>. Contrairement à la Chambre, la source donne les MANDATS (début, fin) et les groupes DATÉS : ils sont
/// écrits tels quels (rien n'est déduit des votes) et chaque vote prend le groupe du sénateur À LA DATE du vote. Par défaut seulement les votes FINAUX ; <c>--tout</c> importe aussi amendements et articles.
/// Les sénateurs qui n'ont ni voté ni été en congé ne figurent dans aucune liste : leur absence se déduit des mandats (absent = absent).
/// </summary>
async Task<int> ImporterItalieSenatAsync()
{
    Console.WriteLine("=== Sénat d'Italie (SPARQL officiel) ===");
    var runId = await repo.DemarrerAsync("IT-SENAT");
    try
    {
        var spec = Option("--legislature") ?? ItalySenateSource.Courante.ToString();
        var bornes = spec.Split('-', 2).Select(int.Parse).ToArray();
        var legislatures = Enumerable.Range(bornes[0], (bornes.Length > 1 ? bornes[1] : bornes[0]) - bornes[0] + 1).ToList();
        var tout = argv.Contains("--tout");
        using var source = new ItalySenateSource();
        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        int nbScrutins = 0; long nbVotes = 0;

        foreach (var l in legislatures)
        {
            if (!ItalySenateSource.Legislatures.TryGetValue(l, out var b)) throw new InvalidOperationException($"Législature {l} inconnue (bornes à déclarer dans ItalySenateSource.Legislatures).");
            var terminee = b.Fin is not null;
            var fin = b.Fin ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var senateurs = await source.LireSenateursAsync(l);
            var adesioni = await source.LireAdesioniAsync(l);
            var noms = await source.LireDenominazioniAsync(l);
            var groupes = adesioni.Select(a => a.GroupeNumero).Distinct().Select(g => ItalySenateSource.Groupe(g, l, noms, fin)).ToList();
            var parlementaires = senateurs.Select(s =>
            {
                var pid = ItalySenateSource.IdMembre(s.Id);
                var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, s.Prenom, s.Nom, pid);
                return new ParlementaireRow(pid, Chambres.ItSenate, null, s.Prenom, s.Nom, slug, null, null);
            }).ToList();
            var connus = senateurs.Select(s => s.Id).ToHashSet();
            var mandats = senateurs.Select(s => new MandatRow(ItalySenateSource.IdMembre(s.Id), l, s.Debut, s.Fin)).ToList();
            var appartenances = adesioni.Where(a => connus.Contains(a.SenateurId))
                .Select(a => new AppartenanceRow(ItalySenateSource.IdMembre(a.SenateurId), ItalySenateSource.IdGroupe(l, a.GroupeNumero), a.Debut, a.Fin)).ToList();
            await repo.EcrireAnnuaireAsync(new Annuaire(groupes, parlementaires, mandats, appartenances), Chambres.ItSenate, [l]);
            var annuaire = new Annuaire(groupes, parlementaires, [], []);
            var (deja, _) = await repo.LireScrutinsAsync(Chambres.ItSenate);

            var votazioni = await source.ListerVotazioniAsync(l, b.Debut, fin, tout);
            var aEcrire = votazioni.Where(v => !deja.Contains(ItalySenateSource.IdScrutin(l, ItalySenateSource.Numero(v))) || (!terminee && v.Date >= seuil)).ToList();
            Console.WriteLine($"  {l}e législature : {senateurs.Count} sénateurs, {groupes.Count} groupes, {votazioni.Count} votations ({(tout ? "toutes" : "votes finaux")}), {aEcrire.Count} à écrire.");

            var inconnus = new HashSet<string>();
            var fait = 0;
            foreach (var lot in aEcrire.Chunk(20))
            {
                var votes = await source.LireVotesAsync(lot.Select(v => v.Uri).ToList());
                var parUri = votes.GroupBy(x => x.VotazioneUri).ToDictionary(g => g.Key, g => (IReadOnlyList<VotoSen>)g.ToList());
                var scrutins = lot.Select(v => ItalySenateSource.VersScrutin(v, parUri.GetValueOrDefault(v.Uri) ?? [], connus, inconnus, (s, d) => ItalySenateSource.GroupeA(adesioni, s, d))).ToList();
                var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
                nbScrutins += n; nbVotes += v2; fait += lot.Length;
                if (fait % 100 < 20) Console.WriteLine($"    {fait}/{aEcrire.Count} votations…");
                await Task.Delay(300);   // politesse envers le point d'accès
            }
            if (inconnus.Count > 0) Console.WriteLine($"    {inconnus.Count} identifiant(s) de vote sans fiche de sénateur ignoré(s).");
        }
        Console.WriteLine($"  {nbScrutins} votations, {nbVotes:N0} votes individuels.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>Votations populaires fédérales suisses depuis 2000 (jeu Swissvotes, CC BY 4.0) : voir <see cref="VotationsSource"/>.</summary>
async Task<int> ImporterVotationsAsync()
{
    Console.WriteLine("=== Suisse : votations populaires fédérales (Swissvotes) ===");
    var runId = await repo.DemarrerAsync("CH");
    try
    {
        var n = await VotationsSource.ExecuterAsync(connectionString);
        Console.WriteLine($"  {n} votations écrites (depuis 2000).");
        await repo.TerminerAsync(runId, true, n, 0, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Assemblée fédérale suisse (service OData des Services du Parlement) : <c>--legislature N</c> ou plage <c>49-51</c> (la plus récente par défaut). Les deux conseils sont dans le même flux : le conseil
/// d'un vote se DÉDUIT de l'annuaire des mandats. Totaux et résultat CALCULÉS d'après les bulletins (la source n'en donne pas). Mandats datés fournis par l'annuaire ; groupes DÉDUITS des bulletins.
/// Lecture incrémentale : un vote déjà en base n'est relu que s'il a moins de 7 jours.
/// </summary>
async Task<int> ImporterSuisseAsync()
{
    Console.WriteLine("=== Suisse : Conseil national et Conseil des États (service OData du Parlement) ===");
    var runId = await repo.DemarrerAsync("CH");
    try
    {
        using var source = new SwitzerlandSource();
        var spec = Option("--legislature");
        var bornes = spec is null ? [await source.LegislatureCouranteAsync()] : spec.Split('-', 2).Select(int.Parse).ToArray();
        var legislatures = Enumerable.Range(bornes[0], (bornes.Length > 1 ? bornes[1] : bornes[0]) - bornes[0] + 1).ToList();
        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        Console.WriteLine("  Annuaire des conseillers…");
        var mandatsTous = await source.LireMandatsAsync();
        var parPersonne = mandatsTous.ToLookup(m => m.Personne);
        var dejaTous = new Dictionary<string, HashSet<string>>();
        foreach (var ch in new[] { Chambres.ChNr, Chambres.ChSr }) dejaTous[ch] = (await repo.LireScrutinsAsync(ch)).Item1.ToHashSet();
        int nbScrutins = 0; long nbVotes = 0;

        // Titres officiels en allemand et en italien. « --titres » : ne fait que cela (rattrapage, sans relire les bulletins).
        var nbTitres = 0;
        async Task TitresAsync(int leg)
        {
            static List<(long, string)> Titres(IEnumerable<VoteCh> votes) =>
                votes.Select(v => (v.Id, Titre: SwitzerlandSource.Titre(v))).Where(x => x.Titre is not null).Select(x => (x.Id, x.Titre!)).ToList();
            foreach (var langue in new[] { "de", "it" })
            {
                var n = await repo.MettreTitresChAsync(Chambres.ChNr, langue, Titres(await source.LireVotesAsync(leg, langue.ToUpperInvariant())));
                if (config["Parlament:ApiKey"] is { Length: > 0 } cleApi)
                {
                    source.UtiliserCle(cleApi);
                    var (d, f) = await source.BornesLegislatureAsync(leg);
                    n += await repo.MettreTitresChAsync(Chambres.ChSr, langue, Titres(await source.LireVotesCsAsync(leg, d, f, langue)));
                }
                Console.WriteLine($"  Législature {leg} : {n} titre(s) officiel(s) « {langue} » mis à jour.");
                nbTitres += n;
            }
        }
        if (argv.Contains("--titres"))
        {
            foreach (var leg in legislatures) await TitresAsync(leg);
            await repo.TerminerAsync(runId, true, nbTitres, 0, "titres officiels de et it");
            return 0;
        }

        foreach (var leg in legislatures)
        {
            var votes = await source.LireVotesAsync(leg);
            if (votes.Count == 0) { Console.WriteLine($"  Législature {leg} : aucun vote."); continue; }
            // Bulletins de TOUS les votes de la législature (environ 500 000 lignes pour 4 200 votes) : l'annuaire et les groupes en dépendent, on les lit avant d'écrire.
            var bulletins = new Dictionary<long, List<BulletinCh>>();
            var intern = new Dictionary<string, string>();
            string I(string s) => intern.TryGetValue(s, out var v) ? v : intern[s] = s;
            var ids = votes.Select(v => v.Id).ToList();
            var lus = 0;
            foreach (var lot in ids.Chunk(40))
            {
                foreach (var b in await source.LireBulletinsAsync(lot))
                {
                    var c = b with { Prenom = I(b.Prenom), Nom = I(b.Nom), Canton = I(b.Canton), GroupeCode = I(b.GroupeCode), GroupeNom = I(b.GroupeNom), GroupeCouleur = b.GroupeCouleur is null ? null : I(b.GroupeCouleur) };
                    if (!bulletins.TryGetValue(c.IdVote, out var l)) bulletins[c.IdVote] = l = [];
                    l.Add(c);
                }
                lus += lot.Length;
                if (lus % 800 < 40) Console.WriteLine($"    {lus}/{ids.Count} votes lus…");
            }

            // Conseil de chaque vote (déduit de l'annuaire) ; les votes mêlant les deux conseils (Assemblée fédérale réunie) ou sans mandat connu ne sont pas importés.
            var parConseil = new Dictionary<string, List<VoteCh>> { ["CN"] = [], ["CE"] = [] };
            int mixtes = 0, sansBulletin = 0;
            foreach (var v in votes)
            {
                if (!bulletins.TryGetValue(v.Id, out var bs)) { sansBulletin++; continue; }
                var conseil = SwitzerlandSource.ConseilDuVote(bs, v.Date, parPersonne);
                if (conseil is null) mixtes++; else parConseil[conseil].Add(v);
            }
            Console.WriteLine($"  Législature {leg} : {votes.Count} votes, {parConseil["CN"].Count} au Conseil national, {parConseil["CE"].Count} au Conseil des États, {mixtes} non importés (conseils mêlés ou mandats inconnus), {sansBulletin} sans bulletin.");
            var debut = votes.Min(v => v.Date); var finSpan = votes.Max(v => v.Date);

            var annuairesParConseil = new Dictionary<string, Annuaire>();
            foreach (var conseil in new[] { "CN", "CE" })
            {
                var chambre = SwitzerlandSource.IdChambre(conseil);
                var vs = parConseil[conseil];
                if (vs.Count == 0) continue;
                var bs = vs.SelectMany(v => bulletins[v.Id].Select(b => (V: v, B: b))).ToList();
                var groupes = bs.Where(x => x.B.GroupeCode.Length > 0).GroupBy(x => x.B.GroupeCode)
                    .Select(g => SwitzerlandSource.Groupe(conseil, leg, g.Key, g.First().B.GroupeNom, g.First().B.GroupeCouleur)).ToList();
                // Mandats du conseil qui chevauchent la période des votes (législature), avec leurs dates officielles.
                var stints = mandatsTous.Where(m => m.Conseil == conseil && m.Debut <= finSpan && (m.Fin is null || m.Fin >= debut)).ToList();
                var personnes = stints.Select(m => m.Personne).Concat(bs.Select(x => x.B.Personne)).Distinct().ToList();
                var noms = bs.GroupBy(x => x.B.Personne).ToDictionary(g => g.Key, g => (g.First().B.Prenom, g.First().B.Nom, g.First().B.Canton));
                var parlementaires = personnes.Select(p =>
                {
                    var (prenom, nom, canton) = noms.TryGetValue(p, out var n) ? n : stints.Where(s => s.Personne == p).Select(s => (s.Prenom, s.Nom, s.Canton)).First();
                    var pid = SwitzerlandSource.IdMembre(conseil, p);
                    var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, prenom, nom, pid);
                    return new ParlementaireRow(pid, chambre, null, prenom, nom, slug, canton, null);
                }).ToList();
                var mandats = stints.Select(m => new MandatRow(SwitzerlandSource.IdMembre(conseil, m.Personne), leg, m.Debut, m.Fin)).ToList();
                var appartenances = SwitzerlandSource.AppartenancesDeduites(conseil, leg, bs.Select(x => (x.B.Personne, x.V.Date, x.B.GroupeCode)));
                await repo.EcrireAnnuaireAsync(new Annuaire(groupes, parlementaires, mandats, appartenances), chambre, [leg]);
                annuairesParConseil[conseil] = new Annuaire(groupes, parlementaires, [], []);
            }

            var annuaire = new Annuaire(annuairesParConseil.Values.SelectMany(a => a.Groupes).ToList(), annuairesParConseil.Values.SelectMany(a => a.Parlementaires).ToList(), [], []);
            foreach (var conseil in new[] { "CN", "CE" })
            {
                var chambre = SwitzerlandSource.IdChambre(conseil);
                var connus = parlementairesDe(annuairesParConseil, conseil);
                var inconnus = new HashSet<int>();
                var aEcrire = parConseil[conseil].Where(v => !dejaTous[chambre].Contains(SwitzerlandSource.IdScrutin(conseil, leg, v.Id)) || v.Date >= seuil).ToList();
                foreach (var lot in aEcrire.Chunk(100))
                {
                    var scrutins = lot.Select(v => SwitzerlandSource.VersScrutin(v, conseil, bulletins[v.Id], connus, inconnus)).ToList();
                    var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
                    nbScrutins += n; nbVotes += v2;
                }
                Console.WriteLine($"    {chambre} : {aEcrire.Count} vote(s) écrit(s).");
                if (inconnus.Count > 0) Console.WriteLine($"    {inconnus.Count} conseiller(s) sans fiche ignoré(s).");
            }

            // Conseil des États : absent du flux OData, lu dans l'API à clé (Parlament:ApiKey, jamais commitée). Sans clé : on le dit, le Conseil national est importé quand même.
            var cle = config["Parlament:ApiKey"];
            if (string.IsNullOrWhiteSpace(cle)) { Console.WriteLine("    Conseil des États ignoré : clé « Parlament:ApiKey » absente."); continue; }
            source.UtiliserCle(cle);
            var (du, au) = await source.BornesLegislatureAsync(leg);
            var votesCs = await source.LireVotesCsAsync(leg, du, au);
            Console.WriteLine($"    Conseil des États : {votesCs.Count} votes dans la législature {leg}.");
            if (votesCs.Count == 0) continue;
            var bulletinsCs = new Dictionary<long, IReadOnlyList<BulletinCh>>();
            foreach (var v in votesCs)
            {
                bulletinsCs[v.Id] = await source.LireBulletinsCsAsync(v.Id);
                if (bulletinsCs.Count % 500 == 0) Console.WriteLine($"      {bulletinsCs.Count}/{votesCs.Count} votes lus…");
            }
            {
                const string ce = "CE";
                var chambre = SwitzerlandSource.IdChambre(ce);
                var bs = votesCs.SelectMany(v => bulletinsCs[v.Id].Select(b => (V: v, B: b))).ToList();
                var groupes = bs.Where(x => x.B.GroupeCode.Length > 0).GroupBy(x => x.B.GroupeCode)
                    .Select(g => SwitzerlandSource.Groupe(ce, leg, g.Key, g.First().B.GroupeNom, null)).ToList();
                var debutCs = votesCs.Min(v => v.Date); var finCs = votesCs.Max(v => v.Date);
                var stints = mandatsTous.Where(m => m.Conseil == ce && m.Debut <= finCs && (m.Fin is null || m.Fin >= debutCs)).ToList();
                var noms = bs.GroupBy(x => x.B.Personne).ToDictionary(g => g.Key, g => (g.First().B.Prenom, g.First().B.Nom, g.First().B.Canton));
                var parlementaires = stints.Select(m => m.Personne).Concat(noms.Keys).Distinct().Select(p =>
                {
                    var (prenom, nom, canton) = noms.TryGetValue(p, out var n) ? n : stints.Where(s => s.Personne == p).Select(s => (s.Prenom, s.Nom, s.Canton)).First();
                    var pid = SwitzerlandSource.IdMembre(ce, p);
                    var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, prenom, nom, pid);
                    return new ParlementaireRow(pid, chambre, null, prenom, nom, slug, canton, null);
                }).ToList();
                var mandats = stints.Select(m => new MandatRow(SwitzerlandSource.IdMembre(ce, m.Personne), leg, m.Debut, m.Fin)).ToList();
                var appartenances = SwitzerlandSource.AppartenancesDeduites(ce, leg, bs.Select(x => (x.B.Personne, x.V.Date, x.B.GroupeCode)));
                var annuaireCs = new Annuaire(groupes, parlementaires, mandats, appartenances);
                await repo.EcrireAnnuaireAsync(annuaireCs, chambre, [leg]);
                var connus = parlementaires.Select(p => int.Parse(p.Id[(p.Id.LastIndexOf('-') + 1)..])).ToHashSet();
                var inconnus = new HashSet<int>();
                var dejaCs = (await repo.LireScrutinsAsync(chambre)).Item1.ToHashSet();
                var aEcrire = votesCs.Where(v => !dejaCs.Contains(SwitzerlandSource.IdScrutin(ce, leg, v.Id)) || v.Date >= seuil).ToList();
                foreach (var lot in aEcrire.Chunk(100))
                {
                    var scrutins = lot.Select(v => SwitzerlandSource.VersScrutin(v, ce, bulletinsCs[v.Id], connus, inconnus, totauxOfficiels: true)).ToList();
                    var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaireCs);
                    nbScrutins += n; nbVotes += v2;
                }
                Console.WriteLine($"    {chambre} : {aEcrire.Count} vote(s) écrit(s).");
                if (inconnus.Count > 0) Console.WriteLine($"    {inconnus.Count} conseiller(s) sans fiche ignoré(s).");
            }
        }
        Console.WriteLine($"  {nbScrutins} votes, {nbVotes:N0} bulletins exprimés.");
        foreach (var leg in legislatures) await TitresAsync(leg);
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }

    // Identifiants de conseillers (numéro de personne) connus pour un conseil : ceux de l'annuaire qu'on vient d'écrire.
    static HashSet<int> parlementairesDe(Dictionary<string, Annuaire> a, string conseil) =>
        a.TryGetValue(conseil, out var an) ? an.Parlementaires.Select(p => int.Parse(p.Id[(p.Id.LastIndexOf('-') + 1)..])).ToHashSet() : [];
}

/// <summary>
/// Chambre des communes du Canada (données ouvertes officielles) : <c>--legislature N</c> ou plage <c>43-44</c> (la 45e par défaut). Annuaire daté (mandats, caucus), puis liste des votes
/// de chaque session et détail de chaque division. Les absents se déduisent des mandats ; les jumelés ne sont pas des votes (dits dans la note). Lecture incrémentale : une division déjà en base
/// n'est relue que si elle a moins de 7 jours. Une division dont le détail est introuvable est ignorée (un décompte sans noms ferait croire à des absents).
/// </summary>
async Task<int> ImporterCanadaAsync()
{
    Console.WriteLine("=== Chambre des communes du Canada (données ouvertes officielles) ===");
    var runId = await repo.DemarrerAsync("CA");
    try
    {
        var spec = Option("--legislature") ?? CanadaSource.Courante.ToString();
        var bornes = spec.Split('-', 2).Select(int.Parse).ToArray();
        var legislatures = Enumerable.Range(bornes[0], (bornes.Length > 1 ? bornes[1] : bornes[0]) - bornes[0] + 1).ToList();
        using var source = new CanadaSource();
        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        int nbScrutins = 0; long nbVotes = 0;

        foreach (var l in legislatures)
        {
            var membres = await source.LireMembresAsync(l);
            var caucus = membres.SelectMany(x => x.Partis).Select(p => p.Nom).Distinct().Select(n => CanadaSource.Groupe(l, n)).ToList();
            var parlementaires = membres.Select(x =>
            {
                var pid = CanadaSource.IdMembre(x.PersonId);
                var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, x.Prenom, x.Nom, pid);
                return new ParlementaireRow(pid, Chambres.CaCommons, null, x.Prenom, x.Nom, slug, x.Province, x.Circonscription);
            }).ToList();
            var mandats = membres.Select(x => new MandatRow(CanadaSource.IdMembre(x.PersonId), l, x.Debut, x.Fin)).ToList();
            var appartenances = membres.SelectMany(x => x.Partis.Select(p => new AppartenanceRow(CanadaSource.IdMembre(x.PersonId), CanadaSource.IdGroupe(l, p.Nom), p.Debut, p.Fin))).ToList();
            await repo.EcrireAnnuaireAsync(new Annuaire(caucus, parlementaires, mandats, appartenances), Chambres.CaCommons, [l]);
            var annuaire = new Annuaire(caucus, parlementaires, [], []);
            var (deja, _) = await repo.LireScrutinsAsync(Chambres.CaCommons);
            var parId = membres.ToDictionary(x => x.PersonId);
            Console.WriteLine($"  Législature {l} : {membres.Count} députés, {caucus.Count} caucus.");

            for (var session = 1; session <= 6; session++)
            {
                var divisions = await source.ListerDivisionsAsync(l, session);
                if (divisions.Count == 0) break;
                var terminee = membres.All(x => x.Fin is not null);
                var aEcrire = divisions.Where(d => !deja.Contains(CanadaSource.IdScrutin(l, CanadaSource.Numero(d))) || (!terminee && DateOnly.FromDateTime(d.DateHeure) >= seuil)).ToList();
                Console.WriteLine($"    Session {l}-{session} : {divisions.Count} divisions, {aEcrire.Count} à écrire.");
                var inconnus = new HashSet<int>();
                var lot = new List<ScrutinAvecVotes>();
                foreach (var d in aEcrire)
                {
                    var bulletins = await source.LireBulletinsAsync(d);
                    if (bulletins is null) { Console.WriteLine($"      division {d.Numero} : détail introuvable, ignorée."); continue; }
                    lot.Add(CanadaSource.VersScrutin(d, bulletins, parId, inconnus));
                    if (lot.Count >= 50) { var (n, v2, _) = await repo.EcrireScrutinsAsync(lot, annuaire); nbScrutins += n; nbVotes += v2; lot.Clear(); }
                    await Task.Delay(150);   // politesse envers le serveur de la Chambre
                }
                if (lot.Count > 0) { var (n, v2, _) = await repo.EcrireScrutinsAsync(lot, annuaire); nbScrutins += n; nbVotes += v2; }
                if (inconnus.Count > 0) Console.WriteLine($"      {inconnus.Count} identifiant(s) de député sans fiche ignoré(s).");
            }
        }
        Console.WriteLine($"  {nbScrutins} divisions, {nbVotes:N0} votes individuels.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Sénat du Canada (site officiel <c>sencanada.ca</c>, pages HTML : aucun jeu de données ouvertes pour les votes) : <c>--chambre senat</c>, <c>--legislature N</c> ou plage <c>43-44</c> (la 45e par défaut).
/// Pour chaque session : liste des votes puis tableau de CHAQUE vote (tous les sénateurs en fonction, une case cochée pour Yea / Nay / Abstention). Pas d'annuaire daté : les mandats et groupes se
/// DÉDUISENT des listes (premier et dernier vote où le sénateur figure), comme pour l'Union européenne. Un sénateur listé sans case n'a pas voté : absent, non stocké. Lecture incrémentale :
/// un vote déjà en base n'est relu que s'il a moins de 7 jours (législature en cours). Une page de vote introuvable est ignorée (un décompte sans noms ferait croire à des absents).
/// </summary>
async Task<int> ImporterCanadaSenatAsync()
{
    Console.WriteLine("=== Sénat du Canada (site officiel sencanada.ca) ===");
    var runId = await repo.DemarrerAsync("CA-SENAT");
    try
    {
        var spec = Option("--legislature") ?? CanadaSource.Courante.ToString();
        var bornes = spec.Split('-', 2).Select(int.Parse).ToArray();
        var legislatures = Enumerable.Range(bornes[0], (bornes.Length > 1 ? bornes[1] : bornes[0]) - bornes[0] + 1).ToList();
        using var source = new CanadaSenatSource();
        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        var (deja, _) = await repo.LireScrutinsAsync(Chambres.CaSenate);
        int nbScrutins = 0; long nbVotes = 0;

        foreach (var l in legislatures)
        {
            // Législature close : les mandats s'écrivent une fois à la fin (début = premier vote, fin = dernier) ; en cours : après chaque lot, le mandat reste ouvert tant que le sénateur figure dans le vote le plus récent.
            var terminee = l < CanadaSource.Courante;
            var aLire = new List<VoteSenatCa>();
            for (var session = 1; session <= 6; session++)
            {
                var votes = await source.ListerVotesAsync(l, session);
                if (votes.Count == 0) break;
                // La source saute parfois un rang (vote jamais publié dans la liste) : dit au journal, dans la méthodologie.
                var trous = Enumerable.Range(1, votes.Max(v => v.Ordre)).Except(votes.Select(v => v.Ordre)).ToList();
                var nouveaux = votes.Where(v => !deja.Contains(CanadaSenatSource.IdScrutin(l, CanadaSenatSource.Numero(v))) || (!terminee && v.Date >= seuil)).ToList();
                Console.WriteLine($"  Session {l}-{session} : {votes.Count} votes, {nouveaux.Count} à écrire" + (trous.Count > 0 ? $" (rang(s) non publié(s) : {string.Join(", ", trous)})." : "."));
                aLire.AddRange(nouveaux);
            }

            var groupes = new Dictionary<string, GroupeRow>();
            var parlementaires = new Dictionary<string, ParlementaireRow>();
            var vusTotal = new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();
            // Du plus ancien au plus récent : la reconstruction des mandats suit l'ordre du temps.
            foreach (var lot in aLire.OrderBy(v => v.Date).ThenBy(v => v.Id).Chunk(25))
            {
                var scrutins = new List<ScrutinAvecVotes>();
                var vus = terminee ? vusTotal : new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();
                foreach (var v in lot)
                {
                    var bulletins = await source.LireBulletinsAsync(v);
                    if (bulletins is null || bulletins.Count == 0) { Console.WriteLine($"      vote {v.Id} ({v.Date:yyyy-MM-dd}) : tableau introuvable, ignoré."); continue; }
                    scrutins.Add(CanadaSenatSource.VersScrutin(v, bulletins));
                    // Tous les sénateurs en fonction ce jour-là figurent dans le tableau (avec ou sans case cochée).
                    foreach (var b in bulletins)
                    {
                        var gid = CanadaSenatSource.IdGroupe(l, b.Groupe);
                        groupes.TryAdd(gid, CanadaSenatSource.Groupe(l, b.Groupe));
                        var pid = CanadaSenatSource.IdMembre(b.SenateurId);
                        if (!parlementaires.ContainsKey(pid))
                        {
                            var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, b.Prenom, b.Nom, pid);
                            parlementaires[pid] = new ParlementaireRow(pid, Chambres.CaSenate, null, b.Prenom, b.Nom, slug, b.Province, null);
                        }
                        vus[pid] = vus.TryGetValue(pid, out var x)
                            ? (v.Date < x.Premier ? v.Date : x.Premier, v.Date >= x.Dernier ? v.Date : x.Dernier, v.Date >= x.Dernier ? gid : x.GroupeId)
                            : (v.Date, v.Date, gid);
                    }
                    await Task.Delay(200);   // politesse envers le site du Sénat
                }
                if (scrutins.Count == 0) continue;
                await repo.EcrireMembresUeAsync(groupes.Values, parlementaires.Values);   // upsert générique (le nom « Ue » est historique)
                var annuaire = new Annuaire(groupes.Values.ToList(), parlementaires.Values.ToList(), [], []);
                var (_, ancienPlusRecent) = await repo.LireScrutinsAsync(Chambres.CaSenate);
                var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
                if (!terminee) await repo.EcrireMandatsDeduitsAsync(Chambres.CaSenate, l, vus, ancienPlusRecent);
                nbScrutins += n; nbVotes += v2;
                Console.WriteLine($"  Législature {l} : {nbScrutins}/{aLire.Count} votes écrits…");
            }
            if (terminee && vusTotal.Count > 0) await repo.EcrireMandatsDeduitsAsync(Chambres.CaSenate, l, vusTotal, null, terminee: true);
            Console.WriteLine($"  Législature {l} : {parlementaires.Count} sénateurs, {groupes.Count} groupes.");
        }
        Console.WriteLine($"  {nbScrutins} votes, {nbVotes:N0} votes individuels.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Parlement d'Irlande (API officielle de l'Oireachtas) : <c>--chambre dail|seanad</c> (Dáil par défaut), <c>--mandature N</c> ou plage <c>32-33</c> (la plus récente par défaut).
/// Chaque division arrive avec ses listes Tá / Níl / Staon ; mandats et partis DATÉS fournis par l'annuaire des membres : rien n'est déduit des votes, et les absents se déduisent des mandats.
/// Lecture incrémentale : une division déjà en base n'est relue que si elle a moins de 7 jours.
/// </summary>
async Task<int> ImporterIrlandeAsync()
{
    var maison = Option("--chambre") == "seanad" ? IrelandSource.Seanad : IrelandSource.Dail;
    var chambre = IrelandSource.IdChambre(maison);
    Console.WriteLine($"=== Irlande : {(maison == IrelandSource.Seanad ? "Seanad Éireann" : "Dáil Éireann")} (API officielle de l'Oireachtas) ===");
    var runId = await repo.DemarrerAsync(maison == IrelandSource.Seanad ? "IE-SEANAD" : "IE-DAIL");
    try
    {
        using var source = new IrelandSource();
        var mandatures = await source.ListerMandaturesAsync(maison);
        if (mandatures.Count == 0) throw new InvalidOperationException("Aucune mandature publiée par l'API.");
        var spec = Option("--mandature");
        var bornes = spec is null ? [mandatures[0].Numero] : spec.Split('-', 2).Select(int.Parse).ToArray();
        var voulues = mandatures.Where(m => m.Numero >= bornes[0] && m.Numero <= (bornes.Length > 1 ? bornes[1] : bornes[0])).OrderBy(m => m.Numero).ToList();
        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        int nbScrutins = 0; long nbVotes = 0;

        foreach (var m in voulues)
        {
            var terminee = m.Fin is not null;
            var membres = await source.LireMembresAsync(maison, m.Numero);
            var parParti = membres.SelectMany(x => x.Partis).GroupBy(p => p.Code).Select(g => IrelandSource.Groupe(maison, m.Numero, g.First())).ToList();
            var parlementaires = membres.Select(x =>
            {
                var pid = IrelandSource.IdMembre(maison, x.Code);
                var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, x.Prenom, x.Nom, pid);
                return new ParlementaireRow(pid, chambre, null, x.Prenom, x.Nom, slug, null, x.Circonscription);
            }).ToList();
            var mandats = membres.Select(x => new MandatRow(IrelandSource.IdMembre(maison, x.Code), m.Numero, x.Debut, x.Fin)).ToList();
            var appartenances = membres.SelectMany(x => x.Partis.Select(p => new AppartenanceRow(IrelandSource.IdMembre(maison, x.Code), IrelandSource.IdGroupe(maison, m.Numero, p.Code), p.Debut, p.Fin))).ToList();
            await repo.EcrireAnnuaireAsync(new Annuaire(parParti, parlementaires, mandats, appartenances), chambre, [m.Numero]);
            var annuaire = new Annuaire(parParti, parlementaires, [], []);
            var (deja, _) = await repo.LireScrutinsAsync(chambre);

            var divisions = await source.ListerDivisionsAsync(maison, m.Numero);
            var aEcrire = divisions.Where(d => !deja.Contains(IrelandSource.IdScrutin(maison, m.Numero, IrelandSource.Numero(d))) || (!terminee && d.Date >= seuil)).ToList();
            Console.WriteLine($"  Mandature {m.Numero} : {membres.Count} membres, {parParti.Count} partis, {divisions.Count} divisions, {aEcrire.Count} à écrire.");

            var parCode = membres.ToDictionary(x => x.Code);
            var inconnus = new HashSet<string>();
            foreach (var lot in aEcrire.Chunk(50))
            {
                var scrutins = lot.Select(d => IrelandSource.VersScrutin(d, parCode, inconnus)).ToList();
                var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
                nbScrutins += n; nbVotes += v2;
            }
            if (inconnus.Count > 0) Console.WriteLine($"    {inconnus.Count} identifiant(s) de membre sans fiche ignoré(s).");
        }
        Console.WriteLine($"  {nbScrutins} divisions, {nbVotes:N0} votes individuels.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Chambre des députés d'Italie (SPARQL officiel) : <c>--legislature N</c> (19 par défaut) ou plage <c>17-18</c>. Par défaut seulement les votes FINAUX et les questions de CONFIANCE ; <c>--tout</c> importe
/// aussi amendements, ordres du jour, motions (environ 20 800 votations pour la XIXe, ~7 M de votes). Lecture incrémentale : les votations déjà en base ne sont relues que si elles ont moins de 7 jours.
/// Mandats DÉDUITS des votes (un député figure dans chaque votation tant qu'il siège, même « n'a pas voté ») : fidèles aux seuls scrutins importés. Les non-votants ne sont pas stockés (absent = absent).
/// </summary>
async Task<int> ImporterItalieAsync()
{
    Console.WriteLine("=== Chambre des députés d'Italie (SPARQL officiel) ===");
    var runId = await repo.DemarrerAsync("IT");
    try
    {
        var spec = Option("--legislature") ?? ItalyCameraSource.Courante.ToString();
        var bornes = spec.Split('-', 2).Select(int.Parse).ToArray();
        var legislatures = Enumerable.Range(bornes[0], (bornes.Length > 1 ? bornes[1] : bornes[0]) - bornes[0] + 1).ToList();
        var tout = argv.Contains("--tout");
        using var source = new ItalyCameraSource();
        var existants = await repo.LireSlugsAsync();
        var slugs = existants.Values.ToHashSet();
        var seuil = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7);
        int nbScrutins = 0; long nbVotes = 0;

        foreach (var l in legislatures)
        {
            if (!ItalyCameraSource.Legislatures.TryGetValue(l, out var b)) throw new InvalidOperationException($"Législature {l} inconnue (bornes à déclarer dans ItalyCameraSource.Legislatures).");
            var terminee = b.Fin is not null;
            var fin = b.Fin ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var deputes = await source.LireDeputesAsync(l);
            var parlementaires = deputes.Select(d =>
            {
                var pid = ItalyCameraSource.IdMembre(d.Id);
                var slug = existants.TryGetValue(pid, out var s0) ? s0 : Slugs.Unique(slugs, d.Prenom, d.Nom, pid);
                return new ParlementaireRow(pid, Chambres.ItCamera, null, d.Prenom, d.Nom, slug, null, null);
            }).ToList();
            await repo.EcrireMembresUeAsync([], parlementaires);
            var connus = deputes.Select(d => d.Id).ToHashSet();
            var (deja, plusRecent) = await repo.LireScrutinsAsync(Chambres.ItCamera);

            var votazioni = await source.ListerVotazioniAsync(l, b.Debut, fin, tout);
            var aEcrire = votazioni.Where(v => !deja.Contains(ItalyCameraSource.IdScrutin(l, ItalyCameraSource.Numero(v))) || (!terminee && v.Date >= seuil)).ToList();
            Console.WriteLine($"  {l}e législature : {deputes.Count} députés, {votazioni.Count} votations ({(tout ? "toutes" : "votes finaux et confiance")}), {aEcrire.Count} à écrire.");

            var vus = new Dictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)>();
            var inconnus = new HashSet<string>();
            var typesInattendus = new Dictionary<string, int>();
            var fait = 0;
            foreach (var lot in aEcrire.Chunk(15))
            {
                var votes = await source.LireVotesAsync(lot.Select(v => v.Uri).ToList());
                var parUri = votes.GroupBy(x => x.VotazioneUri).ToDictionary(g => g.Key, g => (IReadOnlyList<VotoIt>)g.ToList());
                var groupes = new Dictionary<string, GroupeRow>();
                foreach (var x in votes)
                {
                    if (ItalyCameraSource.Groupe(x, l) is { } g) groupes[g.Id] = g;
                    if (ItalyCameraSource.Position(x.Type) is null && !x.Type.Equals("Non ha votato", StringComparison.OrdinalIgnoreCase) && !x.Type.Equals("Ha votato", StringComparison.OrdinalIgnoreCase))
                        typesInattendus[x.Type] = typesInattendus.GetValueOrDefault(x.Type) + 1;
                }
                await repo.EcrireMembresUeAsync(groupes.Values, []);   // groupes AVANT les votes qui les référencent
                var annuaire = new Annuaire(groupes.Values.ToList(), parlementaires, [], []);
                var scrutins = new List<ScrutinAvecVotes>();
                foreach (var v in lot)
                {
                    var vv = parUri.GetValueOrDefault(v.Uri) ?? [];
                    scrutins.Add(ItalyCameraSource.VersScrutin(v, vv, connus, inconnus));
                    // Mandats : tout député LISTÉ à la votation siège ce jour-là (même « n'a pas voté »), y compris au scrutin secret.
                    foreach (var x in vv)
                    {
                        if (!connus.Contains(x.DeputeId) || ItalyCameraSource.Groupe(x, l) is not { } g) continue;
                        var pid = ItalyCameraSource.IdMembre(x.DeputeId);
                        vus[pid] = vus.TryGetValue(pid, out var o) ? (v.Date < o.Premier ? v.Date : o.Premier, v.Date >= o.Dernier ? v.Date : o.Dernier, g.Id) : (v.Date, v.Date, g.Id);
                    }
                }
                var (n, v2, _) = await repo.EcrireScrutinsAsync(scrutins, annuaire);
                nbScrutins += n; nbVotes += v2; fait += lot.Length;
                if (fait % 150 < 15) Console.WriteLine($"    {fait}/{aEcrire.Count} votations…");
                await Task.Delay(200);   // politesse envers le point d'accès
            }
            if (vus.Count > 0) await repo.EcrireMandatsDeduitsAsync(Chambres.ItCamera, l, vus, terminee ? null : plusRecent, terminee);
            Console.WriteLine($"    {vus.Count} députés avec mandat" + (inconnus.Count > 0 ? $", {inconnus.Count} identifiant(s) de vote sans fiche ignoré(s)" : "") + ".");
            if (typesInattendus.Count > 0) Console.WriteLine("    Types de vote non reconnus (traités comme absents) : " + string.Join(", ", typesInattendus.Select(k => $"{k.Key} ×{k.Value}")));
        }
        Console.WriteLine($"  {nbScrutins} votations, {nbVotes:N0} votes individuels.");
        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Projets de loi du Parlement britannique (<c>bills</c>) : liste des sessions courantes, puis étapes des seuls projets nouveaux ou modifiés depuis le dernier passage, puis rattachement
/// des divisions des Communes à leur projet (par le titre). À lancer APRÈS « communes ». <c>--force</c> relit les étapes de tous les projets.
/// </summary>
async Task<int> ImporterBillsRoyaumeUniAsync()
{
    Console.WriteLine("=== Projets de loi du Parlement britannique ===");
    var runId = await repo.DemarrerAsync("BILLS-UK");
    try
    {
        // --rattacher : seulement le rattachement des divisions (calcul en base, sans appel réseau) : après un changement de la règle de titres.
        if (argv.Contains("--rattacher"))
        {
            var (r, t) = await repo.RattacherDivisionsCommonsAsync();
            Console.WriteLine($"  {r}/{t} divisions rattachées à un projet (d'après le titre).");
            await repo.TerminerAsync(runId, true, 0, r, $"{r}/{t} divisions rattachées (rattachement seul)");
            return 0;
        }
        using var source = new BillsRoyaumeUniSource();
        var liste = await source.ListerAsync();
        var connus = await repo.LireBillsMajAsync();
        var force = argv.Contains("--force");
        var aLire = liste.Where(b =>
        {
            var id = b.GetProperty("billId").GetInt64();
            DateTime? maj = b.TryGetProperty("lastUpdate", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String
                && DateTime.TryParse(m.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
            return force || !connus.TryGetValue(id, out var stocke) || stocke is null || maj is null || maj > stocke;
        }).ToList();
        Console.WriteLine($"  {liste.Count} projets dans les sessions courantes, {connus.Count} déjà en base, {aLire.Count} à lire.");
        var n = 0;
        foreach (var resume in aLire)
        {
            await repo.EcrireBillAsync(await source.LireAsync(resume));
            if (++n % 50 == 0) Console.WriteLine($"  {n}/{aLire.Count} projets lus…");
            await Task.Delay(150);
        }
        // Après l'écriture des projets nouveaux : tous ont alors leur ligne. Une liste de sessions vide n'est pas écrite (donnée manquante).
        await repo.EcrireSessionsBillsAsync([.. liste.Select(b => (b.GetProperty("billId").GetInt64(), BillsRoyaumeUniSource.SessionsDe(b))).Where(x => x.Item2.Length > 0)]);
        var (rattachees, total) = await repo.RattacherDivisionsCommonsAsync();
        Console.WriteLine($"  {n} projets écrits ; {rattachees}/{total} divisions rattachées à un projet (d'après le titre).");
        await repo.TerminerAsync(runId, true, n, rattachees, $"{rattachees}/{total} divisions rattachées");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Pétitions du Parlement britannique (<c>petitions --source uk</c>) : un relevé par jour (ouvertes + clôturées, 330 pages de l'API), historique des soutiens et détection des baisses
/// par le même code que les pétitions françaises (<c>EcrireReleveAsync</c>, plateforme « UK »). Pas d'archives : l'historique commence au premier import. Rien n'est écrit si rien n'a
/// changé depuis le dernier relevé (empreinte) ; <c>--force</c> écrit quand même.
/// </summary>
async Task<int> ImporterPetitionsRoyaumeUniAsync()
{
    Console.WriteLine("=== Pétitions du Parlement britannique ===");
    var runId = await repo.DemarrerAsync("PETITIONS-UK");
    try
    {
        using var source = new PetitionsRoyaumeUniSource();
        var lignes = await source.LireToutesAsync(Console.WriteLine);
        var sha = PetitionsRoyaumeUniSource.Empreinte(lignes);
        if (!argv.Contains("--force") && sha == await repo.DernierShaAsync(PetitionsRoyaumeUniSource.Plateforme))
        {
            Console.WriteLine($"  {lignes.Count} pétitions lues, inchangées depuis le dernier relevé : rien à écrire.");
            await repo.TerminerAsync(runId, true, 0, 0, "inchangé depuis le dernier relevé");
            return 0;
        }
        var (n, anomalies) = await repo.EcrireReleveAsync(PetitionsRoyaumeUniSource.Plateforme, lignes, DateTime.UtcNow.Date, majFiche: true, sha);
        Console.WriteLine($"  {lignes.Count} pétitions lues, {n} écrites ; {anomalies} anomalie(s) sur ce relevé.");
        await repo.TerminerAsync(runId, true, n, anomalies, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Pétitions de la Chambre des communes du Canada depuis un fichier XML téléversé (<c>petitions --source ca --fichier chemin</c>) : la source protège
/// son téléchargement par reCAPTCHA. Le fichier pouvant être partiel, aucune disparition n'est déduite.
/// </summary>
async Task<int> ImporterPetitionsCanadaAsync()
{
    Console.WriteLine("=== Pétitions du Canada (fichier) ===");
    var runId = await repo.DemarrerAsync("PETITIONS-CA");
    try
    {
        var chemin = Option("--fichier") ?? throw new InvalidOperationException("Fichier absent : téléverser l'export XML depuis /Admin/Imports (ou --fichier chemin).");
        FichierPetitionsCanada fichier;
        await using (var flux = File.OpenRead(chemin)) fichier = PetitionsCanadaSource.Lire(flux);
        if (fichier.Petitions.Count == 0) throw new InvalidDataException("Aucune pétition lisible dans le fichier.");
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(chemin))).ToLowerInvariant();
        var (n, anomalies) = await repo.EcrireReleveAsync(PetitionsCanadaSource.Plateforme, fichier.Petitions, DateTime.UtcNow.Date, majFiche: true, sha, complet: false);
        var message = $"{fichier.Petitions.Count} pétitions lues, {n} écrites ; {anomalies} baisse(s) de soutiens" +
                      (fichier.Partiel ? $" ; FICHIER PARTIEL : {fichier.Annonces} résultats annoncés par la source" : "");
        Console.WriteLine("  " + message + ".");
        await repo.TerminerAsync(runId, true, n, anomalies, message);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Amendements déposés à l'Assemblée, par dossier législatif (jeu officiel « Amendements », ~365 Mo par législature). Par défaut la législature
/// en cours ; <c>--legislature 16,17</c> ou <c>all</c> pour les deux. Le fichier n'est retéléchargé que si son ETag a changé (planning plusieurs
/// fois par jour sans coût) ; <c>--force</c> ignore l'ETag. Après traitement le zip est remplacé par un fichier vide : seul l'ETag compte, le disque
/// ne garde pas 365 Mo de plus.
/// </summary>
async Task<int> ImporterAmendementsAsync()
{
    var option = Option("--legislature") ?? LegislatureEnCours.ToString();
    int[] legislatures = option == "all" ? AmendementsSource.LegislaturesDisponibles
        : option.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
    var force = argv.Contains("--force");
    var codeRetour = 0;
    foreach (var legislature in legislatures)
    {
        Console.WriteLine($"=== Amendements — législature {legislature} ===");
        var runId = await repo.DemarrerAsync($"AMENDEMENTS-L{legislature}");
        try
        {
            if (!AmendementsSource.LegislaturesDisponibles.Contains(legislature))
                throw new InvalidOperationException($"Législature {legislature} absente du jeu « Amendements » (publié pour la 16e et la 17e).");
            var url = AmendementsSource.Url(legislature);
            var zip = Path.Combine(Directory.GetCurrentDirectory(), "data", "an", $"amendements-L{legislature}", "Amendements.json.zip");
            var (modifie, etag) = force ? (true, null) : await Telechargement.VerifierEtagAsync(url, zip);
            if (!modifie)
            {
                Console.WriteLine("  fichier inchangé (ETag) : rien à télécharger.");
                await repo.TerminerAsync(runId, true, 0, 0, "fichier source inchangé (ETag)");
                continue;
            }
            Console.WriteLine("  téléchargement (~365 Mo)…");
            await Telechargement.TelechargerFichierAsync(url, zip);
            var dossiers = AmendementsSource.Lire(zip, out var sansDossier, out var illisibles);
            var deposes = dossiers.Sum(d => d.Deposes);
            await repo.EcrireAmendementsAsync(dossiers, legislature);
            var message = $"{deposes:N0} amendements, {dossiers.Count} dossiers" +
                          (sansDossier > 0 ? $" ; {sansDossier} fichiers ignorés (rangés par la source dans « incorrect_data », sans dossier)" : "") +
                          (illisibles > 0 ? $" ; {illisibles} fichiers illisibles ignorés" : "");
            Console.WriteLine("  " + message + ".");
            // Le zip est remplacé par un fichier vide (voir le résumé de la méthode) puis l'ETag est enregistré : seulement après un succès.
            File.WriteAllBytes(zip, []);
            Telechargement.EnregistrerEtag(zip, etag ?? (await Telechargement.VerifierEtagAsync(url, zip)).Etag);
            await repo.TerminerAsync(runId, true, 0, 0, message);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
            codeRetour = 1;
        }
    }
    return codeRetour;
}

/// <summary>
/// Pétitions (Sénat et Assemblée nationale) : télécharge le CSV de data.gouv.fr de chaque plateforme (mis à jour chaque lundi à la source), l'écrit avec
/// son historique et détecte les anomalies (baisse de soutiens, disparition). Un fichier identique au précédent (même empreinte) n'ajoute pas de relevé.
/// <c>--force</c> écrit même si le fichier est identique au précédent (remise à jour des fiches). <c>--source senat|an</c> limite à une plateforme. <c>--archives</c> rattrape d'abord les fichiers hebdomadaires archivés par data.gouv.fr
/// (Sénat depuis mars 2026, Assemblée depuis juillet 2025), dans l'ordre chronologique ; chaque archive est supprimée après traitement (10 Mo l'une pour l'AN).
/// </summary>
async Task<int> ImporterPetitionsAsync()
{
    if (Option("--source") == "uk") return await ImporterPetitionsRoyaumeUniAsync();
    if (Option("--source") == "ca") return await ImporterPetitionsCanadaAsync();
    Console.WriteLine("=== Pétitions ===");
    var runId = await repo.DemarrerAsync("PETITIONS");
    try
    {
        var demande = Option("--source");
        var sources = new[] { PetitionsSource.Senat, PetitionsSource.Assemblee }
            .Where(x => demande is null || (demande == "an" && x.Chambre == "AN") || (demande == "senat" && x.Chambre == "SENAT")).ToList();
        int total = 0, anomaliesTotal = 0;

        foreach (var source in sources)
        {
            Console.WriteLine($"--- {source.Nom} ---");
            var dossier = Path.Combine(Directory.GetCurrentDirectory(), "data", "petitions", source.Chambre.ToLowerInvariant());

            if (argv.Contains("--archives"))
            {
                using var http = Telechargement.CreerClient(TimeSpan.FromMinutes(2));
                var index = await http.GetStringAsync(source.UrlArchives);
                // Noms de la forme AAAA-MM-JJ_petitions.csv ; l'ordre chronologique est indispensable (chaque relevé est comparé au précédent).
                var fichiers = System.Text.RegularExpressions.Regex.Matches(index, @"(\d{4}-\d{2}-\d{2})_petitions\.csv")
                    .Select(m => m.Groups[1].Value).Distinct().Order().ToList();
                Console.WriteLine($"  {fichiers.Count} archives hebdomadaires.");
                foreach (var jour in fichiers)
                {
                    var date = DateTime.Parse(jour, System.Globalization.CultureInfo.InvariantCulture);
                    if (await repo.ReleveExisteAsync(source.Chambre, date)) continue;   // déjà traité
                    var chemin = Path.Combine(dossier, "archives", jour + "_petitions.csv");
                    await Telechargement.TelechargerFichierAsync(source.UrlArchives + jour + "_petitions.csv", chemin);
                    var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(chemin))).ToLowerInvariant();
                    // Une archive plus récente que tout relevé déjà traité met la fiche à jour (traitement chronologique : la dernière archive donne l'état
                    // courant) ; une archive plus ancienne que l'existant ne doit jamais l'écraser. Sans cela, le fichier du jour, identique à la
                    // dernière archive, est jugé « inchangé » et les fiches resteraient à la valeur de leur première apparition.
                    var dernier = await repo.DernierReleveAsync(source.Chambre);
                    var (_, an) = await repo.EcrireReleveAsync(source.Chambre, PetitionsSource.Lire(chemin, source), date, majFiche: dernier is null || date >= dernier, sha);
                    File.Delete(chemin);
                    anomaliesTotal += an;
                    Console.WriteLine($"  archive {jour} : {an} anomalie(s).");
                }
            }

            var fichier = Path.Combine(dossier, "petitions.csv");
            // Requête conditionnelle : si l'ETag du serveur est celui du dernier traitement réussi, on ne télécharge rien (les sources changent le lundi).
            var (modifie, etag) = argv.Contains("--force") ? (true, null) : await Telechargement.VerifierEtagAsync(source.Url, fichier);
            if (!modifie) { Console.WriteLine("  fichier inchangé (ETag) : rien à télécharger."); continue; }
            await Telechargement.TelechargerFichierAsync(source.Url, fichier);
            var shaCourant = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(fichier))).ToLowerInvariant();
            if (!argv.Contains("--force") && shaCourant == await repo.DernierShaAsync(source.Chambre))
            {
                Console.WriteLine("  fichier inchangé depuis le dernier relevé : rien à écrire.");
                Telechargement.EnregistrerEtag(fichier, etag);
                continue;
            }
            var lignes = PetitionsSource.Lire(fichier, source);
            var (n, anomalies) = await repo.EcrireReleveAsync(source.Chambre, lignes, DateTime.UtcNow.Date, majFiche: true, shaCourant);
            Telechargement.EnregistrerEtag(fichier, etag);   // après un traitement réussi seulement
            total += n; anomaliesTotal += anomalies;
            Console.WriteLine($"  {lignes.Count} pétitions lues, {n} écrites ; {anomalies} anomalie(s) sur ce relevé.");
        }
        Console.WriteLine($"  Total : {total} pétitions écrites, {anomaliesTotal} anomalie(s) détectée(s).");
        await repo.TerminerAsync(runId, true, total, anomaliesTotal, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>
/// Données ouvertes : écrit les fichiers CSV compressés (scrutins, votes, élus, textes…) et le manifeste dans le dossier d'export
/// (ILSONVOTE_EXPORT_DIR, défaut ./data/export) que le site sert sur /donnees. À lancer après les imports (import-all.sh).
/// </summary>
async Task<int> ExporterDonneesAsync()
{
    Console.WriteLine("=== Export des données ouvertes ===");
    var dossier = Environment.GetEnvironmentVariable("ILSONVOTE_EXPORT_DIR") ?? Path.Combine(Directory.GetCurrentDirectory(), "data", "export");
    var runId = await repo.DemarrerAsync("EXPORT");
    try
    {
        var manifeste = await ExportDonnees.ExporterAsync(connectionString, dossier, Console.WriteLine);
        await repo.TerminerAsync(runId, true, (int)Math.Min(int.MaxValue, manifeste.Sum(m => m.Lignes)), 0, $"{manifeste.Count} fichiers");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

/// <summary>Recalcule les statistiques de participation (à lancer après les imports ; plusieurs minutes).</summary>
/// <summary>Classement thématique approximatif (mots-clés du titre, voir la migration 048) : recalcule les thèmes des scrutins et des lois.</summary>
async Task<int> RecalculerThemesAsync()
{
    Console.WriteLine("=== Thèmes des votes et des lois ===");
    var runId = await repo.DemarrerAsync("THEMES");
    try
    {
        var (s, t, p, b) = await repo.RecalculerThemesAsync();
        Console.WriteLine($"  {s} scrutin(s), {t} loi(s), {p} pétition(s) et {b} projet(s) de loi modifié(s).");
        await repo.TerminerAsync(runId, true, s + t + p + b, 0, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

async Task<int> RafraichirStatsAsync()
{
    Console.WriteLine("=== Statistiques de participation ===");
    var runId = await repo.DemarrerAsync("STATS");
    try
    {
        await repo.RafraichirStatsAsync();
        Console.WriteLine("  Vues stats_participation_groupe et stats_participation_elu recalculées.");
        await repo.TerminerAsync(runId, true, 0, 0, null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

async Task<int> ImporterSenatAsync()
{
    Console.WriteLine("=== Sénat ===");
    var runId = await repo.DemarrerAsync("SENAT");
    try
    {
        var senateursDir = Option("--senateurs-dir");
        var doslegSql = Option("--dosleg-sql");

        if (senateursDir is null)
        {
            senateursDir = Path.Combine(Directory.GetCurrentDirectory(), "data", "senat", "senateurs");
            foreach (var f in SenatSource.FichiersSenateurs)
                await Telechargement.TelechargerFichierAsync($"https://data.senat.fr/data/senateurs/{f}.json",
                    Path.Combine(senateursDir, $"{f}.json"));
        }
        if (doslegSql is null)
        {
            var dossier = await Telechargement.TelechargerZipAsync("https://data.senat.fr/data/dosleg/dosleg.zip",
                Path.Combine(Directory.GetCurrentDirectory(), "data", "senat", "dosleg"));
            doslegSql = Path.Combine(dossier, "dosleg.sql");
        }

        var source = new SenatSource();
        Console.WriteLine("Lecture de l'annuaire…");
        var annuaire = source.LireAnnuaire(senateursDir, await repo.LireSlugsAsync());
        Console.WriteLine($"  {annuaire.Parlementaires.Count} sénateurs, {annuaire.Groupes.Count} groupes, {annuaire.Mandats.Count} mandats.");
        await repo.EcrireAnnuaireAsync(annuaire, Chambres.Senat, null);

        Console.WriteLine("Import des scrutins (lecture du dump, quelques minutes)…");
        var (nbScrutins, nbVotes, ignores) = await repo.EcrireScrutinsAsync(source.LireScrutins(doslegSql, annuaire), annuaire);
        Console.WriteLine($"  {nbScrutins} scrutins, {nbVotes} votes ({ignores} ignorés : sénateur absent de l'annuaire).");

        await repo.TerminerAsync(runId, true, nbScrutins, nbVotes,
            ignores > 0 ? $"{ignores} votes ignorés (sénateur absent de l'annuaire)" : null);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

async Task<int> ImporterTextesAsync()
{
    Console.WriteLine("=== Textes de loi (DOSLEG) ===");
    var runId = await repo.DemarrerAsync("TEXTES");
    try
    {
        var doslegSql = Option("--dosleg-sql");
        if (doslegSql is null)
        {
            var dossier = await Telechargement.TelechargerZipAsync("https://data.senat.fr/data/dosleg/dosleg.zip",
                Path.Combine(Directory.GetCurrentDirectory(), "data", "senat", "dosleg"));
            doslegSql = Path.Combine(dossier, "dosleg.sql");
        }

        var textes = new TexteSource().LireTextes(doslegSql);
        Console.WriteLine($"  {textes.Count} textes lus.");
        await repo.EcrireTextesAsync(textes);

        // Décisions du Sénat en séance (DOSLEG), avec ou sans scrutin public : écrites AVANT le rattachement (la date d'une décision aide à
        // départager les textes de même titre), liées aux scrutins APRÈS.
        var etapesSenat = new TexteSource().LireDecisionsSenat(doslegSql);
        await repo.EcrireEtapesSenatAsync(etapesSenat);

        var (rattaches, ambigus, sans) = await repo.RattacherScrutinsAsync();
        Console.WriteLine($"  Scrutins sur l'ensemble : {rattaches} rattachés, {ambigus} ambigus (laissés sans texte), {sans} sans texte.");

        var (ecrites, liees, sansScrutin) = await repo.RelierEtapesSenatAsync();
        Console.WriteLine($"  Décisions du Sénat : {ecrites} retenues sur {etapesSenat.Count} lues ({liees} avec scrutin public, {sansScrutin} sans scrutin public).");


        await repo.TerminerAsync(runId, true, rattaches, textes.Count, $"{ambigus} ambigus, {sans} sans texte");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        await repo.TerminerAsync(runId, false, 0, 0, ex.Message);
        return 1;
    }
}

static async Task<(string Scrutins, string Amo)> ResoudreDossiersAnAsync(int legislature, string? scrutinsDir, string? amoDir)
{
    if (scrutinsDir is not null && amoDir is not null)
    {
        // Les zips s'extraient dans un sous-dossier « json » : accepter les deux formes.
        return (Path.Combine(scrutinsDir, Directory.Exists(Path.Combine(scrutinsDir, "json")) ? "json" : ""),
                Path.Combine(amoDir, Directory.Exists(Path.Combine(amoDir, "json")) ? "json" : ""));
    }

    var data = Path.Combine(Directory.GetCurrentDirectory(), "data", "an", $"L{legislature}");
    Directory.CreateDirectory(data);
    var racine = $"https://data.assemblee-nationale.fr/static/openData/repository/{legislature}";

    var s = scrutinsDir ?? Path.Combine(
        await Telechargement.TelechargerZipAsync($"{racine}/loi/scrutins/{FichierScrutins(legislature)}", Path.Combine(data, "scrutins")), "json");
    var a = amoDir ?? Path.Combine(
        await Telechargement.TelechargerZipAsync(
            $"{racine}/amo/tous_acteurs_mandats_organes_xi_legislature/AMO30_tous_acteurs_tous_mandats_tous_organes_historique.json.zip",
            Path.Combine(data, "amo")), "json");
    return (s, a);
}

// Les fichiers de scrutins des anciennes législatures portent un suffixe en chiffres romains.
static string FichierScrutins(int legislature) =>
    legislature >= 16 ? "Scrutins.json.zip" : $"Scrutins_{Romain(legislature)}.json.zip";

static string Romain(int n) => n switch
{
    14 => "XIV", 15 => "XV", 16 => "XVI", 17 => "XVII",
    _ => throw new ArgumentOutOfRangeException(nameof(n), $"Législature {n} non prise en charge."),
};
