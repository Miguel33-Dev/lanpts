using LanePets.Data;
using LanePets.Models;
using LanePets.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace LanePets.Controllers;

[Route("api/cliente")]
public class ClientPortalController(LanePetsDbContext db, SessionService sessions, RealtimeNotifier realtime, EventosService eventos, EmailService email, IConfiguration config, GoogleTokenService google, TentativasLogin tentativas, AlertasSeguranca alertas) : ApiControllerBase
{
    /// <summary>Seguranca (29/09): IP de quem chamou, para a trava de tentativas.</summary>
    private string? Ip() => HttpContext.Connection.RemoteIpAddress?.ToString();

    /// <summary>Senha errada: conta para a trava e, se acabou de bloquear, vira evento no Log.</summary>
    private async Task Errou(string conta, string autor)
    {
        alertas.FalhaDeLogin(Ip());   // Seguranca (30/10): muitas falhas do mesmo endereco viram alerta para o Geral
        if (tentativas.Falhou(conta, Ip()))
            await Evento("seguranca", "Acesso bloqueado por excesso de tentativas", null,
                detalhes: "Senhas erradas demais seguidas; novas tentativas ficam bloqueadas por alguns minutos.", nivel: "aviso", autor: autor);
    }

    /// <summary>Item 15: evento de log com o IP desta requisicao. Nunca lanca.</summary>
    private Task Evento(string categoria, string acao, Cliente? cliente, string alvoId = "", string detalhes = "", string nivel = "info", string autor = "")
        => eventos.RegistrarAsync(new(categoria, acao, nivel, "cliente", cliente?.Id ?? "", autor.Length > 0 ? autor : cliente?.Nome ?? "", alvoId, detalhes), HttpContext);

    /// <summary>Item 11.4b: recusa da conta (senha errada etc.) vira evento "aviso" antes da excecao subir.</summary>
    private Task Recusar(ContaClienteService.Recusa r)
        => eventos.RegistrarAsync(new(r.Categoria, r.Acao, "aviso", "cliente", r.ClienteId, r.Autor, r.AlvoId, r.Detalhes), HttpContext);

    // -----------------------------------------------------------------------
    // LOGIN COM GOOGLE — etapa 1: configuracao (Tarefa 1). Sem sessao.
    // A tela pergunta se o botao "Entrar com Google" aparece e com qual Client ID (publico).
    // -----------------------------------------------------------------------
    [HttpGet("google/config")]
    public IActionResult GoogleConfig()
    {
        var clientId = GoogleLogin.ClientId(config);
        return OkApi(new { ativo = clientId is not null, clientId = clientId ?? "" });
    }

    /// <summary>
    /// Tarefa 1, etapa 4 (28/09): entrar com Google. Corpo: <c>credential</c> (o ID token que o botao do Google
    /// entrega) e, so para vincular a uma conta que ja tem senha, <c>senha</c>. Sem estado no servidor: para vincular,
    /// a tela manda o MESMO credential de novo junto com a senha (o token vale ~1 h).
    /// Respostas: <c>{ token, cliente, novo, completarCadastro }</c> ou <c>{ vincular: true, email }</c> (sem token).
    /// Recusa: 400 com mensagem unica; o motivo real (e nunca o token) vai para o Log.
    /// </summary>
    [HttpPost("google")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> EntrarComGoogle([FromBody] GoogleLoginRequest request)
    {
        try
        {
            var clientId = GoogleLogin.ClientId(config);
            if (clientId is null) throw new Exception("Login com Google indisponível no momento.");

            var validacao = await google.ValidarAsync(request.Credential, clientId, DateTimeOffset.UtcNow, HttpContext.RequestAborted);
            if (!validacao.Valido)
            {
                await Evento("autenticacao", "Login com Google recusado", null, detalhes: validacao.Motivo, nivel: "aviso", autor: "google");
                throw new Exception(ContaGoogleService.MensagemRecusa);
            }
            var g = validacao.Identidade!;

            var vinculando = !string.IsNullOrEmpty(request.Senha);
            var contaVinculo = "cliente:" + g.Email.Trim().ToLowerInvariant();   // mesma trava do login por senha
            if (vinculando) tentativas.Conferir(contaVinculo, Ip());
            ContaGoogleService.Resultado r;
            try
            {
                r = vinculando
                    ? await ContaGoogleService.VincularAsync(db, g, request.Senha, Recusar)
                    : await ContaGoogleService.EntrarAsync(db, g, Recusar);
            }
            catch (Exception) when (vinculando) { await Errou(contaVinculo, g.Email); throw; }
            if (vinculando) tentativas.Acertou(contaVinculo);

            if (r.Situacao == ContaGoogleService.Situacao.PrecisaVincular)
                return OkApi(new { vincular = true, email = r.Email });

            var cliente = r.Cliente!;
            var novo = r.Situacao == ContaGoogleService.Situacao.ContaCriada;
            if (novo)
            {
                await realtime.NotificarAsync("clientes", "criado", new { cliente.Id, cliente.Nome });
                await Evento("cliente", "Conta de cliente criada", cliente, cliente.Id, "Pelo Google (sem senha e sem pet).", autor: r.Email);
                await AvisosClienteService.BoasVindasAsync(email, config, r.Email, cliente.Nome, "");
            }
            else if (vinculando) await Evento("seguranca", "Conta Google vinculada", cliente, cliente.Id, "Senha da conta conferida.", autor: r.Email);
            // Seguranca (30/10): o Google ja conferiu este e-mail — conta pendente com o mesmo endereco fica confirmada.
            var acessoGoogle = await db.UsuariosClientes.FirstOrDefaultAsync(u => u.ClienteId == cliente.Id);
            if (acessoGoogle is not null && (novo || acessoGoogle.EmailPendente) && string.Equals(acessoGoogle.Email, g.Email, StringComparison.OrdinalIgnoreCase))
            {
                var estavaPendente = acessoGoogle.EmailPendente;
                ConfirmacaoEmailService.Confirmar(acessoGoogle, DateTime.UtcNow);
                await db.SaveChangesAsync();
                if (estavaPendente) await Evento("seguranca", "E-mail confirmado", cliente, cliente.Id, "Pelo login com Google.", autor: acessoGoogle.Email);
            }
            await Evento("autenticacao", "Login de cliente", cliente, detalhes: "Pelo Google.", autor: r.Email);

            var temPet = await db.Pets.AnyAsync(p => p.ClienteId == cliente.Id);
            return OkApi(new
            {
                token = sessions.CreateClient(cliente.Id),
                cliente = new { cliente.Nome, Email = r.Email },
                novo,
                completarCadastro = string.IsNullOrWhiteSpace(cliente.Telefone) || !temPet
            });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("cadastro")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> Cadastro([FromBody] CadastroRequest request)
    {
        try
        {
            // Item 11.4b: validacao e gravacao em ContaClienteService.
            var (cliente, pet, emailConta) = await ContaClienteService.CadastrarAsync(db, new(
                request.Nome, request.Email, request.Senha, request.Telefone, request.Endereco, request.Pet, request.Tipo, request.Raca));
            await realtime.NotificarAsync("clientes", "criado", new { cliente.Id, cliente.Nome });
            await Evento("cliente", "Conta de cliente criada", cliente, cliente.Id, $"Pet inicial: {pet.PetNome}.", autor: emailConta);
            await AvisosClienteService.BoasVindasAsync(email, config, emailConta, cliente.Nome, pet.PetNome);   // 28/09
            // Seguranca (30/10): com a confirmacao ligada, a conta nasce com o e-mail pendente e recebe o codigo.
            var pendente = ConfirmacaoEmailService.Ligada(config) && await EnviarCodigoConfirmacaoAsync(cliente, "cadastro");
            return OkApi(new { token = sessions.CreateClient(cliente.Id), cliente = new { cliente.Nome, Email = emailConta }, emailPendente = pendente });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("login")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> Login([FromBody] LoginRequest request)
    {
        try
        {
            // Item 15: recusa vira evento com o motivo real; a tela continua com
            // a mensagem generica (nao revela se o e-mail existe). Item 11.4b: regra em ContaClienteService.
            var conta = "cliente:" + (request.Email ?? "").Trim().ToLowerInvariant();
            tentativas.Conferir(conta, Ip());   // Etapa 2: bloqueado = 429, mesmo com a senha certa
            Cliente cliente; UsuarioCliente user;
            try { (cliente, user) = await ContaClienteService.AutenticarAsync(db, request.Email, request.Senha, Recusar); }
            catch (Exception) { await Errou(conta, (request.Email ?? "").Trim()); throw; }
            tentativas.Acertou(conta);
            await Evento("autenticacao", "Login de cliente", cliente, autor: user.Email);
            return OkApi(new { token=sessions.CreateClient(cliente.Id), cliente = new { cliente.Nome, user.Email }, emailPendente = ConfirmacaoEmailService.Pendente(user, config) });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }
    // -----------------------------------------------------------------------
    // ESQUECI MINHA SENHA (28/09)
    // Sem sessao. O pedido responde sempre a mesma mensagem (nao revela se o e-mail
    // existe); o codigo vai por e-mail e so o hash fica no banco. Regra em
    // RecuperacaoSenhaService; aqui ficam o envio, os eventos e o fim das sessoes.
    // -----------------------------------------------------------------------

    [HttpPost("senha/esqueci")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> EsqueciSenha([FromBody] EsqueciSenhaRequest request)
    {
        try
        {
            var pedido = await RecuperacaoSenhaService.SolicitarAsync(db, request.Email, DateTime.UtcNow);
            if (pedido.Usuario is not null)
            {
                var cliente = await db.Clientes.AsNoTracking().FirstOrDefaultAsync(c => c.Id == pedido.Usuario.ClienteId);
                if (pedido.Codigo is not null)
                {
                    var enviado = await email.EnviarAsync(pedido.Usuario.Email, "LanePets · código para redefinir sua senha",
                        RecuperacaoSenhaService.TextoEmail(cliente?.Nome ?? "", pedido.Codigo));
                    // Nunca o codigo no log (§6.25): so o fato e o destino.
                    await Evento("seguranca", enviado ? "Recuperação de senha solicitada" : "Falha ao enviar código de recuperação",
                        cliente, pedido.Usuario.ClienteId, enviado ? $"Código enviado para {pedido.Usuario.Email}." : "Envio de e-mail falhou; ver log do servidor.",
                        enviado ? "info" : "erro", pedido.Usuario.Email);
                }
                else
                {
                    await Evento("seguranca", "Recuperação de senha recusada", cliente, pedido.Usuario.ClienteId, pedido.Motivo, "aviso", pedido.Usuario.Email);
                }
            }
            return OkApi(new { message = RecuperacaoSenhaService.MensagemPedido, validadeMinutos = RecuperacaoSenhaService.MinutosValidade });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("senha/redefinir")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> RedefinirSenha([FromBody] RedefinirSenhaRequest request)
    {
        try
        {
            var usuario = await RecuperacaoSenhaService.RedefinirAsync(db, request.Email, request.Codigo, request.NovaSenha, request.ConfirmarSenha,
                DateTime.UtcNow, Recusar);
            // Quem estava logado com a senha antiga (outro aparelho) sai.
            sessions.EncerrarSessoesDoCliente(usuario.ClienteId);
            // Seguranca (30/10): o codigo chegou neste e-mail — ele esta provado.
            if (usuario.EmailPendente) { ConfirmacaoEmailService.Confirmar(usuario, DateTime.UtcNow); await db.SaveChangesAsync(); }
            var cliente = await db.Clientes.AsNoTracking().FirstOrDefaultAsync(c => c.Id == usuario.ClienteId);
            await Evento("seguranca", "Senha redefinida pelo código", cliente, usuario.ClienteId, "Sessões anteriores encerradas.", autor: usuario.Email);
            return OkApi(new { email = usuario.Email, message = "Senha redefinida. Entre com a nova senha." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPost("logout")]
    public IActionResult Logout() { sessions.LogoutClient(Token()); return OkApi(new { encerrado = true }); }
    [HttpGet("conta")]
    public async Task<IActionResult> Conta()
    {
        try
        {
            var cliente = await Cliente();
            // Cobranca mensal do Seguro (26/09): a mensalidade que venceu ja aparece no extrato.
            await PagamentosService.ReconciliarAsync(db);
            // Campos adicionais (email / criadoEm) vem do usuario vinculado ao cliente.
            // Acrescimo aditivo: nada do que ja era devolvido mudou de nome ou de tipo.
            var usuario = await db.UsuariosClientes.AsNoTracking().FirstOrDefaultAsync(u => u.ClienteId == cliente.Id);
            return OkApi(new
            {
                cliente.Id,
                cliente.Nome,
                cliente.Telefone,
                cliente.Endereco,
                Email = usuario?.Email ?? "",
                CriadoEm = usuario?.CriadoEm,
                Status = string.IsNullOrWhiteSpace(cliente.Status) ? "ativo" : cliente.Status,
                cliente.ReceberAvisos,   // 28/09: avisos de agendamento por e-mail
                googleVinculado = (usuario?.GoogleSub ?? "").Length > 0,   // Tarefa 1: login com Google
                temSenha = (usuario?.SenhaHash ?? "").Length > 0,           // conta criada pelo Google nasce sem senha
                emailPendente = ConfirmacaoEmailService.Pendente(usuario, config),   // Seguranca (30/10): confirmacao de e-mail
                emailConfirmadoEm = usuario?.EmailConfirmadoEm,
                fidelidade = await FidelidadeService.CartaoAsync(db, config, cliente.Id),   // 29/09: cartao fidelidade
                // A mesma projecao usada pelos endpoints de pet, para a tela
                // receber sempre os mesmos nomes de campo — venha o pet da
                // carga inicial da conta ou de um cadastro recem-confirmado.
                pets = (await db.Pets.AsNoTracking().Where(p => p.ClienteId == cliente.Id).ToListAsync())
                       .Select(Ficha).ToList(),
                agendamentos = await AgendamentosClienteService.ListarAsync(db, cliente.Id),   // item 11.4
                pedidos = await db.Pedidos.AsNoTracking().Where(p => p.ClienteId == cliente.Id).OrderByDescending(p => p.CriadoEm).ToListAsync(),
                // Item 8: pagamentos da conta (somente leitura para o cliente).
                pagamentos = (await db.Pagamentos.AsNoTracking().Where(p => p.ClienteId == cliente.Id).ToListAsync())
                    .OrderByDescending(p => p.DataReferencia)
                    .Select(p => new { p.Id, p.Origem, p.OrigemId, p.Competencia, p.Descricao, p.Valor, p.Forma, p.Status, p.ReembolsoPendente, p.DataReferencia, atualizadoEm = DateTime.SpecifyKind(p.AtualizadoEm, DateTimeKind.Utc).ToString("O") })
                    .ToList()
            });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    // ---------------------------------------------------------------------
    // ROTAS NOVAS DA AREA DO CLIENTE
    // Nenhuma rota existente foi alterada e o esquema do banco continua o mesmo.
    // ---------------------------------------------------------------------

    /// <summary>Atualiza os dados de perfil do proprio cliente autenticado.</summary>
    [HttpPut("conta")]
    public async Task<IActionResult> AtualizarConta([FromBody] PerfilRequest request)
    {
        try
        {
            // Item 11.4b: validacao e gravacao (inclusive nome/telefone nos pets) em ContaClienteService.
            var (cliente, email) = await ContaClienteService.AtualizarPerfilAsync(db, (await Cliente()).Id, request.Nome, request.Telefone, request.Endereco);
            await realtime.NotificarAsync("clientes", "atualizado", new { cliente.Id, cliente.Nome });
            await Evento("cliente", "Perfil atualizado", cliente, cliente.Id);
            return OkApi(new { cliente.Nome, cliente.Telefone, cliente.Endereco, Email = email, message = "Perfil atualizado." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    // -----------------------------------------------------------------------
    // ACESSO DA CONTA — e-mail e senha (item 2 do roadmap, 24/09)
    //
    // As duas trocas exigem a SENHA ATUAL, mesmo com a sessao valida: quem
    // pegar um navegador esquecido logado nao consegue tomar a conta trocando
    // o e-mail ou a senha. O e-mail continua sendo a chave do login em
    // UsuarioCliente e segue unico.
    // -----------------------------------------------------------------------

    /// <summary>28/09: liga/desliga os avisos de agendamento por e-mail (confirmacao, cancelamento, lembrete).</summary>
    [HttpPut("conta/avisos")]
    public async Task<IActionResult> Avisos([FromBody] AvisosRequest request)
    {
        try
        {
            var cliente = await Cliente();
            var alvo = await db.Clientes.FirstAsync(c => c.Id == cliente.Id);
            if (alvo.ReceberAvisos != request.Receber)
            {
                alvo.ReceberAvisos = request.Receber;
                await db.SaveChangesAsync();
                await Evento("cliente", request.Receber ? "Avisos por e-mail ligados" : "Avisos por e-mail desligados", alvo, alvo.Id);
            }
            return OkApi(new { receberAvisos = alvo.ReceberAvisos, message = alvo.ReceberAvisos ? "Você vai receber os avisos de agendamento por e-mail." : "Avisos por e-mail desligados." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPut("conta/email")]
    public async Task<IActionResult> AlterarEmail([FromBody] AlterarEmailRequest request)
    {
        try
        {
            var cliente = await Cliente();
            // Item 11.4b: senha atual, unicidade e gravacao em ContaClienteService.
            var (emailAntigo, novo) = await ContaClienteService.AlterarEmailAsync(db, cliente, request.NovoEmail, request.SenhaAtual, Recusar);
            await realtime.NotificarAsync("clientes", "atualizado", new { cliente.Id });
            // Seguranca (30/10): credencial trocada = os outros aparelhos saem (como na troca de senha), o endereco
            // antigo e avisado e, com a confirmacao ligada, o novo precisa ser confirmado pelo codigo.
            var outras = sessions.EncerrarSessoesDoCliente(cliente.Id, Token());
            await Evento("seguranca", "E-mail de acesso alterado", cliente, cliente.Id, $"De {emailAntigo} para {novo}.{(outras > 0 ? " Outras sessões encerradas." : "")}", autor: novo);
            if (!string.Equals(emailAntigo, novo, StringComparison.OrdinalIgnoreCase))
                await email.EnviarAsync(emailAntigo, "LanePets · o e-mail da sua conta foi trocado", ConfirmacaoEmailService.TextoEmailTrocado(cliente.Nome, novo));
            var pendente = ConfirmacaoEmailService.Ligada(config) && !string.Equals(emailAntigo, novo, StringComparison.OrdinalIgnoreCase)
                && await EnviarCodigoConfirmacaoAsync(cliente, "troca de e-mail");
            return OkApi(new
            {
                email = novo, emailPendente = pendente,
                message = pendente
                    ? $"E-mail de acesso atualizado. Enviamos um código para {novo}: digite-o aqui para confirmar o novo endereço."
                    : "E-mail de acesso atualizado. Use o novo e-mail no próximo login."
            });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    [HttpPut("conta/senha")]
    public async Task<IActionResult> AlterarSenha([FromBody] AlterarSenhaRequest request)
    {
        try
        {
            var cliente = await Cliente();
            // Item 11.4b: senha atual, regra de senha nova e gravacao em ContaClienteService.
            var email = await ContaClienteService.AlterarSenhaAsync(db, cliente, request.SenhaAtual, request.NovaSenha, request.ConfirmarSenha, Recusar);

            // Os outros aparelhos logados saem; este continua.
            sessions.EncerrarSessoesDoCliente(cliente.Id, Token());
            await Evento("seguranca", "Senha alterada", cliente, cliente.Id, "Outras sessões encerradas.", autor: email);
            return OkApi(new { message = "Senha alterada. Outros aparelhos conectados à sua conta foram desconectados." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    // -----------------------------------------------------------------------
    // MEUS PETS
    //
    // Tres endpoints, uma regra so: o cliente da requisicao e identificado pelo
    // token da sessao (header X-LanePets-Client), NUNCA por um id que venha no
    // corpo ou na URL. Toda consulta de pet carrega a condicao
    //
    //     p.Id == id && p.ClienteId == cliente.Id
    //
    // na MESMA consulta. Nao existe "busca o pet e depois confere o dono": a
    // consulta que nao casa com a conta simplesmente nao devolve linha, e o pet
    // de outro cliente responde "nao localizado na sua conta" — o mesmo que um
    // id inexistente responderia. Trocar o id na requisicao nao alcanca nada.
    //
    // O corpo da requisicao nao tem ClienteId. Nao e que ele seja ignorado:
    // ele nao existe no contrato. Quem preenche o vinculo e o servidor.
    // -----------------------------------------------------------------------

    /// <summary>
    /// Ficha completa de UM pet da propria conta, para a tela de detalhes e para
    /// abrir a edicao com os dados que estao mesmo no banco.
    /// </summary>
    [HttpGet("pets/{id}")]
    public async Task<IActionResult> ObterPet(string id)
    {
        try
        {
            var cliente = await Cliente();
            var pet = await db.Pets.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.ClienteId == cliente.Id)
                      ?? throw new Exception("Pet não localizado na sua conta.");
            return OkApi(Ficha(pet));
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>
    /// Cadastra mais um pet na conta do proprio cliente.
    ///
    /// A tela percorre as etapas guardando tudo em memoria; este endpoint so e
    /// chamado UMA vez, na confirmacao final. Nao existe gravacao parcial por
    /// etapa: ou o pet nasce completo, ou nao nasce.
    /// </summary>
    [HttpPost("pets")]
    public async Task<IActionResult> CriarPet([FromBody] PetRequest request)
    {
        try
        {
            var cliente = await Cliente();
            if (await db.Pets.CountAsync(p => p.ClienteId == cliente.Id) >= 20) throw new Exception("Limite de pets por conta atingido. Fale com a equipe LanePets.");

            var pet = new Pet
            {
                Id = "PET-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),
                // O vinculo e os dados de contato vem da conta autenticada, e nao
                // do formulario. E isto que impede um pet de nascer preso a outro
                // cliente.
                ClienteId = cliente.Id,
                Dono = cliente.Nome,
                Telefone = cliente.Telefone,
                Endereco = cliente.Endereco
            };
            // Valida tudo antes de gravar. Se algo estiver errado, a excecao sobe
            // aqui e nada e adicionado ao contexto.
            PetFicha.Aplicar(pet, request.ParaFicha());

            db.Pets.Add(pet);
            await db.SaveChangesAsync();
            await realtime.NotificarAsync("pets", "criado", new { pet.Id, pet.PetNome, pet.Dono });
            await Evento("pet", "Pet cadastrado", cliente, pet.Id, pet.PetNome);
            return OkApi(Ficha(pet));
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>
    /// Atualiza um pet da propria conta. O cliente so alcanca os pets dele.
    ///
    /// Assim como no cadastro, a tela so chama este endpoint depois que o
    /// cliente confirmou as alteracoes na tela de conferencia.
    /// </summary>
    [HttpPut("pets/{id}")]
    public async Task<IActionResult> AtualizarPet(string id, [FromBody] PetRequest request)
    {
        try
        {
            var cliente = await Cliente();
            var pet = await db.Pets.FirstOrDefaultAsync(p => p.Id == id && p.ClienteId == cliente.Id)
                      ?? throw new Exception("Pet não localizado na sua conta.");

            PetFicha.Aplicar(pet, request.ParaFicha());

            // Os agendamentos guardam o nome do pet; renomear o pet renomeia
            // tambem o que o painel ja mostra deles. E o mesmo pet: o sistema
            // nao cria uma segunda copia com o nome novo.
            foreach (var ag in await db.Agendamentos.Where(a => a.PetId == pet.Id).ToListAsync()) ag.Pet = pet.PetNome;
            // O Seguro Pet tambem carimbou o nome do pet no contrato. O contrato
            // continua sendo o mesmo registro; so o nome exibido acompanha.
            foreach (var s in await db.SolicitacoesSeguro.Where(x => x.PetId == pet.Id).ToListAsync()) s.NomePet = pet.PetNome;
            await db.SaveChangesAsync();

            await realtime.NotificarAsync("pets", "atualizado", new { pet.Id, pet.PetNome });
            await Evento("pet", "Pet atualizado", cliente, pet.Id, pet.PetNome);
            return OkApi(Ficha(pet));
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>
    /// Como um pet viaja para a tela do cliente. E uma projecao explicita: a
    /// entidade nao e serializada inteira, entao campo interno (PacoteJson) nao
    /// vaza para o navegador por descuido.
    /// </summary>
    private static object Ficha(Pet p) => new
    {
        id = p.Id,
        petNome = p.PetNome,
        tipo = p.Tipo,
        raca = p.Raca,
        sexo = p.Sexo,
        dataNascimento = p.DataNascimento,
        peso = p.Peso,
        cor = p.Cor,
        porte = p.Porte,
        fotoUrl = p.FotoUrl,
        observacoes = p.Observacoes,
        necessidadesEspeciais = p.NecessidadesEspeciais,
        infoAtendimento = p.InfoAtendimento,
        unidade = p.Unidade
    };

    /// <summary>
    /// Cancela um agendamento da propria conta. O registro NAO e apagado: vira
    /// status "Cancelado", que e o que o painel e o dashboard ja sabem tratar
    /// (agendamento cancelado nao entra na receita nem na contagem).
    /// </summary>
    [HttpPost("agendamentos/{id}/cancelar")]
    public async Task<IActionResult> CancelarAgendamento(string id)
    {
        try
        {
            var cliente = await Cliente();
            // Item 11.4: regra (quem pode cancelar, pagamento) em AgendamentosClienteService.
            var agendamento = await AgendamentosClienteService.CancelarAsync(db, cliente.Id, id);
            await realtime.NotificarAsync("agendamentos", "cancelado", new { agendamento.Id, agendamento.Dono });
            await Evento("agendamento", "Agendamento cancelado pelo cliente", cliente, agendamento.Id, $"{agendamento.Pet} · {agendamento.DataHora}", "aviso");
            return OkApi(new { agendamento.Id, agendamento.Status, message = "Agendamento cancelado." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>
    /// Seguros contratados pela propria conta ("Meu Seguro").
    ///
    /// O filtro e por ClienteId — a identidade vem da sessao, nunca de um id
    /// mandado pelo frontend. A versao anterior casava por nome e telefone, o
    /// que faria dois clientes homonimos verem o contrato um do outro.
    ///
    /// Contratos criados pelo formulario publico antes deste campo existir
    /// ficaram sem ClienteId; eles sao recuperados pelo par nome+telefone e
    /// adotados pela conta na primeira consulta, para nao sumirem da tela.
    /// </summary>
    [HttpGet("seguros")]
    public async Task<IActionResult> MeusSeguros()
    {
        try
        {
            var cliente = await Cliente();
            // Item 11.4c: filtro pela conta e adocao dos contratos antigos em SegurosClienteService.
            // Cobranca mensal (26/09): gera a mensalidade que venceu; situacao e mensalidades de
            // cada contrato vem logo abaixo, so da propria conta.
            await PagamentosService.ReconciliarAsync(db);
            var meus = await SegurosClienteService.MeusAsync(db, cliente);
            var mensalidades = (await db.Pagamentos.AsNoTracking()
                    .Where(p => p.Origem == PagamentosService.OrigemSeguro && p.ClienteId == cliente.Id).ToListAsync())
                .ToLookup(p => p.OrigemId);
            var agora = DateTime.UtcNow;
            return OkApi(meus.Select(x => new
            {
                x.Seguro.Id,
                x.Seguro.PlanoSeguroId,
                x.Seguro.NomePlano,
                x.Seguro.NomePet,
                x.Seguro.PetId,
                x.Seguro.Observacao,
                x.Seguro.Status,
                CriadoEm = x.Seguro.CriadoEm.ToString("O"),
                x.Seguro.Valor,
                x.Seguro.MetodoPagamento,
                x.Seguro.PagamentoStatus,
                x.Seguro.CartaoFinal,
                DataCancelamento = x.Seguro.DataCancelamento.HasValue ? x.Seguro.DataCancelamento.Value.ToString("O") : null,
                // O botao "Cancelar seguro" so existe para contrato que ainda esta valendo.
                podeCancelar = SegurosClienteService.PodeCancelar(x.Seguro),
                cobranca = MensalidadesSeguro.Resumo(x.Seguro, mensalidades[x.Seguro.Id], agora),
                // Detalhes do plano vem do catalogo: se o admin corrigir a
                // cobertura, o cliente ve a versao corrigida.
                valorMensal = x.Plano?.ValorMensal ?? 0m,
                coberturas = x.Plano?.Coberturas ?? "",
                beneficios = x.Plano?.Beneficios ?? "",
                condicoes = x.Plano?.Condicoes ?? "",
                planoAtivo = x.Plano?.Ativo ?? false
            }));
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>
    /// Fecha a contratacao de um plano para um pet da propria conta.
    ///
    /// A contratacao so acontece neste POST, ou seja, depois que o cliente
    /// passou pelas etapas da tela (plano, pet, dados, pagamento e resumo).
    /// Tudo o que o contrato precisa e resolvido aqui no servidor:
    ///   - o cliente vem da sessao, nunca de um id mandado pelo navegador;
    ///   - o pet precisa ser comprovadamente desta conta;
    ///   - o valor vem do catalogo, nao do corpo da requisicao.
    ///
    /// PAGAMENTO: o projeto nao tem gateway. Entao nada e "aprovado" aqui.
    /// Grava-se o metodo escolhido e o pagamento nasce Pendente, para a equipe
    /// confirmar no atendimento. Do cartao chegam no maximo os quatro ultimos
    /// digitos; numero completo e CVV nao sao recebidos nem gravados.
    /// </summary>
    [HttpPost("seguros")]
    public async Task<IActionResult> ContratarSeguro([FromBody] SeguroContratacaoRequest request)
    {
        try
        {
            var cliente = await Cliente();
            await ExigirEmailConfirmadoAsync(cliente, "contratar o seguro");   // Seguranca (30/10)
            // Item 11.4c: plano do catalogo, pet da conta, forma de pagamento e cartao em SegurosClienteService.
            var solicitacao = await SegurosClienteService.ContratarAsync(db, cliente,
                request.PlanoId, request.PetId, request.MetodoPagamento, request.CartaoFinal, request.Observacao);
            await realtime.NotificarAsync("seguros", "solicitado", new { solicitacao.Id, solicitacao.NomePlano });
            await Evento("seguro", "Seguro contratado", cliente, solicitacao.Id, $"{solicitacao.NomePlano} · {solicitacao.NomePet} · {solicitacao.MetodoPagamento}");
            return OkApi(new
            {
                solicitacao.Id,
                solicitacao.NomePlano,
                solicitacao.NomePet,
                solicitacao.Status,
                solicitacao.Valor,
                solicitacao.MetodoPagamento,
                solicitacao.PagamentoStatus,
                solicitacao.CartaoFinal,
                message = "Contratacao registrada. O pagamento fica como pendente ate a equipe LanePets confirmar."
            });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>
    /// Cancela um seguro da PROPRIA conta.
    ///
    /// O registro nao e apagado: o Status vira "Cancelada" e a data do
    /// cancelamento e gravada, entao o historico da contratacao continua
    /// inteiro no banco e o painel administrativo ve a mudanca sem precisar
    /// criar nada a mao.
    ///
    /// A dona do contrato e checada contra o cliente da sessao. Um id de
    /// contrato de outra pessoa simplesmente nao e encontrado por esta
    /// consulta, entao nao ha o que cancelar.
    /// </summary>
    [HttpPost("seguros/{id}/cancelar")]
    public async Task<IActionResult> CancelarSeguro(string id)
    {
        try
        {
            var cliente = await Cliente();
            // Item 11.4c: regra do cancelamento (e do pagamento) em SegurosClienteService.
            var seguro = await SegurosClienteService.CancelarAsync(db, cliente.Id, id);
            await realtime.NotificarAsync("seguros", "cancelado", new { seguro.Id, seguro.NomePlano, seguro.NomeCliente });
            await Evento("seguro", "Seguro cancelado pelo cliente", cliente, seguro.Id, seguro.NomePlano, "aviso");
            return OkApi(new
            {
                seguro.Id,
                seguro.Status,
                DataCancelamento = seguro.DataCancelamento?.ToString("O"),
                message = "Seguro cancelado."
            });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>Avaliacoes enviadas pelo proprio cliente, com o status da moderacao.</summary>
    [HttpGet("avaliacoes")]
    public async Task<IActionResult> MinhasAvaliacoes()
    {
        try
        {
            var cliente = await Cliente();
            return OkApi(await AvaliacoesService.DoClienteAsync(db, cliente.Id));   // item 11.4c
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>Envia uma avaliacao ja vinculada a conta (segue para a mesma moderacao do site).
    /// Desde 26/09 e o UNICO caminho para avaliar: o botao do site tambem chama esta rota.</summary>
    [HttpPost("avaliacoes")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> CriarAvaliacao([FromBody] AvaliacaoRequest request)
    {
        try
        {
            var cliente = await Cliente();
            // Item 11.4c: validacao e gravacao em AvaliacoesService.
            var depoimento = await AvaliacoesService.CriarDoClienteAsync(db, cliente, request.PetId, request.Avaliacao, request.Comentario);
            await realtime.NotificarAsync("avaliacoes", "criada", new { depoimento.Id, depoimento.NomeCliente });
            await Evento("avaliacao", "Avaliação enviada", cliente, depoimento.Id, $"{depoimento.NomePet} · {depoimento.Avaliacao} estrela(s) · aguardando moderação");
            return OkApi(new { depoimento.Id, depoimento.Status, message = "Avaliacao enviada! Ela aparece no site assim que a equipe aprovar." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }
    [HttpGet("catalogo")]
    public async Task<IActionResult> Catalogo() => OkApi(new
    {
        servicos = await db.Servicos.AsNoTracking().OrderBy(s => s.Nome).ToListAsync(),
        // O cliente recebe so o que a tela dele precisa. Antes ia a entidade
        // Produto inteira, com ValorCompra e EstoqueMinimo — o preco de custo e
        // o ponto de reposicao do petshop, que sao numeros internos e nao tem
        // por que trafegar para a area do cliente.
        produtos = (await db.Produtos.AsNoTracking().OrderBy(p => p.Nome).ToListAsync())
            // Item 6: so produto visivel na loja, com descricao e foto.
            .Where(p => p.VisivelLoja)
            .Select(p => new { p.Id, p.Nome, p.Categoria, p.ValorVenda, p.Estoque, p.ControlaEstoque, p.Descricao, p.FotoUrl }),
        // Item 5: cada unidade leva capacidade e servicos oferecidos ([] = todos),
        // para o wizard filtrar servicos pela unidade escolhida.
        unidades = (await db.Unidades.AsNoTracking().Where(u => u.Ativa).OrderBy(u => u.Nome).ToListAsync())
            .Select(u => new { u.Id, u.Nome, u.Endereco, u.Telefone, u.HorarioFuncionamento, u.Ativa, capacidade = UnidadesRegras.CapacidadeDe(u), servicos = UnidadesRegras.Servicos(u), u.ConfirmacaoAutomatica })
    });
    [HttpGet("horarios")]
    public async Task<IActionResult> Horarios([FromQuery] string unidade, [FromQuery] string data)
    {
        try
        {
            // Item 11.4: grade e capacidade da unidade em AgendamentosClienteService.
            return OkApi(await AgendamentosClienteService.HorariosLivresAsync(db, unidade, data));
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }
    [HttpPost("agendamentos")]
    public async Task<IActionResult> Agendar([FromBody] AgendamentoRequest request)
    {
        try
        {
            var cliente = await Cliente();
            await ExigirEmailConfirmadoAsync(cliente, "agendar");   // Seguranca (30/10)
            // Item 11.4: validacao (pet da conta, unidade, servico, capacidade) e gravacao em AgendamentosClienteService.
            var (appointment, servicos) = await AgendamentosClienteService.CriarAsync(db, cliente, new(
                request.PetId, request.ServicoId, request.Unidade, request.Data, request.Horario,
                request.Transporte, request.FormaPagamento, request.Observacao, request.ServicoIds));
            await realtime.NotificarAsync("agendamentos", "criado", new { appointment.Id, appointment.Dono, appointment.DataHora });
            var automatico = appointment.Status == StatusAgendamento.Confirmado;
            await Evento("agendamento", automatico ? "Agendamento criado e confirmado automaticamente" : "Agendamento criado pelo cliente", cliente, appointment.Id, $"{appointment.Pet} · {string.Join(" + ", servicos.Select(s => s.Nome))} · {appointment.DataHora} · {Normalizador.NomeUnidade(appointment.Unidade)}");
            await AvisosClienteService.AgendamentoRecebidoAsync(db, email, config, appointment);   // 28/09: comprovante por e-mail
            // Gravado com o id da unidade; a tela do cliente recebe o nome (ParaExibir). Solto do
            // rastreamento antes, para a troca de exibicao nunca voltar para o banco.
            db.Entry(appointment).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
            return OkApi(AgendamentosClienteService.ParaExibir(appointment));
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }
    /// <summary>
    /// Pedido da loja. Alem de gravar o pedido, da baixa no estoque do produto
    /// na mesma transacao: os dois vivem no mesmo SaveChangesAsync, entao ou as
    /// duas coisas acontecem ou nenhuma acontece.
    /// </summary>
    [HttpPost("pedidos")]
    public async Task<IActionResult> CriarPedido([FromBody] PedidoRequest request)
    {
        try
        {
            var cliente = await Cliente();
            await ExigirEmailConfirmadoAsync(cliente, "fazer pedidos");   // Seguranca (30/10)
            // Item 11.4: validacao, baixa no livro de estoque e pagamento em PedidosService.
            var (pedido, produto, retirada, alerta) = await PedidosService.CriarDoClienteAsync(db, cliente,
                request.ProdutoId, request.Quantidade, request.FormaPagamento, request.Unidade);
            if (alerta is not null) await AlertarEstoqueAsync(alerta);
            await realtime.NotificarAsync("pedidos", "criado", new { pedido.Id, pedido.ProdutoNome, pedido.Quantidade, estoqueRestante = produto.ControlaEstoque ? produto.Estoque : (int?)null });
            await Evento("pedido", "Pedido criado", cliente, pedido.Id, $"{pedido.Quantidade}× {pedido.ProdutoNome} · {pedido.Total:C} · {pedido.FormaPagamento} · retirada em {retirada.Nome}");
            return OkApi(new { pedido.Id, pedido.ProdutoId, pedido.ProdutoNome, pedido.Quantidade, pedido.Total, pedido.FormaPagamento, pedido.Status, pedido.CriadoEm, pedido.Unidade, unidadeNome = retirada.Nome, estoqueRestante = produto.ControlaEstoque ? produto.Estoque : (int?)null });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }
    /// <summary>
    /// 29/09: sacola da loja — varios produtos numa confirmacao so (um pedido por produto, gravados juntos ou nenhum).
    /// Corpo: <c>{ itens: [{ produtoId, quantidade }], formaPagamento, unidade }</c>.
    /// </summary>
    [HttpPost("pedidos/lote")]
    public async Task<IActionResult> CriarPedidosEmLote([FromBody] PedidoLoteRequest request)
    {
        try
        {
            var cliente = await Cliente();
            await ExigirEmailConfirmadoAsync(cliente, "fazer pedidos");   // Seguranca (30/10)
            var criados = await PedidosService.CriarVariosDoClienteAsync(db, cliente,
                (request.Itens ?? []).Select(i => new PedidosService.ItemSacola(i.ProdutoId, i.Quantidade)).ToList(),
                request.FormaPagamento, request.Unidade);
            foreach (var (pedido, produto, retirada, alerta) in criados)
            {
                if (alerta is not null) await AlertarEstoqueAsync(alerta);
                await realtime.NotificarAsync("pedidos", "criado", new { pedido.Id, pedido.ProdutoNome, pedido.Quantidade, estoqueRestante = produto.ControlaEstoque ? produto.Estoque : (int?)null });
                await Evento("pedido", "Pedido criado", cliente, pedido.Id, $"{pedido.Quantidade}× {pedido.ProdutoNome} · {pedido.Total:C} · {pedido.FormaPagamento} · retirada em {retirada.Nome} · sacola com {criados.Count} produto(s)");
            }
            return OkApi(new
            {
                total = criados.Sum(c => c.Pedido.Total),
                unidadeNome = criados[0].Retirada.Nome,
                pedidos = criados.Select(c => new { c.Pedido.Id, c.Pedido.ProdutoId, c.Pedido.ProdutoNome, c.Pedido.Quantidade, c.Pedido.Total, c.Pedido.Status })
            });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    // -----------------------------------------------------------------------
    // CONFIRMACAO DE E-MAIL (Seguranca, 30/10) — regra em ConfirmacaoEmailService.
    // -----------------------------------------------------------------------

    /// <summary>Confirma o e-mail da conta com o codigo de 6 digitos.</summary>
    [HttpPost("conta/email/confirmar")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> ConfirmarEmail([FromBody] ConfirmarEmailRequest request)
    {
        try
        {
            var cliente = await Cliente();
            var usuario = await db.UsuariosClientes.FirstOrDefaultAsync(u => u.ClienteId == cliente.Id) ?? throw new UnauthorizedAccessException("Cliente não localizado.");
            var conta = "confirmar-email:" + usuario.Id;
            tentativas.Conferir(conta, Ip());
            if (!usuario.EmailPendente) return OkApi(new { emailPendente = false, message = "Seu e-mail já está confirmado." });
            try
            {
                await ConfirmacaoEmailService.ConfirmarAsync(db, usuario, request.Codigo, DateTime.UtcNow,
                    motivo => Evento("seguranca", "Confirmação de e-mail recusada", cliente, cliente.Id, motivo, "aviso", usuario.Email));
            }
            catch (Exception ex) when (ex.GetType() == typeof(Exception)) { await Errou(conta, usuario.Email); throw; }
            tentativas.Acertou(conta);
            await Evento("seguranca", "E-mail confirmado", cliente, cliente.Id, "Pelo código enviado por e-mail.", autor: usuario.Email);
            return OkApi(new { emailPendente = false, message = "E-mail confirmado! Agendamentos, loja e Seguro Pet liberados." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>Manda um codigo novo de confirmacao (ate 3 por hora; os anteriores deixam de valer).</summary>
    [HttpPost("conta/email/reenviar")] [EnableRateLimiting("sensivel")]
    public async Task<IActionResult> ReenviarConfirmacao()
    {
        try
        {
            var cliente = await Cliente();
            var usuario = await db.UsuariosClientes.AsNoTracking().FirstOrDefaultAsync(u => u.ClienteId == cliente.Id) ?? throw new UnauthorizedAccessException("Cliente não localizado.");
            if (!ConfirmacaoEmailService.Pendente(usuario, config)) return OkApi(new { emailPendente = false, message = "Seu e-mail já está confirmado." });
            if (!await EnviarCodigoConfirmacaoAsync(cliente, "novo pedido"))
                throw new Exception($"Você já pediu {ConfirmacaoEmailService.MaxPedidosPorHora} códigos na última hora. Use o último código recebido ou aguarde um pouco.");
            return OkApi(new { emailPendente = true, message = $"Enviamos um novo código para {usuario.Email}. Ele vale por {ConfirmacaoEmailService.HorasValidade} horas." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    /// <summary>Gera o codigo, manda o e-mail e registra o evento (nunca o codigo). false = limite por hora.</summary>
    private async Task<bool> EnviarCodigoConfirmacaoAsync(Cliente cliente, string motivo)
    {
        var usuario = await db.UsuariosClientes.FirstOrDefaultAsync(u => u.ClienteId == cliente.Id);
        if (usuario is null) return false;
        var codigo = await ConfirmacaoEmailService.GerarAsync(db, usuario, DateTime.UtcNow);
        if (codigo is null)
        {
            await Evento("seguranca", "Código de confirmação de e-mail recusado", cliente, cliente.Id, $"Limite de {ConfirmacaoEmailService.MaxPedidosPorHora} pedidos por hora.", "aviso", usuario.Email);
            return false;
        }
        var enviado = await email.EnviarAsync(usuario.Email, "LanePets · confirme o seu e-mail", ConfirmacaoEmailService.TextoEmail(cliente.Nome, codigo));
        await Evento("seguranca", enviado ? "Código de confirmação de e-mail enviado" : "Falha ao enviar código de confirmação de e-mail", cliente, cliente.Id,
            enviado ? $"Para {usuario.Email} ({motivo})." : "Envio de e-mail falhou; ver log do servidor.", enviado ? "info" : "erro", usuario.Email);
        return true;
    }

    /// <summary>Agendar / pedir / contratar: com a confirmacao ligada, o e-mail precisa estar confirmado.</summary>
    private async Task ExigirEmailConfirmadoAsync(Cliente cliente, string paraQue)
    {
        if (!ConfirmacaoEmailService.Ligada(config)) return;
        ConfirmacaoEmailService.Exigir(await db.UsuariosClientes.AsNoTracking().FirstOrDefaultAsync(u => u.ClienteId == cliente.Id), config, paraQue);
    }

    /// <summary>Seguranca (30/10): "Sair dos outros aparelhos" — encerra as outras sessoes desta conta.</summary>
    [HttpPost("sessoes/encerrar")]
    public async Task<IActionResult> EncerrarOutrasSessoes()
    {
        try
        {
            var cliente = await Cliente();
            var n = sessions.EncerrarSessoesDoCliente(cliente.Id, Token());
            await Evento("seguranca", "Outras sessões encerradas pelo cliente", cliente, cliente.Id, $"{n} sessão(ões) encerrada(s).");
            return OkApi(new { encerradas = n, message = n == 0 ? "Nenhum outro aparelho estava conectado." : $"{n} outro{(n == 1 ? "" : "s")} aparelho{(n == 1 ? "" : "s")} desconectado{(n == 1 ? "" : "s")}." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    private string Token() => Request.Headers["X-LanePets-Client"].FirstOrDefault() ?? "";
    private async Task<Cliente> Cliente() { var session = sessions.RequireClient(Token()); return await db.Clientes.FindAsync(session.AdminToken) ?? throw new UnauthorizedAccessException("Cliente não localizado."); }
    public record CadastroRequest(string? Nome, string? Email, string? Senha, string? Telefone, string? Endereco, string? Pet, string? Tipo, string? Raca);
    public record LoginRequest(string? Email, string? Senha);
    public record ConfirmarEmailRequest(string? Codigo);
    public record GoogleLoginRequest(string? Credential, string? Senha);
    public record EsqueciSenhaRequest(string? Email);
    public record AvisosRequest(bool Receber);
    public record RedefinirSenhaRequest(string? Email, string? Codigo, string? NovaSenha, string? ConfirmarSenha);
    public record AgendamentoRequest(string PetId, string? ServicoId, string Unidade, string Data, string Horario, string? Transporte, string? FormaPagamento, string? Observacao, string[]? ServicoIds = null);   // 29/09: ServicoIds = varios servicos
    /// <summary>
    /// Itens 6/7: o cliente cancela o proprio pedido enquanto ele esta
    /// Pendente. O estoque baixado volta pelo livro de estoque.
    /// </summary>
    [HttpPost("pedidos/{id}/cancelar")]
    public async Task<IActionResult> CancelarPedido(string id)
    {
        try
        {
            var cliente = await Cliente();
            // Item 11.4: regra (so Pendente, devolucao ao estoque, pagamento) em PedidosService.
            var (pedido, devolvido) = await PedidosService.CancelarDoClienteAsync(db, cliente, id);
            await realtime.NotificarAsync("pedidos", "cancelado", new { pedido.Id });
            await Evento("pedido", "Pedido cancelado pelo cliente", cliente, pedido.Id,
                $"{pedido.Quantidade}× {pedido.ProdutoNome}" + (devolvido > 0 ? $" · {devolvido} unidade(s) devolvida(s) ao estoque" : ""), "aviso");
            return OkApi(new { pedido.Id, pedido.Status, devolvido, message = "Pedido cancelado." });
        }
        catch (Exception ex) { return ErrorApi(ex); }
    }

    private Task AlertarEstoqueAsync(EstoqueService.Alerta a) =>
        eventos.RegistrarAsync(new("estoque", a.Zerado ? "Produto sem estoque" : "Estoque baixo", "aviso", "sistema", "", "",
            a.ProdutoId, $"{a.ProdutoNome}: saldo {a.Saldo} (mínimo {a.Minimo})."), HttpContext);

    public record PedidoRequest(string ProdutoId, int Quantidade, string? FormaPagamento, string? Unidade = null);
    public record ItemPedidoRequest(string? ProdutoId, int Quantidade);
    public record PedidoLoteRequest(ItemPedidoRequest[]? Itens, string? FormaPagamento, string? Unidade);   // 29/09: sacola
    public record PerfilRequest(string? Nome, string? Telefone, string? Endereco);
    public record AlterarEmailRequest(string? NovoEmail, string? SenhaAtual);
    public record AlterarSenhaRequest(string? SenhaAtual, string? NovaSenha, string? ConfirmarSenha);
    /// <summary>
    /// A ficha que a tela envia. Note o que NAO esta aqui: id do cliente. O
    /// vinculo do pet com a conta nunca chega pelo corpo da requisicao.
    /// </summary>
    /// <summary>
    /// RemoverFoto e um pedido explicito de remocao da foto atual. FotoUrl
    /// vazio/ausente sozinho NUNCA remove uma foto ja salva -- ver
    /// PetFicha.ResolverFoto.
    /// </summary>
    public record PetRequest(
        string? Nome, string? Tipo, string? Raca, string? Sexo, string? DataNascimento,
        string? Peso, string? Cor, string? Porte, string? FotoUrl,
        string? Observacoes, string? NecessidadesEspeciais, string? InfoAtendimento,
        bool RemoverFoto = false)
    {
        public PetFicha.FichaEntrada ParaFicha() => new(
            Nome, Tipo, Raca, Sexo, DataNascimento, Peso, Cor, Porte, FotoUrl,
            Observacoes, NecessidadesEspeciais, InfoAtendimento, RemoverFoto);
    }
    public record AvaliacaoRequest(string? PetId, int Avaliacao, string? Comentario);
    public record SeguroContratacaoRequest(string PlanoId, string? PetId, string? MetodoPagamento, string? CartaoFinal, string? Observacao);
}
