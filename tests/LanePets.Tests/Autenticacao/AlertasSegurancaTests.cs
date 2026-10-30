using LanePets.Services;
using LanePets.Tests.Infra;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LanePets.Tests.Autenticacao;

/// <summary>
/// Seguranca (30/10): alertas de seguranca. O que merece a atencao do Administrador Geral vira um evento categoria
/// "alerta" (sino do Geral por 24 h + Log) e um e-mail para cada Geral ativo, sem repetir a mesma chave em seguida.
/// O alerta e gravado em segundo plano (nunca segura a requisicao), entao o teste espera um pouco por ele.
/// </summary>
[Collection(ColecaoApi.Nome)]
public class AlertasSegurancaTests(LanePetsApp app)
{
    private static readonly object Trava = new();
    private static WebApplicationFactory<Program>? sensivel;

    /// <summary>Aplicacao derivada (mesmo banco) com limites baixos: 3 falhas por endereco = alerta; 2 senhas erradas travam a conta.</summary>
    private WebApplicationFactory<Program> Sensivel()
    {
        lock (Trava)
            return sensivel ??= app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LanePets:Seguranca:AlertaFalhasPorIp"] = "3",
                ["LanePets:Seguranca:TentativasPorConta"] = "2"
            })));
    }

    private async Task<List<LanePets.Models.EventoLog>> Alertas(DateTime desde, string acao)
    {
        for (var i = 0; i < 50; i++)
        {
            var achados = await app.NoBanco(db => db.EventosLog.AsNoTracking()
                .Where(e => e.Categoria == AlertasSeguranca.Categoria && e.Acao == acao && e.DataHora >= desde).ToListAsync());
            if (achados.Count > 0) return achados;
            await Task.Delay(100);
        }
        return [];
    }

    [Fact]
    public async Task Acesso_negado_repetido_vira_alerta_com_email_para_o_Geral_e_aparece_no_sino()
    {
        var inicio = DateTime.UtcNow.AddSeconds(-1);
        var painel = app.Api();
        var geral = await painel.LoginAdmin();
        var curioso = await painel.AdminCom(geral, Permissao.So("produtos"));
        var email = (await painel.Get($"/api/admin/me?token={curioso}")).Texto("usuario", "email");

        for (var i = 0; i < 10; i++)
            Assert.Equal(403, (await painel.Get($"/api/admin/clientes?token={curioso}")).Codigo);

        var alertas = await Alertas(inicio, "Muitas tentativas de abrir áreas sem permissão");
        Assert.Single(alertas, a => a.Detalhes.Contains(email));
        Assert.Equal("erro", alertas.First(a => a.Detalhes.Contains(email)).Nivel);

        // O "Acesso negado" agora diz de quem foi.
        var negados = await app.NoBanco(db => db.EventosLog.AsNoTracking().Where(e => e.Acao == "Acesso negado" && e.Autor == email).CountAsync());
        Assert.True(negados >= 10, $"Só {negados} eventos de acesso negado com o autor.");

        // Mais 403 em seguida nao repete o alerta (mesma chave dentro do intervalo).
        for (var i = 0; i < 10; i++) await painel.Get($"/api/admin/clientes?token={curioso}");
        await Task.Delay(300);
        Assert.Single(await Alertas(inicio, "Muitas tentativas de abrir áreas sem permissão"), a => a.Detalhes.Contains(email));

        var emails = app.Services.GetRequiredService<EmailService>();
        for (var i = 0; i < 30 && !emails.Enviados.Any(m => m.Para == Api.AdminEmail && m.Corpo.Contains(email)); i++) await Task.Delay(100);
        Assert.Contains(emails.Enviados, m => m.Para == Api.AdminEmail && m.Assunto.Contains("alerta de segurança") && m.Corpo.Contains(email));

        var sino = await painel.Get($"/api/admin/notificacoes?token={geral}");
        Assert.Contains(sino.Data.GetProperty("itens").EnumerateArray(), i => i.GetProperty("chave").GetString() == "alertas");
        // Admin comum nao ve alerta de seguranca no sino.
        Assert.DoesNotContain((await painel.Get($"/api/admin/notificacoes?token={curioso}")).Data.GetProperty("itens").EnumerateArray(),
            i => i.GetProperty("chave").GetString() == "alertas");
    }

    [Fact]
    public async Task Muitas_senhas_erradas_do_mesmo_endereco_viram_alerta()
    {
        var inicio = DateTime.UtcNow.AddSeconds(-1);
        var api = new Api(Sensivel().CreateClient());
        for (var i = 0; i < 3; i++)
            Assert.Equal(400, (await api.Post("/api/cliente/login", new { email = Api.NovoEmail("chute"), senha = "Errada123" })).Codigo);

        var alertas = await Alertas(inicio, "Muitas senhas erradas vindas do mesmo endereço");
        Assert.NotEmpty(alertas);
        Assert.All(alertas, a => Assert.DoesNotContain("Errada123", a.Detalhes));
    }

    [Fact]
    public async Task Conta_do_painel_travada_por_senhas_erradas_vira_alerta()
    {
        var inicio = DateTime.UtcNow.AddSeconds(-1);
        var painel = app.Api();
        var geral = await painel.LoginAdmin();
        var email = Api.NovoEmail("travado");
        Assert.Equal(200, (await painel.Post("/api/admin/usuarios", new { token = geral, nome = "Admin Travado", email, senha = "Senha123", confirmarSenha = "Senha123" })).Codigo);

        var api = new Api(Sensivel().CreateClient());
        Assert.Equal(400, (await api.Post("/api/login", new { email, senha = "Errada123" })).Codigo);
        Assert.Equal(400, (await api.Post("/api/login", new { email, senha = "Errada456" })).Codigo);
        Assert.Equal(429, (await api.Post("/api/login", new { email, senha = "Senha123" })).Codigo);   // travou

        var alertas = await Alertas(inicio, "Conta do painel bloqueada por senhas erradas");
        Assert.Contains(alertas, a => a.Detalhes.Contains(email));
    }

    [Fact]
    public async Task Novo_Administrador_Geral_vira_alerta()
    {
        var inicio = DateTime.UtcNow.AddSeconds(-1);
        var painel = app.Api();
        var geral = await painel.LoginAdmin();
        var email = Api.NovoEmail("geral-novo");
        var criado = await painel.Post("/api/admin/usuarios", new { token = geral, nome = "Geral Novo", email, senha = "Senha123", confirmarSenha = "Senha123", adminGeral = true });
        Assert.True(criado.Codigo == 200, criado.ToString());
        try
        {
            var alertas = await Alertas(inicio, "Novo Administrador Geral criado");
            Assert.Contains(alertas, a => a.Detalhes.Contains(email) && a.Autor == Api.AdminEmail);
        }
        finally
        {
            Assert.Equal(200, (await painel.Enviar(HttpMethod.Delete, $"/api/admin/usuarios/{criado.Texto("id")}?token={geral}", null)).Codigo);
        }
    }
}
