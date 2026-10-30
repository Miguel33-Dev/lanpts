using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LanePets.Data;
using LanePets.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace LanePets.Services;

/// <summary>Como o segundo passo do login foi vencido.</summary>
public enum VerificacaoMfa { Invalido, Aplicativo, CodigoRecuperacao }

/// <summary>
/// Seguranca (30/10): o administrador esta logado, mas a verificacao em duas etapas e obrigatoria para o perfil
/// dele e ainda nao foi configurada. Vira 403 ERR-4031: o painel so deixa abrir "Minha segurança" ate configurar.
/// </summary>
public sealed class MfaPendenteException() : AcessoNegadoException(MfaService.MensagemPendente) { }

/// <summary>
/// VERIFICACAO EM DUAS ETAPAS DO PAINEL (Seguranca, 30/10).
///
///     e-mail + senha  ->  conta com 2 etapas?  -- nao -->  sessao (como sempre)
///                               | sim
///                         desafio (5 min, 5 tentativas)  ->  codigo do aplicativo OU codigo de recuperacao  ->  sessao
///
/// Regras:
/// - Segredo TOTP (<see cref="Totp"/>) guardado PROTEGIDO pelo Data Protection do ASP.NET Core (chaves na pasta do
///   banco, LanePets/chaves): quem copiar so o lanepets.db nao gera codigo.
/// - 10 codigos de recuperacao (XXXX-XXXX), mostrados UMA vez; no banco so o hash SHA-256 (Id + codigo); cada um
///   serve uma vez.
/// - Obrigatoria para os perfis de LanePets:Seguranca:MfaObrigatorio (lista, ex.: "AdminGeral,Admin"; "nenhum"
///   desliga). Sem a chave: Administrador Geral em producao; ninguem no modo demonstracao/desenvolvimento.
///   Perfil obrigado e sem 2 etapas entra numa sessao "pendente" que so abre a tela de configuracao.
/// - Ativar exige a senha atual e um codigo do aplicativo (prova que o QR foi lido); desligar e gerar novos codigos
///   exigem senha + codigo. O Administrador Geral redefine a de outro administrador (celular perdido).
/// - Socorro do dono do servidor: LanePets:Seguranca:RedefinirMfa = e-mail desliga a verificacao daquela conta na
///   subida (quando o unico Geral perdeu o celular e os codigos).
/// </summary>
public sealed class MfaService(IDataProtectionProvider protecao, IConfiguration config, IHostEnvironment ambiente)
{
    public const string MensagemPendente = "A verificação em duas etapas é obrigatória para o seu perfil. Configure-a em \"Minha segurança\" para usar o painel.";
    public const int QuantidadeCodigos = 10;
    private const string AlfabetoCodigos = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";   // sem 0/O, 1/I

    private readonly IDataProtector protetor = protecao.CreateProtector("LanePets.Mfa.v1");

    public static bool Ativo(UsuarioAdministrador u) => u.MfaAtivadoEm is not null && u.MfaSegredo.Length > 0;

    /// <summary>Perfis que precisam da verificacao em duas etapas para usar o painel.</summary>
    public IReadOnlySet<string> PerfisObrigados()
    {
        var valor = config["LanePets:Seguranca:MfaObrigatorio"];
        if (valor is null)
            return Hospedagem.ModoDemo(config, ambiente) ? new HashSet<string>() : new HashSet<string> { PerfilAdmin.Geral };
        return valor.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => PerfilAdmin.Todos.FirstOrDefault(t => string.Equals(t, p, StringComparison.OrdinalIgnoreCase)))
            .Where(p => p is not null).Select(p => p!).ToHashSet();
    }

    public bool Obrigatorio(string perfil) => PerfisObrigados().Contains(perfil);

    public static int CodigosRestantes(UsuarioAdministrador u) => Hashes(u).Count;

    // ------------------------------------------------------------------ configurar

    /// <summary>Gera um segredo novo (fica pendente ate o primeiro codigo certo). Devolve o texto e o QR.</summary>
    public (string Segredo, string Uri) Iniciar(UsuarioAdministrador u)
    {
        var segredo = Totp.NovoSegredo();
        u.MfaSegredoPendente = protetor.Protect(Convert.ToBase64String(segredo));
        var base32 = Totp.ParaBase32(segredo);
        return (Totp.Agrupado(base32), Totp.Uri(u.Email, base32));
    }

    /// <summary>
    /// Confere o primeiro codigo do segredo pendente e liga a verificacao. Devolve os codigos de recuperacao
    /// (em texto, so desta vez) ou null se o codigo nao bateu.
    /// </summary>
    public IReadOnlyList<string>? Ativar(UsuarioAdministrador u, string? codigo, DateTimeOffset agora)
    {
        var segredo = Abrir(u.MfaSegredoPendente) ?? throw new Exception("Comece de novo: gere o QR code e leia com o aplicativo.");
        var passo = Totp.Conferir(segredo, codigo, agora);
        if (passo is null) return null;
        u.MfaSegredo = u.MfaSegredoPendente;
        u.MfaSegredoPendente = "";
        u.MfaAtivadoEm = agora.UtcDateTime;
        u.MfaUltimoPasso = passo.Value;
        return NovosCodigos(u);
    }

    /// <summary>Gera 10 codigos de recuperacao novos (os antigos deixam de valer). Devolve os codigos em texto.</summary>
    public static IReadOnlyList<string> NovosCodigos(UsuarioAdministrador u)
    {
        var codigos = Enumerable.Range(0, QuantidadeCodigos).Select(_ =>
        {
            var c = new string(Enumerable.Range(0, 8).Select(_ => AlfabetoCodigos[RandomNumberGenerator.GetInt32(AlfabetoCodigos.Length)]).ToArray());
            return c[..4] + "-" + c[4..];
        }).ToList();
        u.MfaCodigosRecuperacao = JsonSerializer.Serialize(codigos.Select(c => HashCodigo(u.Id, c)).ToList());
        return codigos;
    }

    public static void Desligar(UsuarioAdministrador u)
    {
        u.MfaSegredo = "";
        u.MfaSegredoPendente = "";
        u.MfaAtivadoEm = null;
        u.MfaCodigosRecuperacao = "";
        u.MfaUltimoPasso = 0;
    }

    // ------------------------------------------------------------------ conferir

    /// <summary>
    /// Confere o codigo do segundo passo: 6 digitos = aplicativo; XXXX-XXXX = codigo de recuperacao (gasto aqui).
    /// Altera a entidade (ultimo passo / codigo gasto): quem chama grava.
    /// </summary>
    public VerificacaoMfa Verificar(UsuarioAdministrador u, string? codigo, DateTimeOffset agora)
    {
        if (!Ativo(u)) return VerificacaoMfa.Invalido;
        var texto = (codigo ?? "").Trim();
        var digitos = new string(texto.Where(char.IsDigit).ToArray());
        if (digitos.Length == Totp.Digitos && digitos.Length == texto.Count(char.IsLetterOrDigit))
        {
            var segredo = Abrir(u.MfaSegredo);
            if (segredo is null) return VerificacaoMfa.Invalido;
            var passo = Totp.Conferir(segredo, digitos, agora, u.MfaUltimoPasso);
            if (passo is null) return VerificacaoMfa.Invalido;
            u.MfaUltimoPasso = passo.Value;
            return VerificacaoMfa.Aplicativo;
        }

        var normalizado = Normalizar(texto);
        if (normalizado.Length != 8) return VerificacaoMfa.Invalido;
        var hashes = Hashes(u);
        var alvo = Encoding.ASCII.GetBytes(HashCodigo(u.Id, normalizado));
        var achado = -1;
        for (var i = 0; i < hashes.Count; i++)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hashes[i]), alvo) && achado < 0) achado = i;
        if (achado < 0) return VerificacaoMfa.Invalido;
        hashes.RemoveAt(achado);
        u.MfaCodigosRecuperacao = JsonSerializer.Serialize(hashes);
        return VerificacaoMfa.CodigoRecuperacao;
    }

    // ------------------------------------------------------------------ socorro pela configuracao

    /// <summary>
    /// LanePets:Seguranca:RedefinirMfa = e-mail: desliga a verificacao em duas etapas daquela conta na subida.
    /// Devolve o e-mail redefinido (ou null). Quem chama registra o evento e avisa no console.
    /// </summary>
    public static async Task<string?> RedefinirPelaConfiguracaoAsync(LanePetsDbContext db, IConfiguration config)
    {
        var email = (config["LanePets:Seguranca:RedefinirMfa"] ?? "").Trim().ToLowerInvariant();
        if (email.Length == 0) return null;
        var admin = await db.UsuariosAdministradores.FirstOrDefaultAsync(u => u.Email == email);
        if (admin is null || (!Ativo(admin) && admin.MfaSegredoPendente.Length == 0)) return null;
        Desligar(admin);
        await db.SaveChangesAsync();
        return admin.Email;
    }

    // ------------------------------------------------------------------ apoio

    private byte[]? Abrir(string protegido)
    {
        if (string.IsNullOrWhiteSpace(protegido)) return null;
        try { return Convert.FromBase64String(protetor.Unprotect(protegido)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }   // chave perdida: tratado como invalido
    }

    private static string Normalizar(string codigo)
        => new((codigo ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string HashCodigo(string id, string codigo)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id + ":" + Normalizar(codigo))));

    private static List<string> Hashes(UsuarioAdministrador u)
    {
        if (string.IsNullOrWhiteSpace(u.MfaCodigosRecuperacao)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(u.MfaCodigosRecuperacao) ?? []; }
        catch (JsonException) { return []; }
    }
}

/// <summary>
/// Login em duas etapas: entre a senha certa e o codigo certo existe um DESAFIO — um texto aleatorio que so vale
/// para aquela conta, por 5 minutos e 5 tentativas. Sem ele o segundo passo nao comeca; com ele, nada alem do
/// segundo passo e possivel (nao e sessao). Em memoria, como as sessoes.
/// </summary>
public sealed class DesafiosMfa
{
    public const int Minutos = 5;
    public const int MaxTentativas = 5;
    private sealed record Desafio(string AdminId, DateTime ExpiraEm, int Tentativas);
    private readonly ConcurrentDictionary<string, Desafio> desafios = new();

    public string Criar(string adminId)
    {
        var agora = DateTime.UtcNow;
        foreach (var velho in desafios.Where(d => d.Value.ExpiraEm <= agora).Select(d => d.Key).ToList()) desafios.TryRemove(velho, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        desafios[token] = new Desafio(adminId, agora.AddMinutes(Minutos), 0);
        return token;
    }

    /// <summary>Id do administrador do desafio, ou null se nao existe/venceu.</summary>
    public string? AdminDo(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || !desafios.TryGetValue(token, out var d)) return null;
        if (d.ExpiraEm > DateTime.UtcNow) return d.AdminId;
        desafios.TryRemove(token, out _);
        return null;
    }

    /// <summary>Codigo errado. Devolve true quando o desafio acabou de morrer (estourou as tentativas).</summary>
    public bool Falhou(string token)
    {
        if (!desafios.TryGetValue(token, out var d)) return true;
        var novo = d with { Tentativas = d.Tentativas + 1 };
        if (novo.Tentativas >= MaxTentativas) { desafios.TryRemove(token, out _); return true; }
        desafios[token] = novo;
        return false;
    }

    public void Remover(string token) => desafios.TryRemove(token ?? "", out _);
}
