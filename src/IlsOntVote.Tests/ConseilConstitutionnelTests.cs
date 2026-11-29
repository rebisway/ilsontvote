using System.Xml.Linq;
using IlsOntVote.Importer;

namespace IlsOntVote.Tests;

/// <summary>Jeu CONSTIT : choix des archives, lecture d'une décision, disposition citée d'une QPC.</summary>
public class ConseilConstitutionnelTests
{
    [Fact]
    public void Archives_globale_la_plus_recente_puis_les_mises_a_jour_posterieures()
    {
        const string page = """<a href="CONSTIT_20261101-100000.tar.gz">a</a><a href="Freemium_constit_global_20261108-140000.tar.gz">g</a><a href="CONSTIT_20261123-213608.tar.gz">b</a><a href="CONSTIT_20261110-000000.tar.gz">c</a>""";
        Assert.Equal(["Freemium_constit_global_20261108-140000.tar.gz", "CONSTIT_20261110-000000.tar.gz", "CONSTIT_20261123-213608.tar.gz"], ConseilConstitutionnelSource.Archives(page));
    }

    private static XDocument Xml(string nature) => XDocument.Parse($"""
        <TEXTE_JURI_CONSTIT><ID>CONSTEXT1</ID><NATURE>{nature}</NATURE><TITRE>Titre</TITRE><DATE_DEC>2026-10-16</DATE_DEC><NUMERO>2026-1226</NUMERO>
        <SOLUTION>Conformité</SOLUTION><URL_CC>https://www.conseil-constitutionnel.fr/decision/x.htm</URL_CC>
        <BLOC_TEXTUEL>Elle est relative à la conformité aux droits et libertés que la Constitution garantit du 5° de l'article L. 231 du code électoral.<br/>Au vu des textes suivants :</BLOC_TEXTUEL></TEXTE_JURI_CONSTIT>
        """);

    [Fact]
    public void Lit_une_qpc_et_cite_la_disposition()
    {
        var d = ConseilConstitutionnelSource.Lire(Xml("QPC"))!;
        Assert.Equal(("QPC", "2026-1226", new DateOnly(2026, 10, 16)), (d.Nature, d.Numero, d.Date));
        Assert.Equal("du 5° de l'article L. 231 du code électoral", d.Disposition);
    }

    [Fact]
    public void Ignore_les_autres_natures_et_ne_devine_pas()
    {
        Assert.Null(ConseilConstitutionnelSource.Lire(Xml("AN")));
        Assert.Null(ConseilConstitutionnelSource.Disposition("Aucune formule connue."));
    }
}
