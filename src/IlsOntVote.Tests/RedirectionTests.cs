using IlsOntVote.Web.Services;
using Microsoft.AspNetCore.Http;

namespace IlsOntVote.Tests;

/// <summary>
/// Redirections de langue : l'en-tête Location doit rester en ASCII. Le serveur refuse tout autre caractère (erreur 500 constatée sur des
/// adresses contenant « ø ») ; le contexte de test ne le vérifie pas, d'où l'assertion explicite.
/// </summary>
public class RedirectionTests
{
    [Theory]
    [InlineData("", "en", "/en/eurodepute/s%C3%B8ren")]
    [InlineData("?hl=fr", null, "/eurodepute/s%C3%B8ren")]
    [InlineData("?hl=en", null, "/en/eurodepute/s%C3%B8ren")]
    [InlineData("?hl=de", null, "/eurodepute/s%C3%B8ren")]
    public async Task Chemin_non_ascii_encode_dans_la_redirection(string requete, string? langueNavigateur, string attendu)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = HttpMethods.Get;
        ctx.Request.Path = "/eurodepute/søren";
        ctx.Request.QueryString = new QueryString(requete);
        if (langueNavigateur is not null) ctx.Request.Headers.AcceptLanguage = langueNavigateur;

        await Langue.Middleware(ctx, () => Task.CompletedTask);

        Assert.Equal(attendu, ctx.Response.Headers.Location.ToString());
    }
}
