using System.Security.Cryptography;
using System.Text;
using LanePets.Data;
using LanePets.Models;
using Microsoft.EntityFrameworkCore;

namespace LanePets.Services;

/// <summary>
/// CONFIRMACAO DE E-MAIL DO CLIENTE (Seguranca, 30/10).
///
///     cadastro (ou troca de e-mail)  ->  conta "e-mail pendente"  ->  codigo de 6 digitos por e-mail
///                                                                         |
///     Minha Conta: digita o codigo  ->  e-mail confirmado  <---------------+
///
/// Por que: sem confirmar, qualquer pessoa cadastraria o e-mail de outra — e o "Esqueci minha senha", os avisos e
/// os comprovantes iriam para quem nao pediu. Com o e-mail pendente o cliente entra, ve o site e cadastra pets,
/// mas NAO agenda, NAO pede na loja e NAO contrata seguro (mesmo lugar da regra do telefone).
///
/// Regras (as mesmas da recuperacao de senha, §6.42): codigo so como hash SHA-256 (Id + codigo), validade de
/// <see cref="HorasValidade"/> h, <see cref="MaxTentativas"/> tentativas, uso unico, ate <see cref="MaxPedidosPorHora"/>
/// codigos por hora; pedir outro invalida os abertos.
///
/// LIGADA quando LanePets:Seguranca:ConfirmarEmail = true, ou — sem a chave — quando ha SMTP configurado (sem SMTP o
/// codigo iria para um .txt que o cliente nunca le, e ninguem conseguiria agendar). Desligada, nada muda: nenhuma
/// conta nasce pendente e nenhuma pendencia antiga trava o cliente.
///
/// Conta que ja existia nasce confirmada (coluna nova = false). Conta do Google nasce confirmada (o Google ja
/// conferiu o e-mail). Redefinir a senha pelo codigo do e-mail tambem prova o e-mail e confirma.
/// Classe static (§6.34): regra pura sobre o DbContext; envio e eventos ficam no controller.
/// </summary>
public static class ConfirmacaoEmailService
{
    public const int HorasValidade = 24;
    public const int MaxTentativas = 5;
    public const int MaxPedidosPorHora = 3;
    public const string CodigoInvalido = "Código inválido ou expirado. Confira o código ou peça um novo.";

    public static bool Ligada(IConfiguration config) => (config["LanePets:Seguranca:ConfirmarEmail"] ?? "").Trim().ToLowerInvariant() switch
    {
        "true" => true,
        "false" => false,
        _ => !string.IsNullOrWhiteSpace(config["LanePets:Email:SmtpHost"])
    };

    /// <summary>true quando a confirmacao esta ligada e esta conta ainda deve o codigo.</summary>
    public static bool Pendente(UsuarioCliente? u, IConfiguration config) => u is { EmailPendente: true } && Ligada(config);

    /// <summary>Barra agendar / pedir / contratar enquanto o e-mail nao for confirmado.</summary>
    public static void Exigir(UsuarioCliente? u, IConfiguration config, string paraQue)
    {
        if (Pendente(u, config))
            throw new Exception($"Confirme o seu e-mail para {paraQue}: digite em Minha Conta o código que enviamos para {u!.Email} (ou peça outro).");
    }

    private static string Hash(string id, string codigo)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + ":" + codigo.Trim())));

    /// <summary>
    /// Marca a conta como pendente e gera um codigo novo para o e-mail atual dela (invalidando os abertos).
    /// Devolve o codigo (para o e-mail) ou null se estourou o limite de pedidos por hora. Grava.
    /// </summary>
    public static async Task<string?> GerarAsync(LanePetsDbContext db, UsuarioCliente usuario, DateTime agora)
    {
        var daConta = await db.ConfirmacoesEmail.Where(c => c.UsuarioClienteId == usuario.Id).ToListAsync();
        usuario.EmailPendente = true;
        if (daConta.Count(c => c.CriadoEm > agora.AddHours(-1)) >= MaxPedidosPorHora)
        {
            await db.SaveChangesAsync();
            return null;
        }
        foreach (var aberto in daConta.Where(c => c.UsadoEm is null && c.ExpiraEm > agora)) aberto.ExpiraEm = agora;

        var codigo = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var id = "CEM-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        db.ConfirmacoesEmail.Add(new ConfirmacaoEmail
        {
            Id = id, UsuarioClienteId = usuario.Id, Email = usuario.Email, CodigoHash = Hash(id, codigo),
            CriadoEm = agora, ExpiraEm = agora.AddHours(HorasValidade)
        });
        await db.SaveChangesAsync();
        return codigo;
    }

    /// <summary>
    /// Confere o codigo. Errado: conta tentativa (a ultima mata o codigo), chama <paramref name="aoRecusar"/> com o
    /// motivo e lanca <see cref="CodigoInvalido"/>. Certo: e-mail confirmado. Grava.
    /// </summary>
    public static async Task ConfirmarAsync(LanePetsDbContext db, UsuarioCliente usuario, string? codigo, DateTime agora, Func<string, Task> aoRecusar)
    {
        if (!usuario.EmailPendente) return;   // ja confirmado: nada a fazer (clique duplo, aba antiga)
        var digitos = new string((codigo ?? "").Where(char.IsDigit).ToArray());
        if (digitos.Length != 6) throw new Validacao.ValidacaoException("Informe o código de 6 dígitos enviado por e-mail.");

        var rec = (await db.ConfirmacoesEmail.Where(c => c.UsuarioClienteId == usuario.Id && c.UsadoEm == null).ToListAsync())
            .Where(c => c.ExpiraEm > agora && c.Tentativas < MaxTentativas && c.Email == usuario.Email)
            .OrderByDescending(c => c.CriadoEm).FirstOrDefault();

        string? motivo = null;
        if (rec is null) motivo = "Nenhum código válido em aberto.";
        else if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(rec.Id, digitos)), Encoding.ASCII.GetBytes(rec.CodigoHash)))
        {
            rec.Tentativas++;
            if (rec.Tentativas >= MaxTentativas) rec.ExpiraEm = agora;
            await db.SaveChangesAsync();
            motivo = $"Código incorreto (tentativa {rec.Tentativas} de {MaxTentativas}).";
        }
        if (motivo is not null)
        {
            await aoRecusar(motivo);
            throw new Exception(CodigoInvalido);
        }

        rec!.UsadoEm = agora;
        Confirmar(usuario, agora);
        await db.SaveChangesAsync();
    }

    /// <summary>Marca o e-mail como confirmado (codigo certo, Google ou redefinicao de senha pelo e-mail). Nao grava.</summary>
    public static void Confirmar(UsuarioCliente usuario, DateTime agora)
    {
        usuario.EmailPendente = false;
        usuario.EmailConfirmadoEm = agora;
    }

    public static string TextoEmail(string nome, string codigo) =>
        $"""
        Olá, {(string.IsNullOrWhiteSpace(nome) ? "tutor(a)" : nome.Split(' ')[0])}!

        Para confirmar o e-mail da sua conta LanePets, use o código:

        {codigo}

        Digite-o em Minha Conta. Ele vale por {HorasValidade} horas e só pode ser usado uma vez.
        Enquanto o e-mail não for confirmado, agendamentos, pedidos da loja e o Seguro Pet ficam bloqueados.

        Se você não criou uma conta na LanePets, ignore este e-mail.

        Equipe LanePets
        """;

    public static string TextoEmailTrocado(string nome, string novo) =>
        $"""
        Olá, {(string.IsNullOrWhiteSpace(nome) ? "tutor(a)" : nome.Split(' ')[0])}!

        O e-mail de acesso da sua conta LanePets acabou de ser trocado para {novo}.
        A partir de agora o login e os avisos usam o endereço novo.

        Se não foi você, fale com a LanePets o quanto antes.

        Equipe LanePets
        """;
}
