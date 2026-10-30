using System.Text.RegularExpressions;
using LanePets.Tests.Infra;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace LanePets.Tests.Autenticacao;

/// <summary>
/// Seguranca (30/10) — Fase 11 do plano de seguranca: em vez de testar rota por rota, a varredura pega TODAS as rotas
/// da API do proprio roteamento do ASP.NET e chama cada uma como um estranho chamaria.
///
///   1. sem sessao nenhuma ............ so as rotas de <see cref="Publicas"/> respondem; o resto e 401 ERR-4010;
///   2. com o token de um CLIENTE ..... nada do painel abre (o token do site nao vale no painel);
///   3. ADMIN SEM PERMISSAO NENHUMA ... toda leitura do painel e 403, menos o que e da propria conta (<see cref="DaPropriaSessao"/>);
///   e nenhuma resposta e 500.
///
/// Rota nova sem verificacao de sessao faz este teste falhar ate alguem decidir, de proposito, que ela e publica.
/// O corpo mandado preenche os campos comuns, para o 401/403 nao ser mascarado por "formato invalido".
/// </summary>
[Collection(ColecaoApi.Nome)]
public class VarreduraEndpointsTests(LanePetsApp app)
{
    /// <summary>Respondem sem sessao DE PROPOSITO (site, logins, codigos de senha, saude). CONTEXTO §6.44.</summary>
    private static readonly HashSet<string> Publicas = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET api/health", "POST api/login", "POST api/login/mfa", "POST api/logout", "POST api/financeiro_logout",
        "POST api/admin/senha/esqueci", "POST api/admin/senha/redefinir",
        "GET api/cliente/catalogo", "GET api/cliente/horarios", "GET api/cliente/google/config",
        "POST api/cliente/cadastro", "POST api/cliente/google", "POST api/cliente/login", "POST api/cliente/logout",
        "POST api/cliente/senha/esqueci", "POST api/cliente/senha/redefinir",
        "GET api/public/depoimentos", "GET api/public/numeros", "GET api/public/produtos", "GET api/public/seguros",
        "GET api/public/servicos", "GET api/public/unidades", "POST api/public/seguros/solicitacoes"
    };

    /// <summary>Basta estar logado no painel: dizem respeito a propria conta ou nao carregam dado de negocio.</summary>
    private static readonly HashSet<string> DaPropriaSessao = new(StringComparer.OrdinalIgnoreCase)
    {
        "GET api/admin/me", "GET api/admin/mfa", "GET api/auth_status",
        "GET api/admin/notificacoes",     // itens filtrados pela permissao de cada modulo (vazio aqui)
        "GET api/admin/estado",           // colecoes filtradas pela permissao (todas vazias aqui — conferido abaixo)
        "GET api/admin/unidades/lista",   // unidades e equipe por unidade (usadas na agenda); sem dinheiro nem cliente
        "GET api/unidades"                // nomes das unidades
    };

    private static object Corpo(string? token) => new
    {
        token, status = "x", petId = "x", servicoId = "x", unidade = "x", data = "x", horario = "x", produtoId = "x", quantidade = 1,
        planoId = "x", senha = "x", email = "x", nome = "x", telefone = "x", codigo = "x", ativo = true, ativa = true, motivo = "x",
        observacao = "x", formaPagamento = "x"
    };

    private List<(string Metodo, string Chave, string Url)> Rotas()
    {
        _ = app.Api();   // garante a aplicacao de pe
        var fonte = app.Services.GetRequiredService<EndpointDataSource>();
        return fonte.Endpoints.OfType<RouteEndpoint>()
            .Where(e => (e.RoutePattern.RawText ?? "").StartsWith("api/", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m =>
                (m, $"{m} {e.RoutePattern.RawText}", "/" + Regex.Replace(e.RoutePattern.RawText!, @"\{[^}]+\}", "x"))))
            .OrderBy(r => r.Item2).ToList();
    }

    private static Task<Resposta> Chamar(Api api, string metodo, string url, string? tokenPainel)
    {
        if (tokenPainel is not null && metodo is "GET" or "DELETE") url += (url.Contains('?') ? "&" : "?") + "token=" + tokenPainel;
        return api.Enviar(new HttpMethod(metodo), url, metodo is "GET" or "DELETE" ? null : Corpo(tokenPainel));
    }

    [Fact]
    public async Task Sem_sessao_so_as_rotas_publicas_respondem()
    {
        var rotas = Rotas();
        Assert.True(rotas.Count > 100, $"Só {rotas.Count} rotas encontradas — o roteamento mudou?");
        var falhas = new List<string>();
        foreach (var (metodo, chave, url) in rotas)
        {
            var r = await Chamar(app.Api(), metodo, url, null);
            if (r.Codigo >= 500) falhas.Add($"{chave} -> {r.Codigo}");
            else if (!Publicas.Contains(chave) && (r.Codigo != 401 || r.CodigoErro != "ERR-4010")) falhas.Add($"{chave} -> {r.Codigo} {r.CodigoErro} (esperado 401)");
        }
        Assert.True(falhas.Count == 0, "Rotas que responderam sem sessão:\n" + string.Join("\n", falhas));
        // A lista de publicas nao pode ter rota que nao existe mais (senao ela cresce sem ninguem notar).
        Assert.Empty(Publicas.Except(rotas.Select(r => r.Chave), StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Token_de_cliente_nao_abre_nada_do_painel()
    {
        var cliente = app.Api();
        await cliente.CadastrarCliente();
        var falhas = new List<string>();
        foreach (var (metodo, chave, url) in Rotas())
        {
            if (Publicas.Contains(chave) || chave.Contains("api/cliente/", StringComparison.OrdinalIgnoreCase)) continue;
            var r = await Chamar(cliente, metodo, url, null);
            if (r.Codigo != 401) falhas.Add($"{chave} -> {r.Codigo} {r.CodigoErro}");
        }
        Assert.True(falhas.Count == 0, "Rotas do painel que aceitaram o token do cliente:\n" + string.Join("\n", falhas));
        Assert.Equal(200, (await cliente.Get("/api/cliente/conta")).Codigo);   // e o token continua valendo onde deve
    }

    [Fact]
    public async Task Admin_sem_permissao_nenhuma_nao_le_dado_do_painel()
    {
        var painel = app.Api();
        var semNada = await painel.AdminCom(await painel.LoginAdmin());
        var falhas = new List<string>();
        foreach (var (metodo, chave, url) in Rotas().Where(r => r.Metodo == "GET" && !Publicas.Contains(r.Chave)
                     && !r.Chave.Contains("api/cliente/", StringComparison.OrdinalIgnoreCase)))
        {
            var r = await Chamar(painel, metodo, url, semNada);
            // financeiro_status pede o token da SENHA FINANCEIRA (outra porta): sem ele, 401.
            var esperado = DaPropriaSessao.Contains(chave) ? 200 : chave.Contains("financeiro_", StringComparison.OrdinalIgnoreCase) ? 401 : 403;
            if (r.Codigo != esperado) falhas.Add($"{chave} -> {r.Codigo} {r.CodigoErro} (esperado {esperado})");
        }
        Assert.True(falhas.Count == 0, "Leituras do painel com resultado inesperado para um admin sem permissão:\n" + string.Join("\n", falhas));

        // "estado" responde, mas vazio: nenhuma colecao de modulo sem permissao chega.
        var estado = await painel.Get($"/api/admin/estado?token={semNada}");
        foreach (var colecao in new[] { "agendamentos", "pets", "servicos", "produtos", "entradasESaidas", "clientes" })
            Assert.Equal(0, estado.Data.GetProperty(colecao).GetArrayLength());
    }
}
