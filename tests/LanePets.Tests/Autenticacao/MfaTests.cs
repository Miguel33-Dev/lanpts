using System.Text;
using System.Text.Json;
using LanePets.Services;
using LanePets.Tests.Infra;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace LanePets.Tests.Autenticacao;

/// <summary>
/// Seguranca (30/10): verificacao em duas etapas do painel (TOTP + codigos de recuperacao).
/// Nunca usa o admin@gmail.com: cada teste cria o proprio administrador. O mesmo codigo nao vale duas vezes
/// (ultimo passo usado), entao o teste que precisa de outro codigo no mesmo intervalo de 30 s "envelhece" o
/// MfaUltimoPasso pelo banco (§6.35: passagem do tempo = mexer na data do registro).
/// </summary>
[Collection(ColecaoApi.Nome)]
public class MfaTests(LanePetsApp app)
{
    private const string Senha = "Senha123";

    // ------------------------------------------------------------------ apoio

    private sealed record Admin(string Id, string Email, string Token);

    /// <summary>Cria um administrador comum pelo Geral e entra com ele.</summary>
    private static async Task<Admin> NovoAdmin(Api api, string tokenGeral, string perfil = "Admin", bool geral = false)
    {
        var email = Api.NovoEmail("mfa");
        var criado = await api.Post("/api/admin/usuarios", new { token = tokenGeral, nome = "Admin MFA", email, senha = Senha, confirmarSenha = Senha, perfil, adminGeral = geral });
        Assert.True(criado.Codigo == 200, criado.ToString());
        var login = await api.Post("/api/login", new { email, senha = Senha });
        Assert.True(login.Codigo == 200, login.ToString());
        return new Admin(criado.Texto("id"), email, login.Data.TryGetProperty("token", out var t) ? t.GetString() ?? "" : "");
    }

    private static string CodigoAgora(string segredo, int deslocamento = 0)
        => Totp.Codigo(Totp.DeBase32(segredo), Totp.Passo(DateTimeOffset.UtcNow) + deslocamento);

    /// <summary>Codigo que NUNCA esta na janela (+/- 1 passo): sempre errado.</summary>
    private static string CodigoErrado(string segredo) => CodigoAgora(segredo, 7);

    /// <summary>Liga a verificacao em duas etapas da conta e devolve o segredo e os codigos de recuperacao.</summary>
    private async Task<(string Segredo, string[] Codigos)> Ativar(Api api, Admin a)
    {
        var inicio = await api.Post("/api/admin/mfa/iniciar", new { token = a.Token, senha = Senha });
        Assert.True(inicio.Codigo == 200, inicio.ToString());
        var segredo = inicio.Texto("segredo");
        var ativo = await api.Post("/api/admin/mfa/ativar", new { token = a.Token, codigo = CodigoAgora(segredo) });
        Assert.True(ativo.Codigo == 200, ativo.ToString());
        await EnvelhecerUltimoPasso(a.Id);
        return (segredo, ativo.Data.GetProperty("codigos").EnumerateArray().Select(c => c.GetString()!).ToArray());
    }

    /// <summary>"Faz o tempo passar": o ultimo codigo usado deixa de bloquear o codigo do intervalo atual.</summary>
    private Task EnvelhecerUltimoPasso(string id) => app.NoBanco(async db =>
    {
        var u = await db.UsuariosAdministradores.FirstAsync(x => x.Id == id);
        u.MfaUltimoPasso = 0;
        return await db.SaveChangesAsync();
    });

    private static async Task<Resposta> Entrar(Api api, string email, string codigo)
    {
        var passo1 = await api.Post("/api/login", new { email, senha = Senha });
        Assert.True(passo1.Codigo == 200, passo1.ToString());
        Assert.True(passo1.Data.GetProperty("mfa").GetBoolean());
        return await api.Post("/api/login/mfa", new { desafio = passo1.Texto("desafio"), codigo });
    }

    private async Task<List<LanePets.Models.EventoLog>> Alertas(DateTime desde, string acao)
    {
        // O alerta e gravado em segundo plano (nunca segura a requisicao): espera um pouco.
        for (var i = 0; i < 40; i++)
        {
            var achados = await app.NoBanco(db => db.EventosLog.AsNoTracking()
                .Where(e => e.Categoria == AlertasSeguranca.Categoria && e.Acao == acao && e.DataHora >= desde).ToListAsync());
            if (achados.Count > 0) return achados;
            await Task.Delay(100);
        }
        return [];
    }

    // ------------------------------------------------------------------ calculo (RFC 6238)

    [Fact]
    public void Totp_confere_os_vetores_da_RFC_6238_e_nao_aceita_o_mesmo_codigo_duas_vezes()
    {
        var segredo = Encoding.ASCII.GetBytes("12345678901234567890");
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.ParaBase32(segredo));
        Assert.Equal(segredo, Totp.DeBase32("GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ"));

        // Vetores da RFC 6238 (SHA-1), com os 6 ultimos digitos.
        Assert.Equal("287082", Totp.Codigo(segredo, 59 / 30));
        Assert.Equal("081804", Totp.Codigo(segredo, 1111111109 / 30));
        Assert.Equal("005924", Totp.Codigo(segredo, 1234567890 / 30));
        Assert.Equal("279037", Totp.Codigo(segredo, 2000000000 / 30));

        var agora = DateTimeOffset.FromUnixTimeSeconds(1234567890);
        var passo = Totp.Passo(agora);
        Assert.Equal(passo, Totp.Conferir(segredo, "005924", agora));
        Assert.Equal(passo, Totp.Conferir(segredo, "005 924", agora));                    // espaco nao atrapalha
        Assert.Null(Totp.Conferir(segredo, "005924", agora, ultimoPasso: passo));         // ja usado
        Assert.Equal(passo - 1, Totp.Conferir(segredo, Totp.Codigo(segredo, passo - 1), agora));   // celular atrasado 30 s
        Assert.Null(Totp.Conferir(segredo, Totp.Codigo(segredo, passo - 2), agora));       // fora da janela
        Assert.Null(Totp.Conferir(segredo, "12345", agora));

        var uri = Totp.Uri("ana@lanepets.com", "GEZDGNBV");
        Assert.StartsWith("otpauth://totp/LanePets%3Aana%40lanepets.com?secret=GEZDGNBV&issuer=LanePets", uri);
    }

    // ------------------------------------------------------------------ ativar e entrar

    [Fact]
    public async Task Admin_ativa_2_etapas_e_o_login_passa_a_pedir_o_codigo()
    {
        var api = app.Api();
        var geral = await api.LoginAdmin();
        var a = await NovoAdmin(api, geral);

        var situacao = await api.Get($"/api/admin/mfa?token={a.Token}");
        Assert.True(situacao.Codigo == 200, situacao.ToString());
        Assert.False(situacao.Data.GetProperty("ativo").GetBoolean());

        Assert.Equal(400, (await api.Post("/api/admin/mfa/iniciar", new { token = a.Token, senha = "Errada123" })).Codigo);
        var inicio = await api.Post("/api/admin/mfa/iniciar", new { token = a.Token, senha = Senha });
        Assert.True(inicio.Codigo == 200, inicio.ToString());
        var segredo = inicio.Texto("segredo");
        Assert.StartsWith("otpauth://totp/LanePets", inicio.Texto("uri"));

        Assert.Equal(400, (await api.Post("/api/admin/mfa/ativar", new { token = a.Token, codigo = CodigoErrado(segredo) })).Codigo);
        var ativo = await api.Post("/api/admin/mfa/ativar", new { token = a.Token, codigo = CodigoAgora(segredo) });
        Assert.True(ativo.Codigo == 200, ativo.ToString());
        var codigos = ativo.Data.GetProperty("codigos").EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(10, codigos.Distinct().Count());
        Assert.All(codigos, c => Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}$", c));

        // No banco: segredo protegido (nunca o Base32) e codigos so como hash.
        var gravado = await app.NoBanco(db => db.UsuariosAdministradores.AsNoTracking().FirstAsync(u => u.Id == a.Id));
        Assert.NotNull(gravado.MfaAtivadoEm);
        Assert.DoesNotContain(segredo.Replace(" ", ""), gravado.MfaSegredo);
        Assert.Empty(gravado.MfaSegredoPendente);
        Assert.All(codigos, c => Assert.DoesNotContain(c, gravado.MfaCodigosRecuperacao));
        Assert.All(codigos, c => Assert.DoesNotContain(c.Replace("-", ""), gravado.MfaCodigosRecuperacao));

        // A sessao que ativou continua; o login agora tem dois passos e o primeiro nao entrega token.
        Assert.Equal(200, (await api.Get($"/api/admin/me?token={a.Token}")).Codigo);
        var passo1 = await api.Post("/api/login", new { email = a.Email, senha = Senha });
        Assert.True(passo1.Codigo == 200, passo1.ToString());
        Assert.True(passo1.Data.GetProperty("mfa").GetBoolean());
        Assert.False(passo1.Data.TryGetProperty("token", out _));

        var desafio = passo1.Texto("desafio");
        Assert.Equal(400, (await api.Post("/api/login/mfa", new { desafio, codigo = CodigoErrado(segredo) })).Codigo);
        Assert.Equal(401, (await api.Post("/api/login/mfa", new { desafio = "inventado", codigo = CodigoAgora(segredo) })).Codigo);
        await EnvelhecerUltimoPasso(a.Id);
        var codigoAgora = CodigoAgora(segredo);
        var entrou = await api.Post("/api/login/mfa", new { desafio, codigo = codigoAgora });
        Assert.True(entrou.Codigo == 200, entrou.ToString());
        Assert.Equal(200, (await api.Get($"/api/admin/me?token={entrou.Texto("token")}")).Codigo);

        // O desafio e de uso unico, e o mesmo codigo nao entra duas vezes.
        Assert.Equal(401, (await api.Post("/api/login/mfa", new { desafio, codigo = codigoAgora })).Codigo);
        Assert.Equal(400, (await Entrar(api, a.Email, codigoAgora)).Codigo);
    }

    [Fact]
    public async Task Codigo_de_recuperacao_entra_uma_vez_e_vira_alerta()
    {
        var inicio = DateTime.UtcNow.AddSeconds(-1);
        var api = app.Api();
        var a = await NovoAdmin(api, await api.LoginAdmin());
        var (_, codigos) = await Ativar(api, a);

        var entrou = await Entrar(api, a.Email, codigos[3].ToLowerInvariant().Replace("-", " "));   // minusculo e sem hifen tambem vale
        Assert.True(entrou.Codigo == 200, entrou.ToString());
        Assert.Equal(9, entrou.Data.GetProperty("codigosRecuperacaoRestantes").GetInt32());
        Assert.Equal(400, (await Entrar(api, a.Email, codigos[3])).Codigo);   // gasto
        Assert.Equal(9, (await api.Get($"/api/admin/mfa?token={entrou.Texto("token")}")).Data.GetProperty("codigosRestantes").GetInt32());

        var alertas = await Alertas(inicio, "Código de recuperação usado para entrar no painel");
        Assert.Contains(alertas, e => e.Detalhes.Contains(a.Email));
        Assert.All(alertas, e => Assert.DoesNotContain(codigos[3], e.Detalhes));
    }

    [Fact]
    public async Task Desafio_morre_depois_de_5_codigos_errados()
    {
        var api = app.Api();
        var a = await NovoAdmin(api, await api.LoginAdmin());
        var (segredo, _) = await Ativar(api, a);

        var passo1 = await api.Post("/api/login", new { email = a.Email, senha = Senha });
        var desafio = passo1.Texto("desafio");
        for (var i = 1; i < DesafiosMfa.MaxTentativas; i++)
            Assert.Equal(400, (await api.Post("/api/login/mfa", new { desafio, codigo = CodigoErrado(segredo) })).Codigo);
        Assert.Equal(401, (await api.Post("/api/login/mfa", new { desafio, codigo = CodigoErrado(segredo) })).Codigo);   // a 5a mata
        Assert.Equal(401, (await api.Post("/api/login/mfa", new { desafio, codigo = CodigoAgora(segredo) })).Codigo);   // nem com o certo
    }

    // ------------------------------------------------------------------ desligar, novos codigos, trocar de celular

    [Fact]
    public async Task Desligar_e_gerar_codigos_exigem_senha_e_codigo()
    {
        var api = app.Api();
        var a = await NovoAdmin(api, await api.LoginAdmin());
        var (segredo, antigos) = await Ativar(api, a);

        Assert.Equal(400, (await api.Post("/api/admin/mfa/codigos", new { token = a.Token, senha = Senha, codigo = CodigoErrado(segredo) })).Codigo);
        var novos = await api.Post("/api/admin/mfa/codigos", new { token = a.Token, senha = Senha, codigo = CodigoAgora(segredo) });
        Assert.True(novos.Codigo == 200, novos.ToString());
        Assert.Empty(novos.Data.GetProperty("codigos").EnumerateArray().Select(c => c.GetString()).Intersect(antigos));
        Assert.Equal(400, (await Entrar(api, a.Email, antigos[0])).Codigo);   // os antigos morreram

        await EnvelhecerUltimoPasso(a.Id);
        Assert.Equal(400, (await api.Post("/api/admin/mfa/desativar", new { token = a.Token, senha = "Errada123", codigo = CodigoAgora(segredo) })).Codigo);
        var desligou = await api.Post("/api/admin/mfa/desativar", new { token = a.Token, senha = Senha, codigo = CodigoAgora(segredo) });
        Assert.True(desligou.Codigo == 200, desligou.ToString());

        var login = await api.Post("/api/login", new { email = a.Email, senha = Senha });
        Assert.True(login.Codigo == 200, login.ToString());
        Assert.False(string.IsNullOrEmpty(login.Texto("token")));   // voltou a ser um passo so
    }

    [Fact]
    public async Task Trocar_de_celular_pede_o_codigo_do_atual_e_o_antigo_para_de_valer()
    {
        var api = app.Api();
        var a = await NovoAdmin(api, await api.LoginAdmin());
        var (antigo, _) = await Ativar(api, a);

        Assert.Equal(400, (await api.Post("/api/admin/mfa/iniciar", new { token = a.Token, senha = Senha })).Codigo);   // sem codigo
        var troca = await api.Post("/api/admin/mfa/iniciar", new { token = a.Token, senha = Senha, codigo = CodigoAgora(antigo) });
        Assert.True(troca.Codigo == 200, troca.ToString());
        var novo = troca.Texto("segredo");
        // Antes de confirmar o novo, o antigo continua valendo no login (nada muda ate ativar).
        Assert.True((await api.Get($"/api/admin/mfa?token={a.Token}")).Data.GetProperty("ativo").GetBoolean());

        Assert.Equal(200, (await api.Post("/api/admin/mfa/ativar", new { token = a.Token, codigo = CodigoAgora(novo) })).Codigo);
        await EnvelhecerUltimoPasso(a.Id);
        Assert.Equal(400, (await Entrar(api, a.Email, CodigoAgora(antigo))).Codigo);
        await EnvelhecerUltimoPasso(a.Id);
        Assert.Equal(200, (await Entrar(api, a.Email, CodigoAgora(novo))).Codigo);
    }

    // ------------------------------------------------------------------ Administrador Geral

    [Fact]
    public async Task Geral_redefine_a_2_etapas_de_outro_admin_e_as_sessoes_dele_caem()
    {
        var api = app.Api();
        var geral = await api.LoginAdmin();
        var a = await NovoAdmin(api, geral);
        await Ativar(api, a);

        // Admin comum nao redefine de ninguem; o Geral nao usa esta rota na propria conta.
        var outro = await NovoAdmin(api, geral);
        Assert.Equal(403, (await api.Post($"/api/admin/usuarios/{a.Id}/mfa/redefinir", new { token = outro.Token })).Codigo);
        var meuId = (await api.Get($"/api/admin/me?token={geral}")).Texto("usuario", "id");
        Assert.Equal(403, (await api.Post($"/api/admin/usuarios/{meuId}/mfa/redefinir", new { token = geral })).Codigo);

        var lista = await api.Get($"/api/admin/usuarios?token={geral}");
        var linha = lista.Data.GetProperty("usuarios").EnumerateArray().First(u => u.GetProperty("id").GetString() == a.Id);
        Assert.True(linha.GetProperty("mfaAtivo").GetBoolean());
        Assert.True(linha.GetProperty("sessoesAbertas").GetInt32() >= 1);

        var r = await api.Post($"/api/admin/usuarios/{a.Id}/mfa/redefinir", new { token = geral });
        Assert.True(r.Codigo == 200, r.ToString());
        Assert.Equal(401, (await api.Get($"/api/admin/me?token={a.Token}")).Codigo);   // sessao antiga caiu
        var login = await api.Post("/api/login", new { email = a.Email, senha = Senha });
        Assert.False(string.IsNullOrEmpty(login.Texto("token")));                    // entra so com a senha e configura de novo
    }

    [Fact]
    public async Task Geral_encerra_as_sessoes_de_um_admin()
    {
        var api = app.Api();
        var geral = await api.LoginAdmin();
        var a = await NovoAdmin(api, geral);
        var segunda = (await api.Post("/api/login", new { email = a.Email, senha = Senha })).Texto("token");

        Assert.Equal(403, (await api.Post($"/api/admin/usuarios/{a.Id}/sessoes/encerrar", new { token = a.Token })).Codigo);
        var r = await api.Post($"/api/admin/usuarios/{a.Id}/sessoes/encerrar", new { token = geral });
        Assert.True(r.Codigo == 200, r.ToString());
        Assert.Equal(2, r.Data.GetProperty("encerradas").GetInt32());
        Assert.Equal(401, (await api.Get($"/api/admin/me?token={a.Token}")).Codigo);
        Assert.Equal(401, (await api.Get($"/api/admin/me?token={segunda}")).Codigo);
        Assert.Equal(200, (await api.Get($"/api/admin/me?token={geral}")).Codigo);
    }

    // ------------------------------------------------------------------ obrigatoria (producao)

    private static readonly object Trava = new();
    private static WebApplicationFactory<Program>? obrigatoria;

    /// <summary>Aplicacao derivada (mesmo banco) com a 2 etapas obrigatoria para o Administrador Geral, como em producao.</summary>
    private WebApplicationFactory<Program> Obrigatoria()
    {
        lock (Trava)
            return obrigatoria ??= app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LanePets:Seguranca:MfaObrigatorio"] = "AdminGeral"
            })));
    }

    [Fact]
    public async Task Geral_sem_2_etapas_em_producao_so_abre_minha_seguranca_ate_configurar()
    {
        var base_ = app.Api();
        var tokenGeral = await base_.LoginAdmin();
        var email = Api.NovoEmail("geral-mfa");
        var criado = await base_.Post("/api/admin/usuarios", new { token = tokenGeral, nome = "Geral MFA", email, senha = Senha, confirmarSenha = Senha, adminGeral = true });
        Assert.True(criado.Codigo == 200, criado.ToString());
        var id = criado.Texto("id");
        try
        {
            var http = Obrigatoria().CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var api = new Api(http);
            var login = await api.Post("/api/login", new { email, senha = Senha });
            Assert.True(login.Codigo == 200, login.ToString());
            Assert.True(login.Data.GetProperty("mfaPendente").GetBoolean());
            var token = login.Texto("token");

            var bloqueado = await api.Get($"/api/admin/usuarios?token={token}");
            Assert.Equal(403, bloqueado.Codigo);
            Assert.Equal(CodigoErro.MfaPendente, bloqueado.CodigoErro);
            Assert.Equal(403, (await api.Get($"/api/admin/notificacoes?token={token}")).Codigo);
            var eu = await api.Get($"/api/admin/me?token={token}");
            Assert.True(eu.Data.GetProperty("mfaPendente").GetBoolean());
            var situacao = await api.Get($"/api/admin/mfa?token={token}");
            Assert.True(situacao.Data.GetProperty("obrigatorio").GetBoolean());

            // A pagina do painel manda para "Minha seguranca"; "Minha seguranca" abre (cookie da sessao).
            var pagina = await http.GetAsync("/usuarios-admin.html");
            Assert.Equal(302, (int)pagina.StatusCode);
            Assert.StartsWith("/seguranca-conta.html", pagina.Headers.Location?.ToString());
            Assert.Equal(200, (int)(await http.GetAsync("/seguranca-conta.html")).StatusCode);

            var inicio = await api.Post("/api/admin/mfa/iniciar", new { token, senha = Senha });
            var segredo = inicio.Texto("segredo");
            Assert.Equal(200, (await api.Post("/api/admin/mfa/ativar", new { token, codigo = CodigoAgora(segredo) })).Codigo);
            Assert.Equal(200, (await api.Get($"/api/admin/usuarios?token={token}")).Codigo);   // liberado

            // Obrigatoria nao desliga.
            await EnvelhecerUltimoPasso(id);
            var desligar = await api.Post("/api/admin/mfa/desativar", new { token, senha = Senha, codigo = CodigoAgora(segredo) });
            Assert.Equal(400, desligar.Codigo);
            Assert.Contains("obrigatória", desligar.Erro);
        }
        finally
        {
            // Volta o banco como estava: um Geral a mais mudaria a conta dos outros testes.
            Assert.Equal(200, (await base_.Enviar(HttpMethod.Delete, $"/api/admin/usuarios/{id}?token={tokenGeral}", null)).Codigo);
        }
    }

    [Fact]
    public async Task Dono_do_servidor_desliga_a_2_etapas_de_uma_conta_pela_configuracao()
    {
        var api = app.Api();
        var a = await NovoAdmin(api, await api.LoginAdmin());
        await Ativar(api, a);

        // Sem "using": a LanePetsApp descarta as aplicacoes derivadas no fim da rodada (o banco e o mesmo).
        var socorro = app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LanePets:Seguranca:RedefinirMfa"] = a.Email.ToUpperInvariant()
        })));
        var login = await new Api(socorro.CreateClient()).Post("/api/login", new { email = a.Email, senha = Senha });   // a subida ja desligou
        Assert.True(login.Codigo == 200, login.ToString());
        Assert.False(string.IsNullOrEmpty(login.Texto("token")));
        Assert.Null((await app.NoBanco(db => db.UsuariosAdministradores.AsNoTracking().FirstAsync(u => u.Id == a.Id))).MfaAtivadoEm);
    }

    [Fact]
    public async Task Sino_do_Geral_lembra_de_ligar_a_2_etapas()
    {
        var api = app.Api();
        var geral = await api.LoginAdmin();   // admin@gmail.com nunca liga 2 etapas nos testes
        var sino = await api.Get($"/api/admin/notificacoes?token={geral}");
        Assert.Contains(sino.Data.GetProperty("itens").EnumerateArray(), i => i.GetProperty("chave").GetString() == "mfa"
            && i.GetProperty("link").GetString() == "seguranca-conta.html");
    }
}
