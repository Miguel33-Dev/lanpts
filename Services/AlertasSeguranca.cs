using LanePets.Data;
using Microsoft.EntityFrameworkCore;

namespace LanePets.Services;

/// <summary>
/// ALERTAS DE SEGURANCA (Seguranca, 30/10).
///
/// O Log de eventos ja guarda tudo; o alerta e o que precisa chegar ao Administrador Geral sem ele ir procurar:
///
///     sinal                                              quando vira alerta
///     -------------------------------------------------  --------------------------------------------------------
///     senhas/codigos errados vindos do MESMO endereco    LanePets:Seguranca:AlertaFalhasPorIp (20) em 15 min
///     conta do PAINEL bloqueada por tentativas           na hora
///     acesso negado (403) repetido do mesmo usuario      LanePets:Seguranca:AlertaNegadosPorUsuario (10) em 10 min
///     mudancas sensiveis (2 etapas desligada/redefinida,  na hora
///     codigo de recuperacao usado, novo Administrador
///     Geral, sessoes encerradas por outro admin)
///
/// Cada alerta vira um evento categoria "alerta", nivel "erro" (aparece no sino do Geral por 24 h e no Log) e um
/// e-mail para cada Administrador Geral ativo. O mesmo alerta (mesma chave) nao se repete em menos de
/// LanePets:Seguranca:AlertaIntervaloMinutos (30) — numa enxurrada, um e-mail, nao mil.
/// Nunca derruba a operacao e nunca leva senha, codigo ou token no texto. Em memoria (reiniciar zera contadores).
/// LanePets:Seguranca:Alertas=false desliga o e-mail (o evento continua).
/// </summary>
public sealed class AlertasSeguranca(EventosService eventos, EmailService email, IServiceScopeFactory escopos, IConfiguration config, ILogger<AlertasSeguranca> log)
{
    public const string Categoria = "alerta";

    private readonly object trava = new();
    private readonly Dictionary<string, List<DateTime>> sinais = new();
    private readonly Dictionary<string, DateTime> ultimoAlerta = new();

    private int LimiteFalhasIp => Math.Max(1, config.GetValue("LanePets:Seguranca:AlertaFalhasPorIp", 20));
    private int LimiteNegados => Math.Max(1, config.GetValue("LanePets:Seguranca:AlertaNegadosPorUsuario", 10));
    private TimeSpan Intervalo => TimeSpan.FromMinutes(Math.Max(0, config.GetValue("LanePets:Seguranca:AlertaIntervaloMinutos", 30)));
    private bool EnviarEmail => config.GetValue("LanePets:Seguranca:Alertas", true);

    /// <summary>Uma senha (ou codigo de 2 etapas) errada, de qualquer login. Conta por endereco.</summary>
    public void FalhaDeLogin(string? ip)
    {
        var chave = "ip:" + (string.IsNullOrWhiteSpace(ip) ? "local" : ip);
        if (Contar(chave, TimeSpan.FromMinutes(15)) >= LimiteFalhasIp)
            Disparar("Muitas senhas erradas vindas do mesmo endereço",
                $"{LimiteFalhasIp} ou mais tentativas de login erradas em 15 minutos a partir do endereço {ip ?? "desconhecido"}, em uma ou mais contas. Pode ser alguém testando senhas.",
                "falhas-" + chave);
    }

    /// <summary>A trava de tentativas acabou de bloquear uma conta do painel.</summary>
    public void ContaDoPainelBloqueada(string email, string? ip)
        => Disparar("Conta do painel bloqueada por senhas erradas",
            $"A conta {email} recebeu senhas/códigos errados demais seguidos e ficou bloqueada por alguns minutos (endereço {ip ?? "desconhecido"}). Se não foi a própria pessoa, troque a senha dela.",
            "bloqueio-" + email.ToLowerInvariant());

    /// <summary>Um 403 (acesso negado) no painel. Conta por usuario (ou por endereco, sem usuario).</summary>
    public void AcessoNegado(string? usuario, string? ip, string rota)
    {
        var quem = string.IsNullOrWhiteSpace(usuario) ? "ip:" + (ip ?? "local") : usuario;
        if (Contar("negado:" + quem, TimeSpan.FromMinutes(10)) >= LimiteNegados)
            Disparar("Muitas tentativas de abrir áreas sem permissão",
                $"{LimiteNegados} ou mais acessos negados em 10 minutos para {quem} (último: {rota}). Pode ser alguém procurando o que a conta não pode ver.",
                "negado-" + quem);
    }

    /// <summary>Mudanca sensivel: vira alerta na hora (respeitando o intervalo da mesma chave).</summary>
    public void Disparar(string titulo, string detalhes, string chave, string autorId = "", string autor = "")
    {
        var agora = DateTime.UtcNow;
        lock (trava)
        {
            if (ultimoAlerta.TryGetValue(chave, out var ultimo) && agora - ultimo < Intervalo) return;
            ultimoAlerta[chave] = agora;
            if (ultimoAlerta.Count > 10_000)
                foreach (var velha in ultimoAlerta.Where(p => agora - p.Value >= Intervalo).Select(p => p.Key).ToList()) ultimoAlerta.Remove(velha);
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await eventos.RegistrarAsync(new(Categoria, titulo, "erro", "sistema", autorId, autor, Detalhes: detalhes));
                if (!EnviarEmail) return;
                using var escopo = escopos.CreateScope();
                var db = escopo.ServiceProvider.GetRequiredService<LanePetsDbContext>();
                var gerais = await db.UsuariosAdministradores.AsNoTracking()
                    .Where(u => u.Perfil == PerfilAdmin.Geral && u.Ativo).Select(u => u.Email).ToListAsync();
                foreach (var destino in gerais)
                    await email.EnviarAsync(destino, "LanePets · alerta de segurança: " + titulo,
                        $"""
                        Alerta de segurança no LanePets

                        {titulo}

                        {detalhes}

                        Quando: {DateTime.Now:dd/MM/yyyy HH:mm}

                        Veja os detalhes em Administração > Log de eventos (categoria "Alerta de segurança").
                        Este e-mail vai para todos os Administradores Gerais ativos.

                        Equipe LanePets
                        """);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "LanePets: não foi possível concluir o alerta de segurança \"{Titulo}\".", titulo);
            }
        });
    }

    private int Contar(string chave, TimeSpan janela)
    {
        var agora = DateTime.UtcNow;
        lock (trava)
        {
            if (!sinais.TryGetValue(chave, out var lista)) sinais[chave] = lista = [];
            lista.RemoveAll(t => agora - t >= janela);
            lista.Add(agora);
            if (sinais.Count > 50_000)
                foreach (var velha in sinais.Where(p => p.Value.All(t => agora - t >= TimeSpan.FromMinutes(15))).Select(p => p.Key).ToList()) sinais.Remove(velha);
            return lista.Count;
        }
    }
}
