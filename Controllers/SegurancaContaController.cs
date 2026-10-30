using LanePets.Data;
using LanePets.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace LanePets.Controllers;

/// <summary>
/// "Minha segurança" (Seguranca, 30/10): verificacao em duas etapas da PROPRIA conta do painel. Regra em MfaService.
///
///     GET  /api/admin/mfa             situacao (ativa? obrigatoria? quantos codigos de recuperacao restam?)
///     POST /api/admin/mfa/iniciar     senha atual (+ codigo, se ja estiver ativa = trocar de celular) -> QR code
///     POST /api/admin/mfa/ativar      primeiro codigo do aplicativo -> liga e devolve os 10 codigos de recuperacao
///     POST /api/admin/mfa/codigos     senha + codigo -> 10 codigos novos (os antigos deixam de valer)
///     POST /api/admin/mfa/desativar   senha + codigo -> desliga (recusado se o perfil e obrigado)
///
/// Qualquer administrador logado usa — inclusive na sessao "pendente" (perfil obrigado ainda sem 2 etapas), que so
/// abre esta area. Senha errada conta na mesma trava do login ("admin:email").
/// </summary>
[Route("api/admin/mfa")]
public class SegurancaContaController(LanePetsDbContext db, PermissaoService permissoes, SessionService sessions, MfaService mfa,
    TentativasLogin tentativas, EventosService eventos, EmailService email, AlertasSeguranca alertas) : ApiControllerBase
{
    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();

    [HttpGet]
    public async Task<IActionResult> Situacao([FromQuery] string token = "")
    {
        try
        {
            var ctx = await permissoes.ResolverAsync(token, aceitarMfaPendente: true);
            var u = ctx.Usuario;
            return OkApi(new
            {
                ativo = MfaService.Ativo(u),
                ativadoEm = u.MfaAtivadoEm is { } quando ? DateTime.SpecifyKind(quando, DateTimeKind.Utc).ToString("O") : null,
                obrigatorio = ctx.MfaObrigatorio,
                pendente = ctx.MfaPendente,
                codigosRestantes = MfaService.CodigosRestantes(u),
                email = u.Email,
                perfilRotulo = PerfilAdmin.Rotulo(u.Perfil)
            });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("iniciar")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> Iniciar([FromBody] MfaRequest req)
    {
        try
        {
            var (ctx, u) = await CarregarAsync(req.Token);
            await ConferirSenhaAsync(u, req.Senha);
            // Ja ativa = trocar de celular: precisa provar que tem o atual (ou um codigo de recuperacao).
            if (MfaService.Ativo(u)) await ConferirCodigoAsync(u, req.Codigo);

            var (segredo, uri) = mfa.Iniciar(u);
            await db.SaveChangesAsync();
            return OkApi(new { segredo, uri, conta = u.Email, emissor = Totp.Emissor });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("ativar")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> Ativar([FromBody] MfaRequest req)
    {
        try
        {
            var (ctx, u) = await CarregarAsync(req.Token);
            if (u.MfaSegredoPendente.Length == 0) throw new Exception("Comece pelo passo 1: confirme a senha para gerar o QR code.");
            var trocou = MfaService.Ativo(u);
            var conta = "admin:" + u.Email;
            tentativas.Conferir(conta, Ip());
            var codigos = mfa.Ativar(u, req.Codigo, DateTimeOffset.UtcNow);
            if (codigos is null)
            {
                await FalhouAsync(u, "Primeiro código de 2 etapas incorreto ao ativar");
                throw new Exception("Código não confere. Confira se o aplicativo mostra a conta LanePets certa e digite o código atual (ele muda a cada 30 segundos).");
            }
            await db.SaveChangesAsync();

            // A sessao pendente passa a valer inteira; as outras sessoes desta conta (abertas sem 2 etapas) saem.
            var token = permissoes.Token(req.Token);
            sessions.ConcluirMfa(token);
            var encerradas = sessions.EncerrarSessoesDoUsuario(u.Id, exceto: token);
            await eventos.RegistrarAsync(new("seguranca", trocou ? "Verificação em duas etapas trocada de aparelho" : "Verificação em duas etapas ativada", "info", "admin",
                u.Id, u.Email, u.Id, $"10 códigos de recuperação gerados.{(encerradas > 0 ? $" {encerradas} outra(s) sessão(ões) encerrada(s)." : "")}"), HttpContext);
            await email.EnviarAsync(u.Email, "LanePets · verificação em duas etapas " + (trocou ? "trocada de aparelho" : "ativada"),
                $"""
                Olá!

                A verificação em duas etapas do seu acesso ao painel LanePets foi {(trocou ? "trocada para um novo aparelho" : "ativada")}.
                A partir de agora, além da senha, o login pede o código do aplicativo autenticador.

                Guarde os códigos de recuperação em lugar seguro: eles entram se o celular for perdido.
                Se não foi você, avise o Administrador Geral imediatamente.

                Equipe LanePets
                """);
            return OkApi(new { ativo = true, codigos, message = "Verificação em duas etapas ativada." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("codigos")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> NovosCodigos([FromBody] MfaRequest req)
    {
        try
        {
            var (_, u) = await CarregarAsync(req.Token);
            if (!MfaService.Ativo(u)) throw new Exception("A verificação em duas etapas não está ativa nesta conta.");
            await ConferirSenhaAsync(u, req.Senha);
            await ConferirCodigoAsync(u, req.Codigo);
            var codigos = MfaService.NovosCodigos(u);
            await db.SaveChangesAsync();
            await eventos.RegistrarAsync(new("seguranca", "Novos códigos de recuperação gerados", "info", "admin", u.Id, u.Email, u.Id,
                "Os códigos anteriores deixaram de valer."), HttpContext);
            return OkApi(new { codigos, message = "Códigos novos gerados. Os anteriores deixaram de valer." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("desativar")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> Desativar([FromBody] MfaRequest req)
    {
        try
        {
            var (ctx, u) = await CarregarAsync(req.Token);
            if (!MfaService.Ativo(u)) throw new Exception("A verificação em duas etapas não está ativa nesta conta.");
            if (ctx.MfaObrigatorio)
                throw new Exception($"A verificação em duas etapas é obrigatória para {PerfilAdmin.Rotulo(u.Perfil)} e não pode ser desligada. Para trocar de celular, use \"Trocar de aparelho\".");
            await ConferirSenhaAsync(u, req.Senha);
            await ConferirCodigoAsync(u, req.Codigo);
            MfaService.Desligar(u);
            await db.SaveChangesAsync();
            await eventos.RegistrarAsync(new("seguranca", "Verificação em duas etapas desativada", "aviso", "admin", u.Id, u.Email, u.Id,
                "Desligada pela própria conta (senha e código conferidos)."), HttpContext);
            alertas.Disparar("Verificação em duas etapas desativada", $"{u.Email} desligou a verificação em duas etapas da própria conta.",
                "mfa-desativada-" + u.Id, u.Id, u.Email);
            await email.EnviarAsync(u.Email, "LanePets · verificação em duas etapas desativada",
                """
                Olá!

                A verificação em duas etapas do seu acesso ao painel LanePets foi desativada. O login volta a pedir só a senha.
                Se não foi você, troque a senha e avise o Administrador Geral imediatamente.

                Equipe LanePets
                """);
            return OkApi(new { ativo = false, message = "Verificação em duas etapas desativada." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    // ------------------------------------------------------------------ apoio

    /// <summary>Contexto da sessao (aceita a pendente) e a conta RASTREADA para gravar.</summary>
    private async Task<(ContextoAdmin, Models.UsuarioAdministrador)> CarregarAsync(string? token)
    {
        var ctx = await permissoes.ResolverAsync(token ?? "", aceitarMfaPendente: true);
        var u = await db.UsuariosAdministradores.FirstOrDefaultAsync(x => x.Id == ctx.Usuario.Id)
            ?? throw new UnauthorizedAccessException("Usuário administrativo não encontrado.");
        return (ctx, u);
    }

    private async Task ConferirSenhaAsync(Models.UsuarioAdministrador u, string? senha)
    {
        var conta = "admin:" + u.Email;
        tentativas.Conferir(conta, Ip());
        if (string.IsNullOrEmpty(senha)) throw new Exception("Confirme a sua senha do painel.");
        if (SessionService.VerifyPassword(senha, u.SenhaHash, u.SenhaSalt)) return;
        await FalhouAsync(u, "Senha incorreta em \"Minha segurança\"");
        throw new Exception("Senha incorreta.");
    }

    private async Task ConferirCodigoAsync(Models.UsuarioAdministrador u, string? codigo)
    {
        var conta = "admin:" + u.Email;
        tentativas.Conferir(conta, Ip());
        if (string.IsNullOrWhiteSpace(codigo)) throw new Exception("Digite o código atual do aplicativo autenticador (ou um código de recuperação).");
        var r = mfa.Verificar(u, codigo, DateTimeOffset.UtcNow);
        if (r == VerificacaoMfa.Invalido)
        {
            await FalhouAsync(u, "Código de 2 etapas incorreto em \"Minha segurança\"");
            throw new Exception("Código inválido. Confira o código no aplicativo e tente de novo.");
        }
        if (r == VerificacaoMfa.CodigoRecuperacao)
            await eventos.RegistrarAsync(new("seguranca", "Código de recuperação usado em \"Minha segurança\"", "aviso", "admin", u.Id, u.Email, u.Id,
                $"Restam {MfaService.CodigosRestantes(u)}."), HttpContext);
    }

    /// <summary>Senha/codigo errado aqui conta na trava do login; travou = evento + alerta, como no login.</summary>
    private async Task FalhouAsync(Models.UsuarioAdministrador u, string acao)
    {
        await eventos.RegistrarAsync(new("seguranca", acao, "aviso", "admin", u.Id, u.Email, u.Id), HttpContext);
        alertas.FalhaDeLogin(Ip());
        if (tentativas.Falhou("admin:" + u.Email, Ip()))
        {
            await eventos.RegistrarAsync(new("seguranca", "Acesso bloqueado por excesso de tentativas", "aviso", "admin", u.Id, u.Email,
                Detalhes: "Senhas/códigos errados demais seguidos; novas tentativas ficam bloqueadas por alguns minutos."), HttpContext);
            alertas.ContaDoPainelBloqueada(u.Email, Ip());
        }
    }

    public record MfaRequest(string? Token, string? Senha, string? Codigo);
}
