-- LanePets - criacao do banco SQLite (schema completo, igual ao EnsureCreated do EF Core)
-- Gerado a partir de Models/Entities.cs e Data/LanePetsDbContext.cs.
-- Os dados de catalogo (produtos, servicos, unidades, planos de seguro) e o
-- administrador inicial sao inseridos pelo proprio app na primeira execucao.
PRAGMA journal_mode=WAL;

BEGIN;

CREATE TABLE "Pets" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Pets" PRIMARY KEY,
    "Dono" TEXT NOT NULL,
    "PetNome" TEXT NOT NULL,
    "Tipo" TEXT NOT NULL,
    "Raca" TEXT NOT NULL,
    "Telefone" TEXT NOT NULL,
    "Endereco" TEXT NOT NULL,
    "PacoteJson" TEXT NOT NULL,
    "Unidade" TEXT NOT NULL,
    "ClienteId" TEXT NOT NULL,
    "Sexo" TEXT NOT NULL,
    "DataNascimento" TEXT NOT NULL,
    "Peso" TEXT NOT NULL,
    "Cor" TEXT NOT NULL,
    "Porte" TEXT NOT NULL,
    "FotoUrl" TEXT NOT NULL,
    "Observacoes" TEXT NOT NULL,
    "NecessidadesEspeciais" TEXT NOT NULL,
    "InfoAtendimento" TEXT NOT NULL
);

CREATE TABLE "Clientes" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Clientes" PRIMARY KEY,
    "Nome" TEXT NOT NULL,
    "Telefone" TEXT NOT NULL,
    "Endereco" TEXT NOT NULL,
    "Observacoes" TEXT NOT NULL,
    "Origem" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "ReceberAvisos" INTEGER NOT NULL
);

CREATE TABLE "Agendamentos" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Agendamentos" PRIMARY KEY,
    "Pet" TEXT NOT NULL,
    "Dono" TEXT NOT NULL,
    "Telefone" TEXT NOT NULL,
    "DataHora" TEXT NOT NULL,
    "ServicosJson" TEXT NOT NULL,
    "Total" TEXT NOT NULL,
    "Transporte" TEXT NOT NULL,
    "ValorTransporte" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "PagamentoStatus" TEXT NOT NULL,
    "FormaPagamento" TEXT NOT NULL,
    "Obs" TEXT NOT NULL,
    "Unidade" TEXT NOT NULL,
    "ClienteId" TEXT NOT NULL,
    "PetId" TEXT NOT NULL,
    "ResponsavelId" TEXT NOT NULL,
    "ResponsavelNome" TEXT NOT NULL,
    "LembreteEnviadoEm" TEXT NULL
);

CREATE TABLE "Servicos" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Servicos" PRIMARY KEY,
    "Nome" TEXT NOT NULL,
    "Preco" TEXT NOT NULL,
    "Porte" TEXT NOT NULL,
    "AdicionaisJson" TEXT NOT NULL,
    "Pacote" TEXT NOT NULL,
    "Adicional" TEXT NOT NULL
);

CREATE TABLE "Produtos" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Produtos" PRIMARY KEY,
    "Codigo" TEXT NOT NULL,
    "Nome" TEXT NOT NULL,
    "Categoria" TEXT NOT NULL,
    "ValorCompra" TEXT NOT NULL,
    "ValorVenda" TEXT NOT NULL,
    "Estoque" INTEGER NOT NULL,
    "EstoqueMinimo" INTEGER NOT NULL,
    "ControlaEstoque" INTEGER NOT NULL,
    "Descricao" TEXT NOT NULL,
    "FotoUrl" TEXT NOT NULL,
    "VisivelLoja" INTEGER NOT NULL
);

CREATE TABLE "EntradasESaidas" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_EntradasESaidas" PRIMARY KEY,
    "Data" TEXT NOT NULL,
    "Descricao" TEXT NOT NULL,
    "Tipo" TEXT NOT NULL,
    "Valor" TEXT NOT NULL,
    "Unidade" TEXT NOT NULL,
    "Origem" TEXT NOT NULL
);

CREATE TABLE "Pacotes" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Pacotes" PRIMARY KEY,
    "PetId" TEXT NOT NULL,
    "Cliente" TEXT NOT NULL,
    "Tipo" TEXT NOT NULL,
    "Quantidade" INTEGER NOT NULL,
    "Utilizados" INTEGER NOT NULL,
    "Restantes" INTEGER NOT NULL,
    "DataInicio" TEXT NOT NULL,
    "DataFim" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "Unidade" TEXT NOT NULL
);

CREATE TABLE "Configuracoes" (
    "Chave" TEXT NOT NULL CONSTRAINT "PK_Configuracoes" PRIMARY KEY,
    "Valor" TEXT NOT NULL,
    "Descricao" TEXT NOT NULL
);

CREATE TABLE "Auditorias" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Auditorias" PRIMARY KEY,
    "DataHora" TEXT NOT NULL,
    "Acao" TEXT NOT NULL,
    "Entidade" TEXT NOT NULL,
    "RegistroId" TEXT NOT NULL,
    "Detalhes" TEXT NOT NULL
);

CREATE TABLE "AuditoriasMigracao" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_AuditoriasMigracao" PRIMARY KEY,
    "DataHora" TEXT NOT NULL,
    "Tipo" TEXT NOT NULL,
    "Entidade" TEXT NOT NULL,
    "RegistroId" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "Descricao" TEXT NOT NULL,
    "ValorOriginal" TEXT NOT NULL,
    "ValorSugerido" TEXT NOT NULL
);

CREATE TABLE "Reconciliacoes" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Reconciliacoes" PRIMARY KEY,
    "DataHora" TEXT NOT NULL,
    "AgendamentoId" TEXT NOT NULL,
    "DonoHistorico" TEXT NOT NULL,
    "PetHistorico" TEXT NOT NULL,
    "TelefoneHistorico" TEXT NOT NULL,
    "Classificacao" TEXT NOT NULL,
    "Pontuacao" INTEGER NOT NULL,
    "CandidatoPetId" TEXT NOT NULL,
    "CandidatoDono" TEXT NOT NULL,
    "CandidatoPet" TEXT NOT NULL,
    "CandidatoTelefone" TEXT NOT NULL,
    "CandidatoClienteId" TEXT NOT NULL,
    "Motivo" TEXT NOT NULL,
    "SegundoCandidato" TEXT NOT NULL,
    "AcaoRecomendada" TEXT NOT NULL,
    "Observacao" TEXT NOT NULL,
    "Status" TEXT NOT NULL
);

CREATE TABLE "Depoimentos" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Depoimentos" PRIMARY KEY,
    "ClienteId" TEXT NOT NULL,
    "NomeCliente" TEXT NOT NULL,
    "NomePet" TEXT NOT NULL,
    "Telefone" TEXT NOT NULL,
    "Avaliacao" INTEGER NOT NULL,
    "Comentario" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "CriadoEm" TEXT NOT NULL
);

CREATE TABLE "PlanosSeguro" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PlanosSeguro" PRIMARY KEY,
    "Nome" TEXT NOT NULL,
    "Descricao" TEXT NOT NULL,
    "Coberturas" TEXT NOT NULL,
    "Beneficios" TEXT NOT NULL,
    "Condicoes" TEXT NOT NULL,
    "ValorMensal" TEXT NOT NULL,
    "Ativo" INTEGER NOT NULL
);

CREATE TABLE "SolicitacoesSeguro" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_SolicitacoesSeguro" PRIMARY KEY,
    "PlanoSeguroId" TEXT NOT NULL,
    "NomePlano" TEXT NOT NULL,
    "ClienteId" TEXT NOT NULL,
    "PetId" TEXT NOT NULL,
    "NomeCliente" TEXT NOT NULL,
    "Telefone" TEXT NOT NULL,
    "NomePet" TEXT NOT NULL,
    "Observacao" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "CriadoEm" TEXT NOT NULL,
    "Valor" TEXT NOT NULL,
    "MetodoPagamento" TEXT NOT NULL,
    "PagamentoStatus" TEXT NOT NULL,
    "CartaoFinal" TEXT NOT NULL,
    "DataCancelamento" TEXT NULL
);

CREATE TABLE "UsuariosClientes" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_UsuariosClientes" PRIMARY KEY,
    "ClienteId" TEXT NOT NULL,
    "Email" TEXT NOT NULL,
    "SenhaHash" TEXT NOT NULL,
    "SenhaSalt" TEXT NOT NULL,
    "CriadoEm" TEXT NOT NULL,
    "GoogleSub" TEXT NOT NULL
);

CREATE TABLE "UsuariosAdministradores" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_UsuariosAdministradores" PRIMARY KEY,
    "Email" TEXT NOT NULL,
    "SenhaHash" TEXT NOT NULL,
    "SenhaSalt" TEXT NOT NULL,
    "Ativo" INTEGER NOT NULL,
    "CriadoEm" TEXT NOT NULL,
    "Nome" TEXT NOT NULL,
    "Telefone" TEXT NOT NULL,
    "Perfil" TEXT NOT NULL,
    "AcessoTotal" INTEGER NOT NULL,
    "UltimoAcesso" TEXT NULL,
    "Unidade" TEXT NOT NULL
);

CREATE TABLE "Unidades" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Unidades" PRIMARY KEY,
    "Nome" TEXT NOT NULL,
    "Endereco" TEXT NOT NULL,
    "Telefone" TEXT NOT NULL,
    "HorarioFuncionamento" TEXT NOT NULL,
    "Ativa" INTEGER NOT NULL,
    "Capacidade" INTEGER NOT NULL,
    "ServicosJson" TEXT NOT NULL,
    "ConfirmacaoAutomatica" INTEGER NOT NULL
);

CREATE TABLE "Pedidos" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Pedidos" PRIMARY KEY,
    "ClienteId" TEXT NOT NULL,
    "ProdutoId" TEXT NOT NULL,
    "ProdutoNome" TEXT NOT NULL,
    "Quantidade" INTEGER NOT NULL,
    "Total" TEXT NOT NULL,
    "FormaPagamento" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "CriadoEm" TEXT NOT NULL,
    "Unidade" TEXT NOT NULL
);

CREATE TABLE "UsuariosAdminPermissoes" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_UsuariosAdminPermissoes" PRIMARY KEY,
    "UsuarioAdminId" TEXT NOT NULL,
    "Modulo" TEXT NOT NULL,
    "PodeVisualizar" INTEGER NOT NULL,
    "PodeCriar" INTEGER NOT NULL,
    "PodeEditar" INTEGER NOT NULL,
    "PodeExcluir" INTEGER NOT NULL
);

CREATE TABLE "AuditoriasAdmin" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_AuditoriasAdmin" PRIMARY KEY,
    "DataHora" TEXT NOT NULL,
    "AutorId" TEXT NOT NULL,
    "AutorEmail" TEXT NOT NULL,
    "Acao" TEXT NOT NULL,
    "AlvoId" TEXT NOT NULL,
    "AlvoEmail" TEXT NOT NULL,
    "Detalhes" TEXT NOT NULL
);

CREATE TABLE "EventosLog" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_EventosLog" PRIMARY KEY,
    "DataHora" TEXT NOT NULL,
    "Nivel" TEXT NOT NULL,
    "Categoria" TEXT NOT NULL,
    "Acao" TEXT NOT NULL,
    "Origem" TEXT NOT NULL,
    "AutorId" TEXT NOT NULL,
    "Autor" TEXT NOT NULL,
    "AlvoId" TEXT NOT NULL,
    "Detalhes" TEXT NOT NULL,
    "Ip" TEXT NOT NULL,
    "Referencia" TEXT NOT NULL
);

CREATE TABLE "MovimentacoesEstoque" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_MovimentacoesEstoque" PRIMARY KEY,
    "DataHora" TEXT NOT NULL,
    "ProdutoId" TEXT NOT NULL,
    "ProdutoNome" TEXT NOT NULL,
    "Tipo" TEXT NOT NULL,
    "Quantidade" INTEGER NOT NULL,
    "SaldoAnterior" INTEGER NOT NULL,
    "SaldoNovo" INTEGER NOT NULL,
    "Motivo" TEXT NOT NULL,
    "PedidoId" TEXT NOT NULL,
    "Origem" TEXT NOT NULL,
    "AutorId" TEXT NOT NULL,
    "Autor" TEXT NOT NULL
);

CREATE TABLE "Pagamentos" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Pagamentos" PRIMARY KEY,
    "Origem" TEXT NOT NULL,
    "OrigemId" TEXT NOT NULL,
    "ClienteId" TEXT NOT NULL,
    "Cliente" TEXT NOT NULL,
    "Descricao" TEXT NOT NULL,
    "Valor" TEXT NOT NULL,
    "Forma" TEXT NOT NULL,
    "Status" TEXT NOT NULL,
    "ReembolsoPendente" INTEGER NOT NULL,
    "Unidade" TEXT NOT NULL,
    "DataReferencia" TEXT NOT NULL,
    "Competencia" TEXT NOT NULL,
    "CriadoEm" TEXT NOT NULL,
    "AtualizadoEm" TEXT NOT NULL,
    "AtualizadoPor" TEXT NOT NULL,
    "Observacao" TEXT NOT NULL
);

CREATE TABLE "RecuperacoesSenha" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_RecuperacoesSenha" PRIMARY KEY,
    "UsuarioClienteId" TEXT NOT NULL,
    "ClienteId" TEXT NOT NULL,
    "UsuarioAdminId" TEXT NOT NULL,
    "CodigoHash" TEXT NOT NULL,
    "CriadoEm" TEXT NOT NULL,
    "ExpiraEm" TEXT NOT NULL,
    "UsadoEm" TEXT NULL,
    "Tentativas" INTEGER NOT NULL
);

CREATE TABLE "ResgatesFidelidade" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ResgatesFidelidade" PRIMARY KEY,
    "ClienteId" TEXT NOT NULL,
    "CriadoEm" TEXT NOT NULL,
    "Selos" INTEGER NOT NULL,
    "Premio" TEXT NOT NULL,
    "AutorId" TEXT NOT NULL,
    "Autor" TEXT NOT NULL
);


-- Indices (Services/BancoService.cs e SeedService.cs)
CREATE INDEX IF NOT EXISTS "IX_Pets_ClienteId" ON "Pets" ("ClienteId");
CREATE INDEX IF NOT EXISTS "IX_Agendamentos_ClienteId" ON "Agendamentos" ("ClienteId");
CREATE INDEX IF NOT EXISTS "IX_Agendamentos_PetId" ON "Agendamentos" ("PetId");
CREATE INDEX IF NOT EXISTS "IX_Agendamentos_DataHora" ON "Agendamentos" ("DataHora");
CREATE INDEX IF NOT EXISTS "IX_Agendamentos_Unidade_DataHora" ON "Agendamentos" ("Unidade", "DataHora");
CREATE INDEX IF NOT EXISTS "IX_Agendamentos_ResponsavelId" ON "Agendamentos" ("ResponsavelId");
CREATE INDEX IF NOT EXISTS "IX_Pedidos_ClienteId" ON "Pedidos" ("ClienteId");
CREATE INDEX IF NOT EXISTS "IX_Pedidos_ProdutoId" ON "Pedidos" ("ProdutoId");
CREATE INDEX IF NOT EXISTS "IX_Pedidos_Unidade" ON "Pedidos" ("Unidade");
CREATE INDEX IF NOT EXISTS "IX_UsuariosClientes_Email" ON "UsuariosClientes" ("Email");
CREATE INDEX IF NOT EXISTS "IX_UsuariosClientes_ClienteId" ON "UsuariosClientes" ("ClienteId");
CREATE INDEX IF NOT EXISTS "IX_UsuariosAdministradores_Email" ON "UsuariosAdministradores" ("Email");
CREATE INDEX IF NOT EXISTS "IX_UsuariosAdminPermissoes_UsuarioAdminId" ON "UsuariosAdminPermissoes" ("UsuarioAdminId");
CREATE INDEX IF NOT EXISTS "IX_SolicitacoesSeguro_ClienteId" ON "SolicitacoesSeguro" ("ClienteId");
CREATE INDEX IF NOT EXISTS "IX_Depoimentos_ClienteId" ON "Depoimentos" ("ClienteId");
CREATE INDEX IF NOT EXISTS "IX_Depoimentos_Status" ON "Depoimentos" ("Status");
CREATE INDEX IF NOT EXISTS "IX_EntradasESaidas_Data" ON "EntradasESaidas" ("Data");
CREATE INDEX IF NOT EXISTS "IX_Pacotes_PetId" ON "Pacotes" ("PetId");
CREATE INDEX IF NOT EXISTS "IX_EventosLog_DataHora" ON "EventosLog" ("DataHora");
CREATE INDEX IF NOT EXISTS "IX_EventosLog_Categoria" ON "EventosLog" ("Categoria");
CREATE INDEX IF NOT EXISTS "IX_MovimentacoesEstoque_ProdutoId" ON "MovimentacoesEstoque" ("ProdutoId");
CREATE INDEX IF NOT EXISTS "IX_MovimentacoesEstoque_PedidoId" ON "MovimentacoesEstoque" ("PedidoId");
CREATE INDEX IF NOT EXISTS "IX_Pagamentos_ClienteId" ON "Pagamentos" ("ClienteId");
CREATE INDEX IF NOT EXISTS "IX_Pagamentos_Status" ON "Pagamentos" ("Status");
CREATE INDEX IF NOT EXISTS "IX_Produtos_Codigo" ON "Produtos" ("Codigo");
CREATE INDEX IF NOT EXISTS IX_RecuperacoesSenha_Admin ON RecuperacoesSenha (UsuarioAdminId, CriadoEm);
CREATE INDEX IF NOT EXISTS IX_RecuperacoesSenha_Usuario ON RecuperacoesSenha (UsuarioClienteId, CriadoEm);
CREATE INDEX IF NOT EXISTS IX_ResgatesFidelidade_Cliente ON ResgatesFidelidade (ClienteId, CriadoEm);
CREATE INDEX IF NOT EXISTS IX_UsuariosClientes_GoogleSub ON UsuariosClientes (GoogleSub);
CREATE UNIQUE INDEX IF NOT EXISTS IX_Pagamentos_Origem_Competencia ON Pagamentos (Origem, OrigemId, Competencia);
CREATE UNIQUE INDEX IF NOT EXISTS IX_UsuariosAdminPermissoes_Usuario_Modulo ON UsuariosAdminPermissoes (UsuarioAdminId, Modulo);

COMMIT;
