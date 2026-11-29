using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace IlsOntVote.Importer;

/// <summary>Écriture en base (Dapper + COPY binaire). Idempotent : on peut rejouer l'import.</summary>
public sealed class ImportRepository(string connectionString)
{
    /// <summary>Ouvre une ligne du journal (import_runs). Son état reste NULL tant que l'import n'est pas terminé : un import interrompu se voit.</summary>
    public async Task<long> DemarrerAsync(string source)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        // Lancé par le planificateur, l'import reçoit le numéro de son exécution : /Admin y rattache les compteurs par source.
        long? execution = long.TryParse(Environment.GetEnvironmentVariable("ILSONVOTE_EXECUTION_ID"), out var e) ? e : null;
        return await conn.ExecuteScalarAsync<long>(
            "INSERT INTO import_runs (source, execution_id) VALUES (@source, @execution) RETURNING id", new { source, execution });
    }

    /// <summary>Vrai si un relevé de cette source et de cette date est déjà traité (évite de retélécharger une archive).</summary>
    public async Task<bool> ReleveExisteAsync(string chambre, DateTime releve)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM petitions_releves WHERE chambre = @chambre AND releve_le = @releve::date)", new { chambre, releve });
    }

    /// <summary>Date du relevé le plus récent déjà traité pour cette source (NULL si aucun).</summary>
    public async Task<DateTime?> DernierReleveAsync(string chambre)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteScalarAsync<DateTime?>("SELECT max(releve_le) FROM petitions_releves WHERE chambre = @chambre", new { chambre });
    }

    /// <summary>Empreinte du fichier du dernier relevé de cette source (NULL si inconnue) : un fichier identique n'ajoute pas de relevé.</summary>
    public async Task<string?> DernierShaAsync(string chambre)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteScalarAsync<string?>("SELECT sha256 FROM petitions_releves WHERE chambre = @chambre ORDER BY releve_le DESC LIMIT 1", new { chambre });
    }

    /// <summary>
    /// Écrit un relevé de pétitions d'UNE source : (1) la fiche courante (upsert ; <paramref name="majFiche"/> = false pour une ARCHIVE ancienne, qui ne
    /// doit pas écraser un état plus récent), (2) une ligne d'historique (ajout seul), (3) les anomalies par comparaison avec le relevé PRÉCÉDENT de la
    /// même source. Les requêtes sont limitées à la source (<c>chambre</c>) : deux plateformes peuvent avoir un relevé le même jour.
    /// <paramref name="complet"/> = false pour un fichier téléversé à la main (peut-être partiel ou filtré) : l'absence d'une pétition ne signifie alors
    /// rien, aucune disparition, réapparition ni « absente depuis » n'est enregistrée.
    /// Idempotent : rejouer le même relevé ne duplique ni l'historique ni les anomalies. Retourne (pétitions écrites, anomalies nouvelles).
    /// </summary>
    public async Task<(int Ecrites, int Anomalies)> EcrireReleveAsync(string chambre, IReadOnlyList<PetitionRow> petitions, DateTime releve, bool majFiche, string? sha, bool complet = true)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        const string colonnes = "id, chambre, titre, description, date_publication, nb_votes, statut, date_limite_vote, type, url, commission, decision_commission, legislature, seuil_reponse_le, reponse_le, reponse_resume, seuil_debat_le, debat_prevu_le, debat_le, debat_url";
        const string valeurs = "@Id, @Chambre, @Titre, @Description, @DatePublication, @NbVotes, @Statut, @DateLimiteVote, @Type, @Url, @Commission, @DecisionCommission, @Legislature, @SeuilReponseLe, @ReponseLe, @ReponseResume, @SeuilDebatLe, @DebatPrevuLe, @DebatLe, @DebatUrl";
        var ecrites = await conn.ExecuteAsync(
            majFiche
                ? $"""
                   INSERT INTO petitions ({colonnes}) VALUES ({valeurs})
                   ON CONFLICT (id) DO UPDATE
                      SET titre = EXCLUDED.titre, description = EXCLUDED.description, date_publication = EXCLUDED.date_publication,
                          nb_votes = EXCLUDED.nb_votes, statut = EXCLUDED.statut, date_limite_vote = EXCLUDED.date_limite_vote, type = EXCLUDED.type,
                          url = EXCLUDED.url, commission = EXCLUDED.commission, decision_commission = EXCLUDED.decision_commission, legislature = EXCLUDED.legislature,
                          seuil_reponse_le = EXCLUDED.seuil_reponse_le, reponse_le = EXCLUDED.reponse_le, reponse_resume = EXCLUDED.reponse_resume, seuil_debat_le = EXCLUDED.seuil_debat_le,
                          debat_prevu_le = EXCLUDED.debat_prevu_le, debat_le = EXCLUDED.debat_le, debat_url = EXCLUDED.debat_url
                   """
                : $"INSERT INTO petitions ({colonnes}) VALUES ({valeurs}) ON CONFLICT (id) DO NOTHING", petitions, tx);

        // Historique : une ligne par pétition et par relevé (rejeu du même relevé : la ligne est remplacée par la même valeur).
        await conn.ExecuteAsync(
            """
            INSERT INTO petitions_historique (petition_id, releve_le, nb_votes, statut) VALUES (@Id, @releve::date, @NbVotes, @Statut)
            ON CONFLICT (petition_id, releve_le) DO UPDATE SET nb_votes = EXCLUDED.nb_votes, statut = EXCLUDED.statut
            """, petitions.Select(p => new { p.Id, p.NbVotes, p.Statut, releve }), tx);

        // Relevé précédent DE CETTE SOURCE ; sans lui (tout premier relevé), il n'y a rien à comparer.
        var precedent = await conn.ExecuteScalarAsync<DateTime?>(
            "SELECT max(releve_le) FROM petitions_releves WHERE chambre = @chambre AND releve_le < @releve::date", new { chambre, releve }, tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO petitions_releves (chambre, releve_le, sha256, nb_petitions) VALUES (@chambre, @releve::date, @sha, @n)
            ON CONFLICT (chambre, releve_le) DO UPDATE SET sha256 = EXCLUDED.sha256, nb_petitions = EXCLUDED.nb_petitions
            """, new { chambre, releve, sha, n = petitions.Count }, tx);

        var anomalies = 0;
        if (precedent is not null)
        {
            var p = new { chambre, releve, precedent };
            // Baisse : moins de soutiens qu'au relevé précédent (un nombre manquant, NULL, ne compte jamais comme une baisse).
            anomalies += await conn.ExecuteAsync(
                """
                INSERT INTO petitions_anomalies (petition_id, type, detecte_le, releve_precedent, valeur_avant, valeur_apres)
                SELECT h.petition_id, 'baisse', @releve::date, @precedent::date, a.nb_votes, h.nb_votes
                  FROM petitions_historique h
                  JOIN petitions pt ON pt.id = h.petition_id AND pt.chambre = @chambre
                  JOIN petitions_historique a ON a.petition_id = h.petition_id AND a.releve_le = @precedent::date
                 WHERE h.releve_le = @releve::date AND h.nb_votes < a.nb_votes
                ON CONFLICT (petition_id, type, detecte_le) DO NOTHING
                """, p, tx);
            // Disparition : présente au relevé précédent, absente de celui-ci.
            if (complet) anomalies += await conn.ExecuteAsync(
                """
                INSERT INTO petitions_anomalies (petition_id, type, detecte_le, releve_precedent, valeur_avant, valeur_apres)
                SELECT a.petition_id, 'disparition', @releve::date, @precedent::date, a.nb_votes, NULL
                  FROM petitions_historique a
                  JOIN petitions pt ON pt.id = a.petition_id AND pt.chambre = @chambre
                 WHERE a.releve_le = @precedent::date
                   AND NOT EXISTS (SELECT 1 FROM petitions_historique h WHERE h.petition_id = a.petition_id AND h.releve_le = @releve::date)
                ON CONFLICT (petition_id, type, detecte_le) DO NOTHING
                """, p, tx);
            // Réapparition : présente ici, absente du relevé précédent, mais connue avant (dernier nombre connu = valeur_avant).
            if (complet) anomalies += await conn.ExecuteAsync(
                """
                INSERT INTO petitions_anomalies (petition_id, type, detecte_le, releve_precedent, valeur_avant, valeur_apres)
                SELECT h.petition_id, 'reapparition', @releve::date, @precedent::date,
                       (SELECT x.nb_votes FROM petitions_historique x WHERE x.petition_id = h.petition_id AND x.releve_le < @precedent::date ORDER BY x.releve_le DESC LIMIT 1),
                       h.nb_votes
                  FROM petitions_historique h
                  JOIN petitions pt ON pt.id = h.petition_id AND pt.chambre = @chambre
                 WHERE h.releve_le = @releve::date
                   AND NOT EXISTS (SELECT 1 FROM petitions_historique a WHERE a.petition_id = h.petition_id AND a.releve_le = @precedent::date)
                   AND EXISTS (SELECT 1 FROM petitions_historique x WHERE x.petition_id = h.petition_id AND x.releve_le < @precedent::date)
                ON CONFLICT (petition_id, type, detecte_le) DO NOTHING
                """, p, tx);
        }

        // « Absente depuis » : seulement si ce relevé est le plus récent de CETTE source (un rattrapage d'archives ne doit pas le fausser).
        if (complet) await conn.ExecuteAsync(
            """
            UPDATE petitions p SET absente_depuis =
                   CASE WHEN EXISTS (SELECT 1 FROM petitions_historique h WHERE h.petition_id = p.id AND h.releve_le = @releve::date) THEN NULL
                        ELSE COALESCE(p.absente_depuis, @releve::date) END
             WHERE p.chambre = @chambre
               AND @releve::date >= (SELECT max(releve_le) FROM petitions_releves WHERE chambre = @chambre)
            """, new { chambre, releve }, tx);

        await tx.CommitAsync();
        return (ecrites, anomalies);
    }

    /// <summary>
    /// Remplace les effectifs d'amendements d'une législature (une transaction : le site ne voit jamais un état à moitié écrit). Les effectifs sont
    /// recalculés en entier à chaque import (le zip contient tous les amendements) : rejouer est idempotent.
    /// </summary>
    public async Task EcrireAmendementsAsync(IReadOnlyList<AmendementsDossier> dossiers, int legislature)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("DELETE FROM amendements_dossiers WHERE legislature = @legislature", new { legislature }, tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO amendements_dossiers (dossier_an, legislature, deposes, adoptes, rejetes, tombes, non_soutenus, retires, irrecevables)
            VALUES (@DossierAn, @legislature, @Deposes, @Adoptes, @Rejetes, @Tombes, @NonSoutenus, @Retires, @Irrecevables)
            """,
            dossiers.Select(d => new { d.DossierAn, legislature = (short)legislature, d.Deposes, d.Adoptes, d.Rejetes, d.Tombes, d.NonSoutenus, d.Retires, d.Irrecevables }), tx);
        await tx.CommitAsync();
    }

    /// <summary>
    /// Marque un groupe « au gouvernement » PAR DÉFAUT, seulement si aucun groupe de la chambre ne l'est encore : le choix fait dans /Admin/Pays n'est jamais écrasé.
    /// Nécessaire parce que la migration 032 s'exécute avant le premier import (le groupe n'existait pas : l'UPDATE ne touchait aucune ligne et tous les sièges
    /// se retrouvaient du même côté de l'hémicycle en bancs face à face).
    /// </summary>
    public async Task InitialiserGouvernementAsync(string chambre, string groupeId)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync(
            """
            UPDATE groupes SET gouvernement = true
             WHERE id = @groupeId AND chambre = @chambre
               AND NOT EXISTS (SELECT 1 FROM groupes WHERE chambre = @chambre AND gouvernement)
            """, new { chambre, groupeId });
    }

    // ------------------------------------------------------------------ projets de loi du Parlement britannique

    /// <summary>Identifiant et date de dernière mise à jour des projets déjà en base : l'import ne relit les étapes que des projets nouveaux ou modifiés.</summary>
    public async Task<IReadOnlyDictionary<long, DateTime?>> LireBillsMajAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<(long Id, DateTime? Maj)>("SELECT id, derniere_maj FROM bills")).ToDictionary(r => r.Id, r => r.Maj);
    }

    /// <summary>
    /// Sessions de CHAQUE projet listé, y compris ceux que l'import ne relit pas (non modifiés) : un report dans la session suivante change le statut affiché.
    /// </summary>
    public async Task EcrireSessionsBillsAsync(IReadOnlyList<(long Id, int[] Sessions)> projets)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync("UPDATE bills SET sessions = @Sessions WHERE id = @Id AND sessions IS DISTINCT FROM @Sessions",
            projets.Select(p => new { p.Id, p.Sessions }));
    }

    /// <summary>Écrit un projet et REMPLACE ses étapes (transaction : on ne voit jamais un projet sans ses étapes).</summary>
    public async Task EcrireBillAsync(BillRow b)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(
            """
            INSERT INTO bills (id, titre, titre_long, chambre_origine, chambre_courante, session_id, est_loi, date_loi, retire_le, rejete, etape_courante, date_depot, derniere_maj, url)
            VALUES (@Id, @Titre, @TitreLong, @ChambreOrigine, @ChambreCourante, @SessionId, @EstLoi, @DateLoi, @RetireLe, @Rejete, @EtapeCourante, @DateDepot, @DerniereMaj, @Url)
            ON CONFLICT (id) DO UPDATE SET titre = EXCLUDED.titre, titre_long = COALESCE(EXCLUDED.titre_long, bills.titre_long), chambre_origine = EXCLUDED.chambre_origine,
                chambre_courante = EXCLUDED.chambre_courante, session_id = EXCLUDED.session_id, est_loi = EXCLUDED.est_loi, date_loi = EXCLUDED.date_loi, retire_le = EXCLUDED.retire_le,
                rejete = EXCLUDED.rejete, etape_courante = EXCLUDED.etape_courante, date_depot = EXCLUDED.date_depot, derniere_maj = EXCLUDED.derniere_maj, url = EXCLUDED.url
            """, new { b.Id, b.Titre, b.TitreLong, b.ChambreOrigine, b.ChambreCourante, b.SessionId, b.EstLoi, b.DateLoi, b.RetireLe, b.Rejete, b.EtapeCourante, b.DateDepot, b.DerniereMaj, b.Url }, tx);
        await conn.ExecuteAsync("DELETE FROM bill_etapes WHERE bill_id = @Id", new { b.Id }, tx);
        await conn.ExecuteAsync(
            "INSERT INTO bill_etapes (bill_id, ordre, libelle, chambre, date_seance) VALUES (@Id, @Ordre, @Libelle, @Chambre, @DateSeance)",
            b.Etapes.Select(e => new { b.Id, e.Ordre, e.Libelle, e.Chambre, e.DateSeance }), tx);
        await tx.CommitAsync();
    }

    /// <summary>
    /// Rattache les divisions des Communes à leur projet de loi (règle dans <see cref="BillsRoyaumeUniSource.Rattacher"/>) : tout est recalculé (remise à zéro puis écriture, une transaction),
    /// donc un titre corrigé par la source se corrige ici aussi. Renvoie (divisions rattachées, divisions au total).
    /// </summary>
    public async Task<(int Rattachees, int Total)> RattacherDivisionsCommonsAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        // Période d'un projet : de sa première séance à sa dernière (ou dernière mise à jour) + 7 jours (une division peut suivre de quelques jours une date de séance publiée).
        var candidats = (await conn.QueryAsync<(long Id, string Titre, DateTime? Debut, DateTime? Fin)>(
            """
            SELECT b.id, b.titre, COALESCE(min(e.date_seance), b.date_depot) AS debut,
                   GREATEST(max(e.date_seance), b.derniere_maj::date, b.date_depot) AS fin
              FROM bills b LEFT JOIN bill_etapes e ON e.bill_id = b.id
             GROUP BY b.id
            """)).Where(c => c.Debut is not null && c.Fin is not null)
            .SelectMany(c => BillsRoyaumeUniSource.VariantesTitre(c.Titre).Select(v => new BillsRoyaumeUniSource.Candidat(c.Id, v, c.Debut!.Value, c.Fin!.Value.AddDays(7)))).ToList();
        var divisions = (await conn.QueryAsync<(string Id, string Titre, DateTime Date)>(
            "SELECT id, titre, date_scrutin FROM scrutins WHERE chambre = 'COMMONS'")).ToList();
        var liens = divisions.Select(d => (d.Id, Lien: BillsRoyaumeUniSource.Rattacher(d.Titre, d.Date, candidats))).Where(x => x.Lien is not null).ToList();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("UPDATE scrutins SET bill_id = NULL, bill_etape = NULL WHERE chambre = 'COMMONS' AND bill_id IS NOT NULL", transaction: tx);
        await conn.ExecuteAsync("UPDATE scrutins SET bill_id = @bill, bill_etape = @etape WHERE id = @id",
            liens.Select(x => new { id = x.Id, bill = x.Lien!.Value.BillId, etape = x.Lien.Value.Etape }), tx);
        await tx.CommitAsync();
        return (liens.Count, divisions.Count);
    }

    /// <summary>Clôt la ligne du journal avec le résultat (succès, compteurs, message d'erreur éventuel).</summary>
    public async Task TerminerAsync(long runId, bool ok, int scrutins, long votes, string? message)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync(
            """
            UPDATE import_runs
               SET finished_at = now(), ok = @ok, scrutins = @scrutins, votes = @votes, message = @message
             WHERE id = @runId
            """,
            new { runId, ok, scrutins, votes = (int)Math.Min(votes, int.MaxValue), message });
    }

    public async Task<IReadOnlyDictionary<string, string>> LireSlugsAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        var rows = await conn.QueryAsync<(string Id, string Slug)>("SELECT id, slug FROM parlementaires");
        return rows.ToDictionary(r => r.Id, r => r.Slug);
    }

    /// <param name="legislatures">AN : législatures remplacées. Sénat : null (remplacement complet de la chambre).</param>
    public async Task EcrireAnnuaireAsync(Annuaire a, string chambre, int[]? legislatures)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await conn.ExecuteAsync(
            """
            INSERT INTO groupes (id, chambre, legislature, sigle, libelle, couleur, ordre)
            VALUES (@Id, @Chambre, @Legislature, @Sigle, @Libelle, @Couleur, @Ordre)
            ON CONFLICT (id) DO UPDATE SET chambre = EXCLUDED.chambre, legislature = EXCLUDED.legislature,
                sigle = EXCLUDED.sigle, libelle = EXCLUDED.libelle, couleur = COALESCE(EXCLUDED.couleur, groupes.couleur)
            """, a.Groupes.Select(g => new { g.Id, g.Chambre, Legislature = (short?)g.Legislature, g.Sigle, g.Libelle, g.Couleur, g.Ordre }), tx);

        await conn.ExecuteAsync(
            """
            INSERT INTO parlementaires (id, chambre, civilite, prenom, nom, slug, departement, circonscription)
            VALUES (@Id, @Chambre, @Civilite, @Prenom, @Nom, @Slug, @Departement, @Circonscription)
            ON CONFLICT (id) DO UPDATE SET chambre = EXCLUDED.chambre, civilite = EXCLUDED.civilite,
                prenom = EXCLUDED.prenom, nom = EXCLUDED.nom, departement = EXCLUDED.departement,
                circonscription = EXCLUDED.circonscription
            """, a.Parlementaires, tx);

        if (legislatures is not null)
        {
            // AN : on remplace les mandats et appartenances de CES législatures seulement.
            var legs = legislatures.Select(x => (short)x).ToArray();
            // Limité à la chambre : un numéro de législature se retrouve dans plusieurs pays (AN 17 = Chambre italienne 17), un DELETE global effacerait les mandats d'une autre chambre.
            await conn.ExecuteAsync("DELETE FROM mandats WHERE legislature = ANY(@legs) AND parlementaire_id IN (SELECT id FROM parlementaires WHERE chambre = @chambre)", new { legs, chambre }, tx);
            await conn.ExecuteAsync(
                "DELETE FROM groupe_appartenances WHERE groupe_id IN (SELECT id FROM groupes WHERE chambre = @chambre AND legislature = ANY(@legs))",
                new { chambre, legs }, tx);
        }
        else
        {
            await conn.ExecuteAsync(
                "DELETE FROM mandats WHERE parlementaire_id IN (SELECT id FROM parlementaires WHERE chambre = @chambre)",
                new { chambre }, tx);
            await conn.ExecuteAsync(
                "DELETE FROM groupe_appartenances WHERE groupe_id IN (SELECT id FROM groupes WHERE chambre = @chambre)",
                new { chambre }, tx);
        }

        await conn.ExecuteAsync(
            """
            INSERT INTO mandats (parlementaire_id, legislature, date_debut, date_fin)
            VALUES (@ParlementaireId, @Legislature, @DateDebut, @DateFin)
            """,
            a.Mandats.Select(m => new
            {
                m.ParlementaireId, Legislature = (short?)m.Legislature,
                DateDebut = m.DateDebut.ToDateTime(default), DateFin = m.DateFin?.ToDateTime(default),
            }), tx);

        await conn.ExecuteAsync(
            """
            INSERT INTO groupe_appartenances (parlementaire_id, groupe_id, date_debut, date_fin)
            VALUES (@ParlementaireId, @GroupeId, @DateDebut, @DateFin)
            """,
            a.Appartenances.Select(m => new
            {
                m.ParlementaireId, m.GroupeId,
                DateDebut = m.DateDebut.ToDateTime(default), DateFin = m.DateFin?.ToDateTime(default),
            }), tx);

        await tx.CommitAsync();
    }

    public async Task<int> EcrireTextesAsync(IReadOnlyList<TexteRow> textes)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        foreach (var lot in textes.Chunk(1000))
        {
            await conn.ExecuteAsync(
                """
                INSERT INTO textes (id, type_code, type_libelle, titre, titre_normalise, intitule_normalise, etat_code, etat_libelle,
                                    numero_loi, date_promulgation, date_jo, numero_jo, url_legifrance, url_dossier_senat, url_dossier_an,
                                    saisine_cc_date, saisine_cc_par, decision_cc_numero, decision_cc_date, decision_cc_code,
                                    decision_cc_libelle, decision_cc_url)
                VALUES (@Id, @TypeCode, @TypeLibelle, @Titre, @TitreNormalise, @IntituleNormalise, @EtatCode, @EtatLibelle,
                        @NumeroLoi, @DatePromulgation, @DateJo, @NumeroJo, @UrlLegifrance, @UrlDossierSenat, @UrlDossierAn,
                        @SaisineCcDate, @SaisineCcPar, @DecisionCcNumero, @DecisionCcDate, @DecisionCcCode,
                        @DecisionCcLibelle, @DecisionCcUrl)
                ON CONFLICT (id) DO UPDATE SET type_code = EXCLUDED.type_code, type_libelle = EXCLUDED.type_libelle,
                    titre = EXCLUDED.titre, titre_normalise = EXCLUDED.titre_normalise, intitule_normalise = EXCLUDED.intitule_normalise,
                    etat_code = EXCLUDED.etat_code, etat_libelle = EXCLUDED.etat_libelle, numero_loi = EXCLUDED.numero_loi,
                    date_promulgation = EXCLUDED.date_promulgation, date_jo = EXCLUDED.date_jo, numero_jo = EXCLUDED.numero_jo,
                    url_legifrance = EXCLUDED.url_legifrance, url_dossier_senat = EXCLUDED.url_dossier_senat,
                    url_dossier_an = EXCLUDED.url_dossier_an, saisine_cc_date = EXCLUDED.saisine_cc_date,
                    saisine_cc_par = EXCLUDED.saisine_cc_par, decision_cc_numero = EXCLUDED.decision_cc_numero,
                    decision_cc_date = EXCLUDED.decision_cc_date, decision_cc_code = EXCLUDED.decision_cc_code,
                    decision_cc_libelle = EXCLUDED.decision_cc_libelle, decision_cc_url = EXCLUDED.decision_cc_url
                """,
                lot.Select(t => new
                {
                    t.Id, t.TypeCode, t.TypeLibelle, t.Titre, t.TitreNormalise, t.IntituleNormalise, t.EtatCode, t.EtatLibelle,
                    t.NumeroLoi, DatePromulgation = t.DatePromulgation?.ToDateTime(default), DateJo = t.DateJo?.ToDateTime(default),
                    t.NumeroJo, t.UrlLegifrance, t.UrlDossierSenat, t.UrlDossierAn,
                    SaisineCcDate = t.SaisineCcDate?.ToDateTime(default), t.SaisineCcPar,
                    t.DecisionCcNumero, DecisionCcDate = t.DecisionCcDate?.ToDateTime(default), t.DecisionCcCode,
                    t.DecisionCcLibelle, t.DecisionCcUrl,
                }), tx);
        }

        await tx.CommitAsync();
        return textes.Count;
    }

    /// <summary>
    /// Rattache chaque vote sur l'ensemble d'un texte à son dossier, par égalité de titres normalisés.
    /// Plusieurs textes possibles : on écarte les dossiers « fusionnés », puis on préfère un texte promulgué ;
    /// s'il en reste plusieurs, le scrutin reste sans texte (jamais de choix au hasard).
    /// Retourne (rattachés, ambigus, sans texte).
    /// </summary>
    public async Task<(int Rattaches, int Ambigus, int SansTexte)> RattacherScrutinsAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();

        var textes = (await conn.QueryAsync<(string Id, string Titre, string Intitule, string? Etat, DateTime? Promulgation)>(
            "SELECT id, titre_normalise, intitule_normalise, etat_code, date_promulgation FROM textes")).ToList();

        var parTitre = textes.ToLookup(t => t.Titre);
        var parIntitule = textes.ToLookup(t => t.Intitule);

        var scrutins = (await conn.QueryAsync<(string Id, string Titre, string Chambre, DateTime Date)>(
            "SELECT id, titre, chambre, date_scrutin FROM scrutins WHERE sur_ensemble AND titre ~* '(projet|proposition) de loi'")).ToList();

        // Décisions de séance connues par chambre (Assemblée : Dossiers législatifs ; Sénat : DOSLEG) : aident à départager par la date.
        var titreDe = textes.ToDictionary(t => t.Id, t => t.Titre);
        var decisions = (await conn.QueryAsync<(string TexteId, string Chambre, DateTime Date)>(
            "SELECT texte_id, chambre, date_acte FROM texte_etapes WHERE texte_id IS NOT NULL")).ToLookup(d => d.Chambre);

        var ids = new List<string>();
        var texteIds = new List<string>();
        int ambigus = 0, sans = 0, parDate = 0;

        foreach (var (id, titre, chambre, dateScrutin) in scrutins)
        {
            var cle = TitreTexte.CleScrutin(titre);
            var candidats = parTitre[cle].Concat(parIntitule[cle]).DistinctBy(t => t.Id).ToList();
            if (candidats.Count > 1) candidats = candidats.Where(t => t.Etat != "02").ToList();
            if (candidats.Count > 1 && candidats.Any(t => t.Promulgation is not null))
                candidats = candidats.Where(t => t.Promulgation is not null).ToList();

            if (candidats.Count == 1) { ids.Add(id); texteIds.Add(candidats[0].Id); continue; }

            // Le titre ne suffit pas (plusieurs textes de même titre, ou aucun) : on s'aide de la date (cf. Rattachement).
            var avecDecision = decisions[chambre]
                .Where(d => Math.Abs((d.Date.Date - dateScrutin.Date).Days) <= Rattachement.JoursTolerance)
                .Select(d => d.TexteId).Distinct().Where(titreDe.ContainsKey).Select(t => (Id: t, Titre: titreDe[t])).ToList();
            var choisi = Rattachement.ChoisirParDate(cle, parTitre[cle].Concat(parIntitule[cle]).Select(t => t.Id).Distinct().ToList(), avecDecision);
            if (choisi is not null) { ids.Add(id); texteIds.Add(choisi); parDate++; }
            else if (candidats.Count > 1) ambigus++;
            else sans++;
        }
        Console.WriteLine($"  rattachés grâce à la date de la décision de séance : {parDate}");

        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("UPDATE scrutins SET texte_id = NULL WHERE texte_id IS NOT NULL", transaction: tx);
        await conn.ExecuteAsync(
            "UPDATE scrutins s SET texte_id = v.t FROM unnest(@ids::text[], @tids::text[]) AS v(i, t) WHERE s.id = v.i",
            new { ids = ids.ToArray(), tids = texteIds.ToArray() }, tx);

        // 2e passe : les autres scrutins publics qui citent un texte (amendement, sous-amendement, article…). Le titre du texte est la fin de
        // l'intitulé, à partir de « projet de loi » / « proposition de loi » : on en tire la même clé que pour un vote sur l'ensemble.
        // Plusieurs textes possibles -> même règle de départage que ci-dessus ; si l'ambiguïté demeure, le scrutin reste non rattaché.
        var autres = (await conn.QueryAsync<(string Id, string Titre)>(
            "SELECT id, titre FROM scrutins WHERE NOT sur_ensemble AND titre ~* '(projet|proposition) de loi'")).ToList();
        var idsLies = new List<string>();
        var texteLies = new List<string>();
        foreach (var (id, titre) in autres)
        {
            var cle = TitreTexte.CleTexteCite(titre);
            if (cle is null) continue;
            var candidats = parTitre[cle].Concat(parIntitule[cle]).DistinctBy(t => t.Id).ToList();
            if (candidats.Count > 1) candidats = candidats.Where(t => t.Etat != "02").ToList();
            if (candidats.Count > 1 && candidats.Any(t => t.Promulgation is not null))
                candidats = candidats.Where(t => t.Promulgation is not null).ToList();
            if (candidats.Count == 1) { idsLies.Add(id); texteLies.Add(candidats[0].Id); }
        }
        await conn.ExecuteAsync("UPDATE scrutins SET texte_lie_id = NULL WHERE texte_lie_id IS NOT NULL", transaction: tx);
        await conn.ExecuteAsync(
            "UPDATE scrutins s SET texte_lie_id = v.t FROM unnest(@ids::text[], @tids::text[]) AS v(i, t) WHERE s.id = v.i",
            new { ids = idsLies.ToArray(), tids = texteLies.ToArray() }, tx);
        Console.WriteLine($"  scrutins liés à un texte (amendements, articles…) : {idsLies.Count} sur {autres.Count}");

        // Corrections manuelles (migration 020) : elles priment sur le calcul ci-dessus et sont rejouées à CHAQUE import. texte_id NULL = « ne pas
        // rattacher » : la colonne est alors remise à NULL, ce que le calcul automatique n'aurait pas fait.
        var corrigees = await conn.ExecuteAsync(
            """
            UPDATE scrutins s SET texte_id = c.texte_id FROM corrections_rattachement c WHERE c.scrutin_id = s.id AND s.sur_ensemble;
            UPDATE scrutins s SET texte_lie_id = c.texte_id FROM corrections_rattachement c WHERE c.scrutin_id = s.id AND NOT s.sur_ensemble;
            """, transaction: tx);
        if (corrigees > 0) Console.WriteLine($"  corrections manuelles appliquées : {corrigees}");
        await tx.CommitAsync();

        return (ids.Count, ambigus, sans);
    }

    /// <summary>Retourne (scrutins écrits, votes écrits, votes ignorés faute de parlementaire connu).</summary>
    /// <summary>
    /// Recalcule les statistiques de participation (vue matérialisée, migration 013). CONCURRENTLY quand la vue est déjà remplie :
    /// le site continue de lire l'ancienne version pendant le calcul (plusieurs minutes). La toute première fois (vue vide), c'est impossible.
    /// </summary>
    /// <summary>
    /// Recalcule les thèmes (approximatifs, par mots-clés du titre : table <c>themes</c>, fonction <c>themes_de</c>) des scrutins, des lois, des pétitions et des projets de loi
    /// britanniques. Seules les lignes dont le thème change sont réécrites (pas de réécriture inutile des 33 000 scrutins). Retourne le nombre de lignes modifiées par table.
    /// </summary>
    public async Task<(int Scrutins, int Textes, int Petitions, int Bills)> RecalculerThemesAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        var s = await conn.ExecuteAsync("UPDATE scrutins SET themes = themes_de(titre || ' ' || coalesce(titre_en, '')) WHERE themes IS DISTINCT FROM themes_de(titre || ' ' || coalesce(titre_en, ''))", commandTimeout: 3600);
        var t = await conn.ExecuteAsync("UPDATE textes SET themes = themes_de(titre || ' ' || coalesce(titre_en, '')) WHERE themes IS DISTINCT FROM themes_de(titre || ' ' || coalesce(titre_en, ''))", commandTimeout: 3600);
        // Pétitions et projets de loi : colonne « themes » créée par la migration 057.
        var p = await conn.ExecuteAsync("UPDATE petitions SET themes = themes_de(titre) WHERE themes IS DISTINCT FROM themes_de(titre)", commandTimeout: 3600);
        var b = await conn.ExecuteAsync("UPDATE bills SET themes = themes_de(titre) WHERE themes IS DISTINCT FROM themes_de(titre)", commandTimeout: 3600);
        return (s, t, p, b);
    }

    public async Task RafraichirStatsAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        foreach (var vue in new[] { "stats_participation_groupe", "stats_participation_elu", "bilan_elu" })
        {
            var remplie = await conn.ExecuteScalarAsync<bool>("SELECT ispopulated FROM pg_matviews WHERE matviewname = @vue", new { vue });
            await conn.ExecuteAsync(remplie ? $"REFRESH MATERIALIZED VIEW CONCURRENTLY {vue}" : $"REFRESH MATERIALIZED VIEW {vue}", commandTimeout: 3600);
        }
    }

    // ------------------------------------------------------------------ Titres en anglais

    /// <summary>
    /// Titres français à traduire : ceux des textes affichés sur le site (au moins un scrutin ou une étape) et des votes sur l'ensemble
    /// français, sans titre anglais et pas déjà dans la table des traductions. Distincts : un titre partagé n'est traduit qu'une fois.
    /// </summary>
    public async Task<IReadOnlyList<string>> LireTitresATraduireAsync(int limite)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<string>(
            """
            SELECT x.fr FROM (
                SELECT t.titre AS fr FROM textes t
                 WHERE t.titre_en IS NULL
                   AND (EXISTS (SELECT 1 FROM scrutins s WHERE s.texte_id = t.id) OR EXISTS (SELECT 1 FROM texte_etapes e WHERE e.texte_id = t.id))
                UNION
                SELECT s.titre FROM scrutins s WHERE s.titre_en IS NULL AND s.chambre IN ('AN', 'SENAT') AND s.sur_ensemble   -- titres FRANÇAIS seulement (modèle fr-en)
            ) x
            WHERE NOT EXISTS (SELECT 1 FROM traductions_titres tr WHERE tr.fr = x.fr)
            ORDER BY x.fr LIMIT @limite
            """, new { limite })).ToList();
    }

    /// <summary>Enregistre les traductions (clé : titre français) puis les applique aux textes et scrutins concernés.</summary>
    public async Task<int> EcrireTraductionsAsync(IEnumerable<(string Fr, string En)> traductions, string modele)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(
            """
            INSERT INTO traductions_titres (fr, en, modele) VALUES (@Fr, @En, @modele)
            ON CONFLICT (md5(fr)) DO UPDATE SET en = EXCLUDED.en, modele = EXCLUDED.modele, traduit_le = now()
            """, traductions.Select(t => new { t.Fr, t.En, modele }), tx);

        // Application : seulement là où il n'y a pas déjà un titre anglais (source UE ou traduction précédente) ; `titre_en_auto` le signale.
        var n = await conn.ExecuteAsync(
            """
            UPDATE textes t SET titre_en = tr.en, titre_en_auto = true FROM traductions_titres tr WHERE tr.fr = t.titre AND t.titre_en IS NULL;
            """, transaction: tx);
        n += await conn.ExecuteAsync(
            """
            UPDATE scrutins s SET titre_en = tr.en, titre_en_auto = true FROM traductions_titres tr
             WHERE tr.fr = s.titre AND s.titre_en IS NULL AND s.chambre IN ('AN', 'SENAT');
            """, transaction: tx);
        await tx.CommitAsync();
        return n;
    }

    /// <summary>
    /// Titres ANGLAIS des votes du Parlement européen sans titre français officiel (le titre affiché est resté celui de la source, en anglais)
    /// et pas déjà dans la mémoire des traductions : à traduire en français. Distincts, pour ne traduire un titre qu'une fois.
    /// </summary>
    public async Task<IReadOnlyList<string>> LireTitresATraduireFrAsync(int limite)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<string>(
            """
            SELECT DISTINCT s.titre_en FROM scrutins s
             WHERE s.chambre = 'UE' AND s.titre_en IS NOT NULL AND s.titre = s.titre_en   -- titre non traduit : identique à l'original anglais
               AND NOT EXISTS (SELECT 1 FROM traductions_titres_fr tr WHERE tr.en = s.titre_en)
             ORDER BY s.titre_en LIMIT @limite
            """, new { limite })).ToList();
    }

    /// <summary>Enregistre les traductions en->fr (clé : titre anglais) puis les applique.</summary>
    public async Task<int> EcrireTraductionsFrAsync(IEnumerable<(string En, string Fr)> traductions, string modele)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync(
            """
            INSERT INTO traductions_titres_fr (en, fr, modele) VALUES (@En, @Fr, @modele)
            ON CONFLICT (md5(en)) DO UPDATE SET fr = EXCLUDED.fr, modele = EXCLUDED.modele, traduit_le = now()
            """, traductions.Select(t => new { t.En, t.Fr, modele }));
        return await AppliquerTraductionsFrAsync();
    }

    /// <summary>
    /// Applique la mémoire des traductions en->fr aux votes UE dont le titre est encore l'original anglais. À rejouer à CHAQUE import : le
    /// ré-import d'un vote remet le titre anglais de la source (et `titre_fr_auto` à faux) ; la mémoire le retraduit sans relancer le modèle.
    /// </summary>
    public async Task<int> AppliquerTraductionsFrAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync(
            """
            UPDATE scrutins s SET titre = tr.fr, titre_fr_auto = true FROM traductions_titres_fr tr
             WHERE s.chambre = 'UE' AND s.titre_en IS NOT NULL AND s.titre = s.titre_en AND tr.en = s.titre_en
            """);
    }

    /// <summary>
    /// Titres ITALIENS (Chambre et Sénat d'Italie) pas encore dans la mémoire des traductions vers <paramref name="langue"/> (« en » ou « fr »).
    /// Le titre original reste dans <c>titre</c> : les traductions vont dans <c>titre_en</c> / <c>titre_fr</c>.
    /// </summary>
    public async Task<IReadOnlyList<string>> LireTitresItaliensATraduireAsync(string langue, int limite)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<string>(
            """
            SELECT DISTINCT s.titre FROM scrutins s
             WHERE s.chambre IN ('ITCAMERA', 'ITSENATE')
               AND NOT EXISTS (SELECT 1 FROM traductions_titres_it tr WHERE tr.it = s.titre AND tr.langue = @langue)
             ORDER BY s.titre LIMIT @limite
            """, new { langue, limite })).ToList();
    }

    /// <summary>Enregistre des traductions de titres italiens dans la mémoire (clé : titre italien + langue).</summary>
    public async Task EcrireTraductionsItAsync(IEnumerable<(string It, string Texte)> traductions, string langue, string modele)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync(
            """
            INSERT INTO traductions_titres_it (it, langue, texte, modele) VALUES (@It, @langue, @Texte, @modele)
            ON CONFLICT (md5(it), langue) DO UPDATE SET texte = EXCLUDED.texte, modele = EXCLUDED.modele, traduit_le = now()
            """, traductions.Select(t => new { t.It, t.Texte, langue, modele }));
    }

    /// <summary>Applique la mémoire aux votes italiens qui n'ont pas encore la traduction (nouveaux votes d'un titre déjà connu compris).</summary>
    public async Task<int> AppliquerTraductionsItAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        var n = await conn.ExecuteAsync(
            """
            UPDATE scrutins s SET titre_en = tr.texte, titre_en_auto = true FROM traductions_titres_it tr
             WHERE s.chambre IN ('ITCAMERA', 'ITSENATE') AND tr.it = s.titre AND tr.langue = 'en' AND s.titre_en IS DISTINCT FROM tr.texte
            """);
        n += await conn.ExecuteAsync(
            """
            UPDATE scrutins s SET titre_fr = tr.texte FROM traductions_titres_it tr
             WHERE s.chambre IN ('ITCAMERA', 'ITSENATE') AND tr.it = s.titre AND tr.langue = 'fr' AND s.titre_fr IS DISTINCT FROM tr.texte
            """);
        return n;
    }

    /// <summary>
    /// Titres OFFICIELS allemands ou italiens de votes suisses déjà en base (<paramref name="langue"/> : « de » ou « it »), désignés par la chambre et le
    /// numéro du vote. Ne réécrit que ce qui change.
    /// </summary>
    public async Task<int> MettreTitresChAsync(string chambre, string langue, IReadOnlyList<(long Numero, string Titre)> titres)
    {
        if (titres.Count == 0) return 0;
        var colonne = langue == "de" ? "titre_de" : "titre_it";   // liste fermée : jamais un nom de colonne venu d'ailleurs
        await using var conn = new NpgsqlConnection(connectionString);
        // Une seule requête pour des milliers de titres : les deux tableaux sont dépliés en parallèle par unnest.
        return await conn.ExecuteAsync(
            $"""
             UPDATE scrutins s SET {colonne} = t.titre FROM unnest(@numeros, @textes) AS t(numero, titre)
              WHERE s.chambre = @chambre AND s.numero = t.numero AND s.{colonne} IS DISTINCT FROM t.titre
             """, new { chambre, numeros = titres.Select(x => (int)x.Numero).ToArray(), textes = titres.Select(x => x.Titre).ToArray() }, commandTimeout: 120);
    }

    /// <summary>Référence du document voté de votes européens déjà en base (rattrapage d'après la liste de la source, sans appel par vote).</summary>
    public async Task<int> MettreDocumentsUeAsync(IReadOnlyList<(string Id, string Document)> documents)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync(
            """
            UPDATE scrutins s SET document_ref = t.doc FROM unnest(@ids, @docs) AS t(id, doc)
             WHERE s.chambre = 'UE' AND s.id = t.id AND s.document_ref IS DISTINCT FROM t.doc
            """, new { ids = documents.Select(d => "EP-" + d.Id).ToArray(), docs = documents.Select(d => d.Document).ToArray() });
    }

    /// <summary>Procédures des votes principaux UE auxquelles il manque un titre officiel allemand ou italien.</summary>
    public async Task<IReadOnlyList<string>> LireProceduresSansTitreUeAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<string>(
            """
            SELECT DISTINCT dossier_ref FROM scrutins
             WHERE chambre = 'UE' AND sur_ensemble AND dossier_ref IS NOT NULL AND (titre_de IS NULL OR titre_de_auto OR titre_it IS NULL)   -- une traduction cède la place au titre officiel
            """)).ToList();
    }

    /// <summary>Titres officiels allemand et italien des votes principaux d'une procédure ; une langue absente de la source ne remplace rien.</summary>
    public async Task<int> MettreTitresDeItUeAsync(string reference, string? de, string? it)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync(
            """
            UPDATE scrutins SET titre_de = COALESCE(@de, titre_de), titre_de_auto = titre_de_auto AND @de::text IS NULL, titre_it = COALESCE(@it, titre_it)
             WHERE chambre = 'UE' AND sur_ensemble AND dossier_ref = @reference
            """, new { reference, de, it });
    }

    /// <summary>
    /// Votes à titrer en allemand par traduction, avec le titre D'ORIGINE et sa langue : français (Assemblée et Sénat, votes sur l'ensemble comme
    /// pour l'anglais), anglais (Royaume-Uni, États-Unis, Irlande, Canada, Parlement européen), italien. La Suisse et les votes principaux européens
    /// ont des titres allemands officiels : un titre officiel n'est jamais remplacé.
    /// </summary>
    private const string SourcesAllemand =
        """
        SELECT id,
               CASE WHEN chambre IN ('AN', 'SENAT') THEN 'fr' WHEN chambre IN ('ITCAMERA', 'ITSENATE') THEN 'it' ELSE 'en' END AS langue,
               CASE WHEN chambre IN ('AN', 'SENAT', 'ITCAMERA', 'ITSENATE') THEN titre ELSE COALESCE(titre_en, titre) END AS original
          FROM scrutins
         WHERE (titre_de IS NULL OR titre_de_auto)
           AND ((chambre IN ('AN', 'SENAT') AND sur_ensemble)
                OR chambre IN ('ITCAMERA', 'ITSENATE', 'COMMONS', 'LORDS', 'USHOUSE', 'USSENATE', 'IEDAIL', 'IESEANAD', 'CACOMMONS', 'CASENATE', 'UE'))
        """;

    /// <summary>Titres d'une langue d'origine pas encore dans la mémoire des traductions vers l'allemand (distincts : un titre n'est traduit qu'une fois).</summary>
    public async Task<IReadOnlyList<string>> LireTitresATraduireDeAsync(string langue, int limite)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<string>(
            $"""
             SELECT DISTINCT x.original FROM ({SourcesAllemand}) x
              WHERE x.langue = @langue AND NOT EXISTS (SELECT 1 FROM traductions_titres_de tr WHERE tr.original = x.original AND tr.langue = x.langue)
              ORDER BY x.original LIMIT @limite
             """, new { langue, limite }, commandTimeout: 120)).ToList();
    }

    /// <summary>Enregistre des traductions vers l'allemand (clé : titre d'origine + sa langue).</summary>
    public async Task EcrireTraductionsDeAsync(IEnumerable<(string Original, string De)> traductions, string langue, string modele)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync(
            """
            INSERT INTO traductions_titres_de (original, langue, texte, modele) VALUES (@Original, @langue, @De, @modele)
            ON CONFLICT (md5(original), langue) DO UPDATE SET texte = EXCLUDED.texte, modele = EXCLUDED.modele, traduit_le = now()
            """, traductions.Select(t => new { t.Original, t.De, langue, modele }));
    }

    /// <summary>Applique la mémoire aux votes sans titre allemand (ou dont la traduction ne correspond plus au titre d'origine), en la marquant automatique.</summary>
    public async Task<int> AppliquerTraductionsDeAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync(
            $"""
             UPDATE scrutins s SET titre_de = tr.texte, titre_de_auto = true
               FROM ({SourcesAllemand}) x JOIN traductions_titres_de tr ON tr.original = x.original AND tr.langue = x.langue
              WHERE s.id = x.id AND s.titre_de IS DISTINCT FROM tr.texte
             """, commandTimeout: 300);
    }

    /// <summary>
    /// Décisions du Conseil constitutionnel : ajout ou mise à jour des seules lignes qui changent, et retrait de celles que la source a supprimées.
    /// Retourne le nombre de lignes écrites ou retirées.
    /// </summary>
    public async Task<int> EcrireDecisionsCcAsync(IReadOnlyList<DecisionCcRow> decisions, IReadOnlyList<string> retirees)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var n = await conn.ExecuteAsync(
            """
            INSERT INTO decisions_cc AS d (id, nature, numero, date_decision, titre, solution, url, loi_titre, disposition)
            VALUES (@Id, @Nature, @Numero, @Date::date, @Titre, @Solution, @Url, @LoiTitre, @Disposition)
            ON CONFLICT (id) DO UPDATE SET nature = EXCLUDED.nature, numero = EXCLUDED.numero, date_decision = EXCLUDED.date_decision, titre = EXCLUDED.titre,
                solution = EXCLUDED.solution, url = EXCLUDED.url, loi_titre = EXCLUDED.loi_titre, disposition = EXCLUDED.disposition
              WHERE (d.nature, d.numero, d.date_decision, d.titre, d.solution, d.url, d.loi_titre, d.disposition)
                    IS DISTINCT FROM (EXCLUDED.nature, EXCLUDED.numero, EXCLUDED.date_decision, EXCLUDED.titre, EXCLUDED.solution, EXCLUDED.url, EXCLUDED.loi_titre, EXCLUDED.disposition)
            """,
            decisions.Select(d => new { d.Id, d.Nature, d.Numero, Date = d.Date.ToDateTime(default), d.Titre, d.Solution, d.Url, d.LoiTitre, d.Disposition }), tx);
        if (retirees.Count > 0) n += await conn.ExecuteAsync("DELETE FROM decisions_cc WHERE id = ANY(@ids)", new { ids = retirees.ToArray() }, tx);
        await tx.CommitAsync();
        return n;
    }

    /// <summary>
    /// Libellés français des décisions du Conseil constitutionnel (objet, loi déférée, solution) pas encore traduits vers <paramref name="langue"/>
    /// (« en » ou « de »). La disposition citée n'est PAS traduite : c'est un extrait mot pour mot.
    /// </summary>
    public async Task<IReadOnlyList<string>> LireTextesCcATraduireAsync(string langue, int limite)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<string>(
            """
            SELECT x.t FROM (SELECT titre AS t FROM decisions_cc UNION SELECT loi_titre FROM decisions_cc UNION SELECT solution FROM decisions_cc) x
             WHERE x.t IS NOT NULL AND NOT EXISTS (SELECT 1 FROM traductions_cc tr WHERE tr.original = x.t AND tr.langue = @langue)
             ORDER BY x.t LIMIT @limite
            """, new { langue, limite })).ToList();
    }

    /// <summary>Enregistre des traductions de libellés du Conseil constitutionnel (clé : texte français + langue).</summary>
    public async Task<int> EcrireTraductionsCcAsync(IEnumerable<(string Original, string Texte)> traductions, string langue, string modele)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync(
            """
            INSERT INTO traductions_cc (original, langue, texte, modele) VALUES (@Original, @langue, @Texte, @modele)
            ON CONFLICT (md5(original), langue) DO UPDATE SET texte = EXCLUDED.texte, modele = EXCLUDED.modele, traduit_le = now()
            """, traductions.Select(t => new { t.Original, t.Texte, langue, modele }));
    }

    /// <summary>Titres anglais d'origine (HowTheyVote) des votes UE déjà importés : rattrapage de la colonne titre_en.</summary>
    public async Task<int> MettreTitresEnUeAsync(IEnumerable<(string Id, string Titre)> titres)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync("UPDATE scrutins SET titre_en = @Titre, titre_en_auto = false WHERE id = @Id AND chambre = 'UE'",
            titres.Select(t => new { Id = "EP-" + t.Id, t.Titre }));
    }

    // ------------------------------------------------------------------ Décisions du Sénat (DOSLEG)

    /// <summary>
    /// Remplace les décisions de séance du Sénat (chambre « SENAT » de texte_etapes). Règles :
    ///  - seulement les LOIS : les propositions de résolution (européennes, article 34-1, règlement, commissions d'enquête, motions référendaires)
    ///    ont leur propre page de votes ;
    ///  - seulement à partir du premier scrutin public du Sénat de nos données : avant, on ne pourrait pas dire « sans scrutin public » ;
    ///  - un scrutin public SUR L'ENSEMBLE du même texte à ±3 jours est lié à la décision ; sans lui, « sans scrutin public » n'est affirmé que
    ///    si AUCUN scrutin sur l'ensemble du Sénat non rattaché à un texte n'a eu lieu à ±3 jours (il pourrait être le vote de ce texte : pas de « main levée »).
    /// Le lien avec les scrutins se fait ensuite (<see cref="RelierEtapesSenatAsync"/>) : le rattachement des scrutins aux textes a besoin de ces lignes.
    /// </summary>
    public async Task<int> EcrireEtapesSenatAsync(IReadOnlyList<EtapeSenatRow> etapes)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await conn.ExecuteAsync("DELETE FROM texte_etapes WHERE chambre = 'SENAT'", transaction: tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO texte_etapes (id, dossier_an, senat_chemin, texte_id, code_acte, date_acte, resultat, scrutin_id, sans_scrutin_public, chambre)
            SELECT v.id, NULL, NULL, v.texte_id, v.code, v.d, v.res, NULL, false, 'SENAT'
              FROM unnest(@ids::text[], @textes::text[], @codes::text[], @dates::date[], @resultats::text[]) AS v(id, texte_id, code, d, res)
              JOIN textes t ON t.id = v.texte_id
             WHERE t.type_code NOT IN ('pac', 'pprp', 'ppre', 'ppra', 'enq', 'dape', 'mref')   -- résolutions et assimilés : pas des lois
               AND v.d >= (SELECT min(date_scrutin) FROM scrutins WHERE chambre = 'SENAT')
            ON CONFLICT (id) DO NOTHING
            """, new
            {
                ids = etapes.Select(e => e.Id).ToArray(), textes = etapes.Select(e => e.TexteId).ToArray(),
                codes = etapes.Select(e => e.CodeActe).ToArray(), dates = etapes.Select(e => e.DateActe.ToDateTime(TimeOnly.MinValue)).ToArray(),
                resultats = etapes.Select(e => e.Resultat).ToArray(),
            }, tx);
        await tx.CommitAsync();
        return etapes.Count;
    }

    /// <summary>
    /// Après le rattachement des scrutins aux textes : lie chaque décision du Sénat au scrutin public sur l'ensemble du même texte, et marque
    /// « sans scrutin public » celles qui n'en ont pas. Retourne (décisions, liées à un scrutin, sans scrutin public).
    /// </summary>
    public async Task<(int Ecrites, int Liees, int SansScrutin)> RelierEtapesSenatAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync("UPDATE texte_etapes SET scrutin_id = NULL, sans_scrutin_public = false WHERE chambre = 'SENAT'", transaction: tx);

        // Lien avec le scrutin public sur l'ensemble du même texte, le plus proche à ±3 jours.
        await conn.ExecuteAsync(
            """
            UPDATE texte_etapes e SET scrutin_id = m.sid
              FROM (SELECT DISTINCT ON (e2.id) e2.id AS eid, s.id AS sid
                      FROM texte_etapes e2
                      JOIN scrutins s ON s.chambre = 'SENAT' AND s.sur_ensemble AND s.texte_id = e2.texte_id
                                     AND abs(s.date_scrutin - e2.date_acte) <= 3
                     WHERE e2.chambre = 'SENAT'
                     ORDER BY e2.id, abs(s.date_scrutin - e2.date_acte)) m
             WHERE e.id = m.eid
            """, transaction: tx);
        // « Sans scrutin public » : aucun scrutin sur l'ensemble du Sénat NON RATTACHÉ à un texte à ±3 jours (un scrutin rattaché à un autre texte n'est
        // pas celui-ci ; un scrutin sans texte pourrait l'être : dans ce cas on n'affirme rien).
        await conn.ExecuteAsync(
            """
            UPDATE texte_etapes e SET sans_scrutin_public = true
             WHERE e.chambre = 'SENAT' AND e.scrutin_id IS NULL
               AND NOT EXISTS (SELECT 1 FROM scrutins s WHERE s.chambre = 'SENAT' AND s.sur_ensemble AND s.texte_id IS NULL AND abs(s.date_scrutin - e.date_acte) <= 3)
            """, transaction: tx);
        var (n, liees, sans) = await conn.QuerySingleAsync<(int, int, int)>(
            "SELECT count(*)::int, count(*) FILTER (WHERE scrutin_id IS NOT NULL)::int, count(*) FILTER (WHERE sans_scrutin_public)::int FROM texte_etapes WHERE chambre = 'SENAT'",
            transaction: tx);
        await tx.CommitAsync();
        return (n, liees, sans);
    }


    // ------------------------------------------------------------------ Étapes de lecture (Dossiers législatifs de l'AN)

    /// <summary>
    /// Remplace les étapes d'une législature (suppression puis insertion : l'import se rejoue sans doublon) puis rattache chaque dossier à
    /// un texte : (1) par l'adresse du dossier AN enregistrée sur le texte, (2) par un scrutin public cité par une décision du dossier,
    /// (3) les autres décisions du même dossier suivent. Un dossier sans rattachement reste en base, sans texte (non affiché).
    /// </summary>
    public async Task<(int Etapes, int SansScrutin, int Rattachees)> EcrireEtapesAsync(IReadOnlyList<EtapeRow> etapes, int legislature)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await conn.ExecuteAsync("DELETE FROM texte_etapes WHERE dossier_an LIKE @prefixe", new { prefixe = $"DLR5L{legislature}N%" }, tx);

        // Le scrutin cité n'est lié que s'il existe en base (clé étrangère) ; sinon l'étape reste « avec scrutin public » sans lien.
        var connus = (await conn.QueryAsync<string>("SELECT id FROM scrutins WHERE chambre = 'AN' AND legislature = @l", new { l = (short)legislature }, tx)).ToHashSet();
        await conn.ExecuteAsync(
            """
            INSERT INTO texte_etapes (id, dossier_an, senat_chemin, code_acte, date_acte, resultat, scrutin_id, sans_scrutin_public, article_49_3)
            VALUES (@Id, @DossierAn, @SenatChemin, @CodeActe, @DateActe, @Resultat, @ScrutinId, @SansScrutinPublic, @Article493)
            ON CONFLICT (id) DO NOTHING
            """,
            etapes.Select(e => new
            {
                e.Id, e.DossierAn, e.SenatChemin, e.CodeActe, DateActe = e.DateActe.ToDateTime(default), e.Resultat,
                ScrutinId = e.ScrutinId is not null && connus.Contains(e.ScrutinId) ? e.ScrutinId : null, e.SansScrutinPublic, e.Article493,
            }), tx);

        // (1) adresse du dossier AN portée par le texte (…/DLR5L17N50450.asp) ; DISTINCT ON : un seul texte par dossier, toujours le même.
        await conn.ExecuteAsync(
            """
            UPDATE texte_etapes e SET texte_id = x.texte_id
              FROM (SELECT DISTINCT ON (e2.dossier_an) e2.dossier_an, t.id AS texte_id
                      FROM texte_etapes e2 JOIN textes t ON t.url_dossier_an LIKE '%' || e2.dossier_an || '.%'
                     WHERE e2.dossier_an LIKE @prefixe ORDER BY e2.dossier_an, t.id) x
             WHERE e.dossier_an = x.dossier_an AND e.texte_id IS NULL
            """, new { prefixe = $"DLR5L{legislature}N%" }, tx);
        // (1 bis) dossier du Sénat cité par le dossier AN = signet de l'adresse du dossier Sénat du texte (…/pjl24-123.html).
        await conn.ExecuteAsync(
            """
            UPDATE texte_etapes e SET texte_id = x.texte_id
              FROM (SELECT DISTINCT ON (e2.dossier_an) e2.dossier_an, t.id AS texte_id
                      FROM texte_etapes e2 JOIN textes t ON t.url_dossier_senat LIKE '%/' || e2.senat_chemin || '.html%'
                     WHERE e2.dossier_an LIKE @prefixe AND e2.senat_chemin IS NOT NULL AND e2.texte_id IS NULL ORDER BY e2.dossier_an, t.id) x
             WHERE e.dossier_an = x.dossier_an AND e.texte_id IS NULL
            """, new { prefixe = $"DLR5L{legislature}N%" }, tx);
        // (2) un scrutin public de la décision est déjà rattaché à un texte (rapprochement par titre à l'import des textes).
        await conn.ExecuteAsync(
            """
            UPDATE texte_etapes e SET texte_id = s.texte_id
              FROM scrutins s WHERE e.texte_id IS NULL AND e.scrutin_id = s.id AND s.texte_id IS NOT NULL
            """, transaction: tx);
        // (3) les autres décisions du même dossier suivent le texte trouvé.
        await conn.ExecuteAsync(
            """
            UPDATE texte_etapes e SET texte_id = x.texte_id
              FROM (SELECT dossier_an, min(texte_id) AS texte_id FROM texte_etapes WHERE texte_id IS NOT NULL GROUP BY dossier_an) x
             WHERE e.dossier_an = x.dossier_an AND e.texte_id IS NULL
            """, transaction: tx);

        var stats = await conn.QuerySingleAsync<(int Total, int Sans, int Rattachees)>(
            "SELECT count(*)::int, count(*) FILTER (WHERE sans_scrutin_public)::int, count(*) FILTER (WHERE texte_id IS NOT NULL)::int FROM texte_etapes WHERE dossier_an LIKE @prefixe",
            new { prefixe = $"DLR5L{legislature}N%" }, tx);
        await tx.CommitAsync();
        return (stats.Total, stats.Sans, stats.Rattachees);
    }

    // ------------------------------------------------------------------ Parlement européen (import incrémental)

    /// <summary>Identifiants des scrutins déjà en base pour une chambre, et date du plus récent (imports incrémentaux Parlement européen et Communes).</summary>
    public async Task<(HashSet<string> Ids, DateOnly? PlusRecent)> LireScrutinsAsync(string chambre)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        var rows = (await conn.QueryAsync<(string Id, DateTime Date)>("SELECT id, date_scrutin FROM scrutins WHERE chambre = @chambre", new { chambre })).ToList();
        return (rows.Select(r => r.Id).ToHashSet(), rows.Count == 0 ? null : DateOnly.FromDateTime(rows.Max(r => r.Date)));
    }

    /// <summary>
    /// Numérotation continue d'un Congrès pour la Chambre des États-Unis (le greffe numérote de 1 à chaque session) : <c>Decalage</c> = plus grand numéro écrit AVANT <paramref name="debutAnnee"/>
    /// (0 pour la première année : la 2e session reprend après le dernier numéro de la 1re), <c>Dernier</c> = dernier numéro écrit dans l'année (l'import ne lit que les votes suivants).
    /// </summary>
    public async Task<(int Decalage, int Dernier)> NumerotationAsync(string chambre, int legislature, DateOnly debutAnnee)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        var (avant, dans) = await conn.QuerySingleAsync<(int, int)>(
            """
            SELECT COALESCE(max(numero) FILTER (WHERE date_scrutin < @debut), 0)::int,
                   COALESCE(max(numero) FILTER (WHERE date_scrutin >= @debut AND date_scrutin < @fin), 0)::int
              FROM scrutins WHERE chambre = @chambre AND legislature = @leg
            """, new { chambre, leg = (short)legislature, debut = debutAnnee.ToDateTime(default), fin = debutAnnee.AddYears(1).ToDateTime(default) });
        return (avant, dans > 0 ? dans - avant : 0);
    }

    /// <summary>Identifiants des scrutins UE déjà en base (l'import UE ne relit que les votes nouveaux) et date du plus récent.</summary>
    public async Task<(HashSet<string> Ids, DateOnly? PlusRecent)> LireScrutinsUeAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        // « À relire » : tout vote sans résultat (HowTheyVote le publie parfois après le détail des voix), revérifié à chaque import. Il est écarté des
        // identifiants « déjà en base » mais compte pour la date du plus récent vote connu.
        var rows = (await conn.QueryAsync<(string Id, DateTime Date, bool ARelire)>(
            "SELECT id, date_scrutin, sort IS NULL FROM scrutins WHERE chambre = 'UE'")).ToList();
        return (rows.Where(r => !r.ARelire).Select(r => r.Id).ToHashSet(), rows.Count == 0 ? null : DateOnly.FromDateTime(rows.Max(r => r.Date)));
    }

    /// <summary>Références de procédure (ex. « 2025/0264(CNS) ») des votes principaux UE, pour le rattrapage des titres français.</summary>
    public async Task<IReadOnlyList<string>> LireReferencesUeAsync()
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return (await conn.QueryAsync<string>(
            "SELECT DISTINCT dossier_ref FROM scrutins WHERE chambre = 'UE' AND sur_ensemble AND dossier_ref IS NOT NULL")).ToList();
    }

    /// <summary>Remplace le titre (et la note de source) de tous les votes principaux d'une procédure UE.</summary>
    public async Task<int> MettreTitreUeAsync(string reference, string titre, string note)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        return await conn.ExecuteAsync(
            "UPDATE scrutins SET titre = @titre, note = @note WHERE chambre = 'UE' AND sur_ensemble AND dossier_ref = @reference",
            new { reference, titre, note });
    }

    /// <summary>Ajoute ou met à jour groupes et eurodéputés (upsert, jamais de suppression : l'import UE est incrémental).</summary>
    public async Task EcrireMembresUeAsync(IEnumerable<GroupeRow> groupes, IEnumerable<ParlementaireRow> parlementaires)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await conn.ExecuteAsync(
            """
            INSERT INTO groupes (id, chambre, legislature, sigle, libelle, couleur, ordre)
            VALUES (@Id, @Chambre, @Legislature, @Sigle, @Libelle, @Couleur, @Ordre)
            ON CONFLICT (id) DO UPDATE SET sigle = EXCLUDED.sigle, libelle = EXCLUDED.libelle, couleur = COALESCE(groupes.couleur, EXCLUDED.couleur)
            """, groupes.Select(g => new { g.Id, g.Chambre, Legislature = (short?)g.Legislature, g.Sigle, g.Libelle, g.Couleur, g.Ordre }), tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO parlementaires (id, chambre, civilite, prenom, nom, slug, departement, circonscription)
            VALUES (@Id, @Chambre, @Civilite, @Prenom, @Nom, @Slug, @Departement, @Circonscription)
            ON CONFLICT (id) DO UPDATE SET prenom = EXCLUDED.prenom, nom = EXCLUDED.nom,
                departement = EXCLUDED.departement, circonscription = EXCLUDED.circonscription
            """, parlementaires, tx);
        await tx.CommitAsync();
    }

    /// <summary>
    /// Reconstruit les mandats et groupes des eurodéputés à partir des votes : le PE n'a pas d'annuaire daté en open data.
    /// Mandat = du premier au dernier vote où l'élu figure (y compris « n'a pas pris part »), sans fin s'il figure dans le vote le
    /// plus récent. Fusionné avec l'existant pour que l'import reste incrémental, dans les deux sens :
    /// - votes PLUS RÉCENTS que ceux déjà en base : un élu qu'ils ne listent plus a quitté le PE (fin = ancien dernier vote) ;
    /// - votes PLUS ANCIENS (reprise de l'historique) : on avance seulement le début des mandats, on ne termine personne
    ///   (un élu absent des vieux votes est simplement arrivé plus tard).
    /// Groupe : le dernier connu (les votes, eux, portent le groupe du jour du vote).
    /// </summary>
    public Task EcrireMandatsUeAsync(IReadOnlyDictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)> vus, DateOnly? ancienPlusRecent) =>
        EcrireMandatsDeduitsAsync(Chambres.UE, ParlementEuropeenSource.Legislature, vus, ancienPlusRecent);

    /// <summary>
    /// Version générale de la reconstruction des mandats (règles de <see cref="EcrireMandatsUeAsync"/>) pour toute chambre dont l'annuaire n'est pas daté en
    /// open data : mandat = du premier au dernier scrutin où l'élu figure. Les suppressions sont limitées à la chambre (jointure sur parlementaires) :
    /// un numéro de législature identique dans deux chambres ne s'efface jamais mutuellement.
    /// <paramref name="terminee"/> : législature close (historique). Le mandat va du premier au dernier scrutin vu, sans fin ouverte ; fusionné avec l'existant
    /// (début = le plus ancien, fin = la plus tardive) pour qu'une reprise après interruption n'efface rien ; les appartenances de groupe effacées sont
    /// limitées à la période de CETTE législature (sinon un élu de deux législatures perdrait son groupe de l'autre).
    /// </summary>
    public async Task EcrireMandatsDeduitsAsync(string chambre, int legislature, IReadOnlyDictionary<string, (DateOnly Premier, DateOnly Dernier, string GroupeId)> vus, DateOnly? ancienPlusRecent, bool terminee = false)
    {
        var leg = (short)legislature;
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var existants = (await conn.QueryAsync<(string Id, DateTime Debut, DateTime? Fin)>(
            "SELECT m.parlementaire_id, m.date_debut, m.date_fin FROM mandats m JOIN parlementaires p ON p.id = m.parlementaire_id WHERE m.legislature = @leg AND p.chambre = @chambre", new { leg, chambre }, tx))
            .ToDictionary(r => r.Id);

        var plusRecentLu = vus.Values.Max(v => v.Dernier);
        var remonteLhistorique = ancienPlusRecent is not null && plusRecentLu <= ancienPlusRecent;
        if (terminee) remonteLhistorique = true;

        var lignes = new List<(string Id, DateTime Debut, DateTime? Fin, string GroupeId)>();
        foreach (var (id, e) in existants)
        {
            if (vus.ContainsKey(id)) continue;
            // Non listé : parti du PE seulement si cet import contient des votes plus récents que ceux déjà connus.
            DateTime? fin = remonteLhistorique ? e.Fin : e.Fin ?? ancienPlusRecent?.ToDateTime(default) ?? e.Debut;
            lignes.Add((id, e.Debut, fin, ""));
        }
        foreach (var (id, v) in vus)
        {
            var premier = v.Premier.ToDateTime(default);
            var aExistant = existants.TryGetValue(id, out var e);
            var debut = aExistant && e.Debut < premier ? e.Debut : premier;
            DateTime? fin = terminee
                ? (aExistant && e.Fin is { } fe && fe > v.Dernier.ToDateTime(default) ? fe : v.Dernier.ToDateTime(default))
                : aExistant
                ? (remonteLhistorique ? e.Fin : (v.Dernier >= plusRecentLu ? null : v.Dernier.ToDateTime(default)))
                : (v.Dernier >= plusRecentLu && !remonteLhistorique ? null : v.Dernier.ToDateTime(default));
            lignes.Add((id, debut, fin, v.GroupeId));
        }

        await conn.ExecuteAsync("DELETE FROM mandats m USING parlementaires p WHERE p.id = m.parlementaire_id AND m.legislature = @leg AND p.chambre = @chambre", new { leg, chambre }, tx);
        await conn.ExecuteAsync(
            "INSERT INTO mandats (parlementaire_id, legislature, date_debut, date_fin) VALUES (@Id, @leg, @Debut, @Fin)",
            lignes.Select(x => new { x.Id, leg, x.Debut, x.Fin }), tx);

        // Groupe : une appartenance par eurodéputé (la plus récente connue), du début du mandat à sa fin. Un élu non listé dans
        // cet import garde l'appartenance existante.
        // Législature terminée : seulement les appartenances de sa période (voir la note de la méthode) ; sinon toutes, comme avant.
        var debutPeriode = terminee ? lignes.Min(x => x.Debut) : DateTime.MinValue;
        var finPeriode = terminee ? lignes.Max(x => x.Fin ?? x.Debut) : DateTime.MaxValue;
        await conn.ExecuteAsync(
            "DELETE FROM groupe_appartenances WHERE parlementaire_id = ANY(@ids) AND groupe_id IN (SELECT id FROM groupes WHERE chambre = @chambre) AND date_debut >= @debutPeriode AND date_debut <= @finPeriode",
            new { ids = vus.Keys.ToArray(), chambre, debutPeriode, finPeriode }, tx);
        await conn.ExecuteAsync(
            "INSERT INTO groupe_appartenances (parlementaire_id, groupe_id, date_debut, date_fin) VALUES (@Id, @GroupeId, @Debut, @Fin)",
            lignes.Where(x => x.GroupeId != "").Select(x => new { x.Id, x.GroupeId, x.Debut, x.Fin }), tx);
        await tx.CommitAsync();
    }

    /// <summary>
    /// Mandats DATÉS des pairs (entrée / sortie de la Chambre, d'après l'annuaire des membres) et leur parti. Remplace ceux des pairs fournis, sans toucher aux autres :
    /// l'import d'une période n'efface jamais un pair d'une autre période. <c>legislature</c> reste NULL : un pair n'est pas élu pour une législature (comme au Sénat),
    /// les requêtes acceptent déjà « legislature IS NULL ». Le parti est le DERNIER connu (la source ne donne pas l'historique) : un pair qui a changé de parti apparaît,
    /// s'il est absent, dans son parti actuel ; ses votes, eux, portent le parti du jour.
    /// </summary>
    public async Task EcrirePairsAsync(IReadOnlyCollection<(string Id, DateOnly Debut, DateOnly? Fin, string? GroupeId, string? Statut)> pairs)
    {
        if (pairs.Count == 0) return;
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var ids = pairs.Select(p => p.Id).ToArray();
        await conn.ExecuteAsync("DELETE FROM mandats WHERE parlementaire_id = ANY(@ids)", new { ids }, tx);
        await conn.ExecuteAsync("DELETE FROM groupe_appartenances WHERE parlementaire_id = ANY(@ids)", new { ids }, tx);
        await conn.ExecuteAsync(
            "INSERT INTO mandats (parlementaire_id, legislature, date_debut, date_fin) VALUES (@Id, NULL, @Debut, @Fin)",
            pairs.Select(p => new { p.Id, Debut = p.Debut.ToDateTime(default), Fin = p.Fin?.ToDateTime(default) }), tx);
        await conn.ExecuteAsync(
            "INSERT INTO groupe_appartenances (parlementaire_id, groupe_id, date_debut, date_fin) VALUES (@Id, @GroupeId, @Debut, @Fin)",
            pairs.Where(p => p.GroupeId is not null).Select(p => new { p.Id, p.GroupeId, Debut = p.Debut.ToDateTime(default), Fin = p.Fin?.ToDateTime(default) }), tx);
        // Statut du jour (congé, suspension…) : remis à NULL quand il n'y en a plus (le pair est revenu).
        await conn.ExecuteAsync("UPDATE parlementaires SET statut = @Statut WHERE id = @Id", pairs.Select(p => new { p.Id, p.Statut }), tx);
        await tx.CommitAsync();
    }

    public async Task<(int Scrutins, long Votes, long Ignores)> EcrireScrutinsAsync(
        IEnumerable<ScrutinAvecVotes> scrutins, Annuaire annuaire, int tailleLot = 250)
    {
        var connus = annuaire.Parlementaires.Select(d => d.Id).ToHashSet();
        var groupesConnus = annuaire.Groupes.Select(g => g.Id).ToHashSet();

        int nbScrutins = 0;
        long nbVotes = 0, ignores = 0;

        foreach (var lot in scrutins.Chunk(tailleLot))
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            // `featured*` n'est jamais écrasé : c'est de l'éditorial (le choix des textes à la une se fait dans /Admin).
        // UPSERT : l'import se rejoue sans doublon et corrige les données si la source change (ex. une mise au point).
            await conn.ExecuteAsync(
                """
                INSERT INTO scrutins (id, chambre, legislature, numero, date_scrutin, titre, type_vote, sort, dossier_ref,
                                      sur_ensemble, nb_votants, nb_pour, nb_contre, nb_abstentions, nb_non_votants, mode_publication,
                                      nb_votes_manquants, nominatif_incomplet, note,
                                      type_vote_libelle, type_majorite, suffrages_exprimes, suffrages_requis, titre_en, confiance, document_ref)
                VALUES (@Id, @Chambre, @Legislature, @Numero, @DateScrutin, @Titre, @TypeVote, @Sort, @DossierRef,
                        @SurEnsemble, @NbVotants, @NbPour, @NbContre, @NbAbstentions, @NbNonVotants, @ModePublication,
                        @NbVotesManquants, @NbVotesManquants > 0, @Note,
                        @TypeVoteLibelle, @TypeMajorite, @SuffragesExprimes, @SuffragesRequis, @TitreEn, @Confiance, @DocumentRef)
                ON CONFLICT (id) DO UPDATE SET titre = EXCLUDED.titre, titre_fr_auto = false, type_vote = EXCLUDED.type_vote, sort = EXCLUDED.sort,
                    dossier_ref = EXCLUDED.dossier_ref, sur_ensemble = EXCLUDED.sur_ensemble,
                    nb_votants = EXCLUDED.nb_votants, nb_pour = EXCLUDED.nb_pour, nb_contre = EXCLUDED.nb_contre,
                    nb_abstentions = EXCLUDED.nb_abstentions, nb_non_votants = EXCLUDED.nb_non_votants,
                    mode_publication = EXCLUDED.mode_publication,
                    nb_votes_manquants = EXCLUDED.nb_votes_manquants, nominatif_incomplet = EXCLUDED.nominatif_incomplet,
                    note = EXCLUDED.note, type_vote_libelle = EXCLUDED.type_vote_libelle,
                    type_majorite = EXCLUDED.type_majorite, suffrages_exprimes = EXCLUDED.suffrages_exprimes,
                    suffrages_requis = EXCLUDED.suffrages_requis, confiance = EXCLUDED.confiance,
                    document_ref = COALESCE(EXCLUDED.document_ref, scrutins.document_ref),
                    -- titre_en : seulement quand la source en fournit un (UE) ; une traduction automatique déjà enregistrée n'est jamais effacée.
                    titre_en = COALESCE(EXCLUDED.titre_en, scrutins.titre_en)
                """,
                lot.Select(l => new
                {
                    l.Scrutin.Id, l.Scrutin.Chambre, Legislature = (short)l.Scrutin.Legislature, l.Scrutin.Numero,
                    DateScrutin = l.Scrutin.DateScrutin.ToDateTime(default),
                    l.Scrutin.Titre, l.Scrutin.TypeVote, l.Scrutin.Sort, l.Scrutin.DossierRef, l.Scrutin.SurEnsemble,
                    l.Scrutin.NbVotants, l.Scrutin.NbPour, l.Scrutin.NbContre, l.Scrutin.NbAbstentions,
                    l.Scrutin.NbNonVotants, l.Scrutin.ModePublication, l.Scrutin.NbVotesManquants, l.Scrutin.Note,
                    l.Scrutin.TypeVoteLibelle, l.Scrutin.TypeMajorite, l.Scrutin.SuffragesExprimes, l.Scrutin.SuffragesRequis, l.Scrutin.TitreEn, l.Scrutin.Confiance, l.Scrutin.DocumentRef,
                }), tx);

            // Les votes d'un scrutin sont REMPLACÉS en bloc (suppression puis COPY) : plus simple et plus sûr qu'un
            // différentiel, et la transaction garantit qu'on ne voit jamais un scrutin à moitié importé.
            await conn.ExecuteAsync("DELETE FROM votes WHERE scrutin_id = ANY(@ids)",
                new { ids = lot.Select(l => l.Scrutin.Id).ToArray() }, tx);

            await using (var copy = await conn.BeginBinaryImportAsync(
                """
                COPY votes (scrutin_id, parlementaire_id, groupe_id, position, par_delegation, rectifie, position_origine, origine_inconnue)
                FROM STDIN (FORMAT BINARY)
                """))
            {
                foreach (var l in lot)
                foreach (var v in l.Votes)
                {
                    if (!connus.Contains(v.ParlementaireId)) { ignores++; continue; }
                    await copy.StartRowAsync();
                    await copy.WriteAsync(v.ScrutinId, NpgsqlDbType.Text);
                    await copy.WriteAsync(v.ParlementaireId, NpgsqlDbType.Text);
                    await copy.WriteAsync(v.GroupeId is not null && groupesConnus.Contains(v.GroupeId) ? v.GroupeId : null, NpgsqlDbType.Text);
                    await copy.WriteAsync(v.Position, NpgsqlDbType.Text);
                    await copy.WriteAsync(v.ParDelegation, NpgsqlDbType.Boolean);
                    await copy.WriteAsync(v.Rectifie, NpgsqlDbType.Boolean);
                    await copy.WriteAsync(v.PositionOrigine, NpgsqlDbType.Text);
                    await copy.WriteAsync(v.OrigineInconnue, NpgsqlDbType.Boolean);
                    nbVotes++;
                }
                await copy.CompleteAsync();
            }

            await tx.CommitAsync();
            nbScrutins += lot.Length;
        }

        return (nbScrutins, nbVotes, ignores);
    }
}
