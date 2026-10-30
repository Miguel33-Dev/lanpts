using System.Text.RegularExpressions;
using LanePets.Services;
using LanePets.Tests.Infra;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LanePets.Tests.Autenticacao;

/// <summary>
/// Seguranca (30/10): confirmacao de e-mail do cliente. Ligada (aqui por LanePets:Seguranca:ConfirmarEmail=true,
/// numa aplicacao derivada com o mesmo banco), a conta nova so agenda, pede e contrata depois de digitar o codigo
/// que chegou por e-mail. Desligada (a aplicacao principal dos testes, sem SMTP), nada muda — os outros testes provam.
/// Tambem aqui: "sair dos outros aparelhos" da area do cliente.
/// </summary>
[Collection(ColecaoApi.Nome)]
public class ConfirmacaoEmailTests(LanePetsApp app)
{
    private static readonly object Trava = new();
    private static WebApplicationFactory<Program>? ligada;

    private WebApplicationFactory<Program> Ligada()
    {
        lock (Trava)
            return ligada ??= app.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LanePets:Seguranca:ConfirmarEmail"] = "true"
            })));
    }

    private Api ApiLigada() => new(Ligada().CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }));
    private EmailService EmailLigada => Ligada().Services.GetRequiredService<EmailService>();

    private string UltimoCodigo(string email)
    {
        var msg = EmailLigada.Enviados.Last(m => m.Para == email && m.Assunto.Contains("confirme o seu e-mail"));
        return Regex.Match(msg.Corpo, @"\b\d{6}\b").Value;
    }

    [Fact]
    public async Task Conta_nova_so_agenda_e_pede_depois_de_confirmar_o_email()
    {
        var api = ApiLigada();
        var (conta, petId) = await api.ClienteComPet("Tutor Confirma", "Bolt");
        var situacao = await api.Get("/api/cliente/conta");
        Assert.True(situacao.Data.GetProperty("emailPendente").GetBoolean());

        var (servicoId, _) = await api.Servico();
        var data = Cenarios.NovaData();
        var barrado = await api.Agendar(petId, servicoId, data, "10:00");
        Assert.Equal(400, barrado.Codigo);
        Assert.Contains("Confirme o seu e-mail", barrado.Erro);
        var pedido = await api.Post("/api/cliente/pedidos/lote", new { itens = new[] { new { produtoId = "x", quantidade = 1 } }, formaPagamento = "Pix", unidade = Cenarios.Franco });
        Assert.Contains("Confirme o seu e-mail", pedido.Erro);

        // Codigo so como hash no banco; errado nao confirma.
        var codigo = UltimoCodigo(conta.Email);
        Assert.Matches(@"^\d{6}$", codigo);
        var guardado = await app.NoBanco(db => db.ConfirmacoesEmail.AsNoTracking().Where(c => c.Email == conta.Email).ToListAsync());
        Assert.NotEmpty(guardado);
        Assert.All(guardado, c => Assert.DoesNotContain(codigo, c.CodigoHash));
        var errado = codigo == "000000" ? "111111" : "000000";
        Assert.Equal(400, (await api.Post("/api/cliente/conta/email/confirmar", new { codigo = errado })).Codigo);

        var ok = await api.Post("/api/cliente/conta/email/confirmar", new { codigo });
        Assert.True(ok.Codigo == 200, ok.ToString());
        Assert.False((await api.Get("/api/cliente/conta")).Data.GetProperty("emailPendente").GetBoolean());
        Assert.Equal(200, (await api.Agendar(petId, servicoId, data, "10:00")).Codigo);
        Assert.Equal(200, (await api.Post("/api/cliente/conta/email/confirmar", new { codigo = "123" })).Codigo);   // ja confirmado (aba antiga): nada quebra

        var eventos = await app.NoBanco(db => db.EventosLog.AsNoTracking().Where(e => e.Autor == conta.Email && e.Categoria == "seguranca").ToListAsync());
        Assert.Contains(eventos, e => e.Acao == "E-mail confirmado");
        Assert.All(eventos, e => Assert.DoesNotContain(codigo, e.Detalhes));
    }

    [Fact]
    public async Task Codigo_novo_invalida_o_anterior_e_ha_limite_por_hora()
    {
        var api = ApiLigada();
        var conta = await api.CadastrarCliente();
        var primeiro = UltimoCodigo(conta.Email);

        var reenvio = await api.Post("/api/cliente/conta/email/reenviar");
        Assert.True(reenvio.Codigo == 200, reenvio.ToString());
        var segundo = UltimoCodigo(conta.Email);
        if (primeiro != segundo)
            Assert.Equal(400, (await api.Post("/api/cliente/conta/email/confirmar", new { codigo = primeiro })).Codigo);

        Assert.Equal(200, (await api.Post("/api/cliente/conta/email/reenviar")).Codigo);    // 3o codigo na hora
        Assert.Equal(400, (await api.Post("/api/cliente/conta/email/reenviar")).Codigo);    // 4o: limite
        Assert.Equal(200, (await api.Post("/api/cliente/conta/email/confirmar", new { codigo = UltimoCodigo(conta.Email) })).Codigo);
    }

    [Fact]
    public async Task Trocar_o_email_pede_confirmacao_do_novo_avisa_o_antigo_e_derruba_os_outros_aparelhos()
    {
        var api = ApiLigada();
        var conta = await api.CadastrarCliente();
        Assert.Equal(200, (await api.Post("/api/cliente/conta/email/confirmar", new { codigo = UltimoCodigo(conta.Email) })).Codigo);

        var outroAparelho = ApiLigada();
        outroAparelho.TokenCliente = (await outroAparelho.Post("/api/cliente/login", new { email = conta.Email, senha = conta.Senha })).Texto("token");

        var novo = Api.NovoEmail("novo");
        var troca = await api.Put("/api/cliente/conta/email", new { novoEmail = novo, senhaAtual = conta.Senha });
        Assert.True(troca.Codigo == 200, troca.ToString());
        Assert.True(troca.Data.GetProperty("emailPendente").GetBoolean());
        Assert.Contains(EmailLigada.Enviados, m => m.Para == conta.Email && m.Assunto.Contains("foi trocado"));
        Assert.Equal(401, (await outroAparelho.Get("/api/cliente/conta")).Codigo);

        var codigoNovo = UltimoCodigo(novo);
        Assert.Equal(200, (await api.Post("/api/cliente/conta/email/confirmar", new { codigo = codigoNovo })).Codigo);
        Assert.False((await api.Get("/api/cliente/conta")).Data.GetProperty("emailPendente").GetBoolean());
    }

    [Fact]
    public async Task Redefinir_a_senha_pelo_codigo_do_email_tambem_confirma_o_email()
    {
        var api = ApiLigada();
        var conta = await api.CadastrarCliente();
        Assert.Equal(200, (await api.Post("/api/cliente/senha/esqueci", new { email = conta.Email })).Codigo);
        var msg = EmailLigada.Enviados.Last(m => m.Para == conta.Email && m.Assunto.Contains("redefinir sua senha"));
        var codigo = Regex.Match(msg.Corpo, @"\b\d{6}\b").Value;
        var r = await api.Post("/api/cliente/senha/redefinir", new { email = conta.Email, codigo, novaSenha = "Nova12345", confirmarSenha = "Nova12345" });
        Assert.True(r.Codigo == 200, r.ToString());
        var login = await api.Post("/api/cliente/login", new { email = conta.Email, senha = "Nova12345" });
        Assert.False(login.Data.GetProperty("emailPendente").GetBoolean());
    }

    [Fact]
    public async Task Desligada_nada_fica_pendente()
    {
        Assert.False(ConfirmacaoEmailService.Ligada(new ConfigurationBuilder().Build()));   // sem SMTP e sem chave
        Assert.True(ConfirmacaoEmailService.Ligada(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["LanePets:Email:SmtpHost"] = "smtp.gmail.com" }).Build()));   // com SMTP, liga sozinha

        var api = app.Api();
        var cadastro = await api.Post("/api/cliente/cadastro", new
        {
            nome = "Tutor Sem Confirmacao", email = Api.NovoEmail(), senha = "Senha123", telefone = "(11) 98765-4321",
            endereco = "Rua A, 1", pet = "Mel", tipo = "Cachorro", raca = "SRD"
        });
        Assert.False(cadastro.Data.GetProperty("emailPendente").GetBoolean());
    }

    [Fact]
    public async Task Cliente_sai_dos_outros_aparelhos_e_continua_neste()
    {
        var este = app.Api();
        var conta = await este.CadastrarCliente();
        var outro = app.Api();
        outro.TokenCliente = (await outro.Post("/api/cliente/login", new { email = conta.Email, senha = conta.Senha })).Texto("token");

        var r = await este.Post("/api/cliente/sessoes/encerrar");
        Assert.True(r.Codigo == 200, r.ToString());
        Assert.Equal(1, r.Data.GetProperty("encerradas").GetInt32());
        Assert.Equal(401, (await outro.Get("/api/cliente/conta")).Codigo);
        Assert.Equal(200, (await este.Get("/api/cliente/conta")).Codigo);
        Assert.Equal(401, (await app.Api().Post("/api/cliente/sessoes/encerrar")).Codigo);
    }
}
