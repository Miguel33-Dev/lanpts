using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace LanePets.Services;

/// <summary>
/// Seguranca (30/10): codigo de 6 digitos que muda a cada 30 segundos (TOTP, RFC 6238) — o mesmo que o Google
/// Authenticator, o Microsoft Authenticator, o Authy e o 1Password mostram. Sem pacote NuGet: e um HMAC-SHA1 do
/// numero do "passo" de 30 s com o segredo da conta, cortado em 6 digitos (RFC 4226).
///
///     segredo (20 bytes aleatorios) --QR code--> aplicativo do celular
///     passo = segundos desde 1970 / 30
///     codigo = HMAC-SHA1(segredo, passo) -> 6 digitos
///
/// Aceita o passo anterior e o seguinte (relogio do celular um pouco adiantado/atrasado) e nunca aceita um passo
/// igual ou anterior ao ultimo ja usado (o mesmo codigo nao entra duas vezes). Classe static (§6.34): calculo puro.
/// </summary>
public static class Totp
{
    public const int Digitos = 6;
    public const int PeriodoSegundos = 30;
    public const int TamanhoSegredo = 20;   // 160 bits, o recomendado para HMAC-SHA1
    public const string Emissor = "LanePets";

    private const string AlfabetoBase32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] NovoSegredo() => RandomNumberGenerator.GetBytes(TamanhoSegredo);

    public static long Passo(DateTimeOffset agora) => agora.ToUnixTimeSeconds() / PeriodoSegundos;

    /// <summary>Codigo de 6 digitos do passo informado.</summary>
    public static string Codigo(byte[] segredo, long passo)
    {
        Span<byte> contador = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(contador, passo);
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(segredo, contador, hash);
        var deslocamento = hash[^1] & 0x0F;
        var numero = ((hash[deslocamento] & 0x7F) << 24) | (hash[deslocamento + 1] << 16) | (hash[deslocamento + 2] << 8) | hash[deslocamento + 3];
        return (numero % 1_000_000).ToString("D6");
    }

    /// <summary>
    /// Confere o codigo digitado. Devolve o passo aceito (para gravar como ultimo usado) ou null.
    /// Janela de +/- 1 passo; passo igual ou anterior a <paramref name="ultimoPasso"/> nunca vale (sem reuso).
    /// </summary>
    public static long? Conferir(byte[] segredo, string? digitado, DateTimeOffset agora, long ultimoPasso = 0)
    {
        var codigo = new string((digitado ?? "").Where(char.IsDigit).ToArray());
        if (codigo.Length != Digitos) return null;
        var atual = Passo(agora);
        long? aceito = null;
        // Confere as tres posicoes sempre (sem sair no meio): o tempo de resposta nao revela qual passo bateu.
        for (var d = -1; d <= 1; d++)
        {
            var passo = atual + d;
            var bate = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Codigo(segredo, passo)), Encoding.ASCII.GetBytes(codigo));
            if (bate && passo > ultimoPasso && aceito is null) aceito = passo;
        }
        return aceito;
    }

    /// <summary>Segredo em Base32 (o formato que os aplicativos aceitam digitado), sem "=".</summary>
    public static string ParaBase32(byte[] dados)
    {
        var sb = new StringBuilder((dados.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in dados)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(AlfabetoBase32[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) sb.Append(AlfabetoBase32[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    public static byte[] DeBase32(string texto)
    {
        var limpo = new string((texto ?? "").ToUpperInvariant().Where(c => c != ' ' && c != '-' && c != '=').ToArray());
        var saida = new List<byte>(limpo.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in limpo)
        {
            var valor = AlfabetoBase32.IndexOf(c);
            if (valor < 0) throw new FormatException("Caractere fora do Base32.");
            buffer = (buffer << 5) | valor;
            bits += 5;
            if (bits >= 8)
            {
                saida.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }
        return saida.ToArray();
    }

    /// <summary>Segredo em grupos de 4 ("ABCD EFGH ...") para digitar a mao.</summary>
    public static string Agrupado(string base32)
        => string.Join(' ', Enumerable.Range(0, (base32.Length + 3) / 4).Select(i => base32.Substring(i * 4, Math.Min(4, base32.Length - i * 4))));

    /// <summary>Endereco otpauth:// que o QR code carrega (o aplicativo le e cadastra a conta).</summary>
    public static string Uri(string conta, string base32)
        => $"otpauth://totp/{System.Uri.EscapeDataString(Emissor + ":" + conta)}?secret={base32}&issuer={Emissor}&algorithm=SHA1&digits={Digitos}&period={PeriodoSegundos}";
}
