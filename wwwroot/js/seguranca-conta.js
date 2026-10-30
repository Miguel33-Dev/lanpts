/**
 * LanePets — Minha segurança (Seguranca, 30/10).
 *
 * Verificacao em duas etapas da PROPRIA conta do painel. Quem decide tudo e a API (/api/admin/mfa):
 * senha conferida no servidor, segredo gerado e protegido no servidor, codigo conferido no servidor.
 * Esta tela so conduz os passos e mostra o QR code (desenhado aqui com o qrcode-generator, MIT, sem CDN).
 */
(function () {
  const CHAVE_TOKEN = 'lanePetsAuthToken';
  const $ = id => document.getElementById(id);
  const token = () => { try { return sessionStorage.getItem(CHAVE_TOKEN) || ''; } catch (_) { return ''; } };

  /* Mesma ordem do login (admin-login.html): a primeira tela que a conta pode abrir. */
  const DESTINOS = [
    ['dashboard', 'dashboard_financeiro.html'], ['agendamentos', 'agendamentos.html'], ['pedidos', 'pedidos.html'],
    ['clientes', 'clientes.html'], ['pets', 'index.html'], ['produtos', 'Produtos.html'], ['pagamentos', 'entradas_e_saidas.html'],
    ['relatorios', 'relatorio.html'], ['seguros', 'gestao-publica.html'], ['avaliacoes', 'gestao-publica.html'],
    ['usuarios', 'usuarios-admin.html'], ['configuracoes', 'migrar-dados.html']
  ];

  let situacao = null;
  let trocando = false;
  let codigosAtuais = [];
  let acaoConfirma = null;

  async function api(metodo, rota, corpo) {
    const opcoes = { method: metodo, headers: { 'X-LanePets-Admin': token() } };
    if (corpo) { opcoes.headers['Content-Type'] = 'application/json'; opcoes.body = JSON.stringify(corpo); }
    const r = await fetch('/api/admin/mfa' + rota, opcoes);
    const json = await r.json().catch(() => null);
    if (r.status === 401) {
      try { sessionStorage.removeItem(CHAVE_TOKEN); } catch (_) {}
      location.replace('admin-login.html?retorno=' + encodeURIComponent('/seguranca-conta.html'));
      throw new Error('Sessão expirada.');
    }
    if (!r.ok || !json || !json.ok) throw new Error((json && json.error) || 'Não foi possível concluir agora. Tente de novo.');
    return json.data;
  }

  function mostrarErro(id, texto) {
    const el = $(id);
    el.textContent = texto || '';
    el.hidden = !texto;
  }

  function quando(iso) {
    const d = new Date(iso);
    return isNaN(d) ? '' : d.toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
  }

  /* ------------------------------------------------------------------ situacao */

  async function carregar() {
    mostrarErro('erroGeral', '');
    try {
      situacao = await api('GET', '');
    } catch (e) {
      console.error('[LanePets] Falha ao carregar a verificação em duas etapas:', e);
      mostrarErro('erroGeral', e.message);
      return;
    }
    const s = situacao;
    $('dConta').textContent = `${s.email} · ${s.perfilRotulo}`;
    $('escudo').classList.toggle('is-ativo', s.ativo);
    const selo = $('selo');
    selo.className = 'badge ' + (s.ativo ? 'badge-success' : s.obrigatorio ? 'badge-warning' : 'badge-neutral');
    selo.textContent = s.ativo ? 'Ativa' : s.obrigatorio ? 'Obrigatória · desligada' : 'Desligada';
    $('dSituacao').textContent = s.ativo
      ? `Ativa desde ${quando(s.ativadoEm)}${s.obrigatorio ? ' · obrigatória para o seu perfil' : ''}`
      : s.obrigatorio ? 'Desligada — obrigatória para o seu perfil' : 'Desligada — o login pede só a senha';
    $('dCodigos').textContent = s.ativo ? `${s.codigosRestantes} de 10 disponíveis` : '—';
    if (s.ativo && s.codigosRestantes <= 3) $('dCodigos').textContent += ' · gere novos códigos';

    $('avisoObrigatorio').hidden = !s.pendente;
    $('btnAtivar').hidden = s.ativo;
    $('btnCodigos').hidden = !s.ativo;
    $('btnTrocar').hidden = !s.ativo;
    $('btnDesativar').hidden = !s.ativo || s.obrigatorio;

    /* Veio obrigado do login e ainda nao configurou: o fluxo ja abre. */
    if (s.pendente && $('fluxo').hidden) abrirFluxo(false);
  }

  /* ------------------------------------------------------------------ ativar / trocar */

  function passo(n) {
    ['passo1', 'passo2', 'passo3'].forEach((id, i) => { $(id).hidden = i + 1 !== n; });
    document.querySelectorAll('.sc-passos li').forEach(li => {
      const p = Number(li.dataset.passo);
      li.classList.toggle('is-atual', p === n);
      li.classList.toggle('is-feito', p < n);
    });
    const foco = { 1: 'senha1', 2: 'codigoNovo' }[n];
    if (foco) setTimeout(() => $(foco).focus(), 30);
  }

  function abrirFluxo(trocar) {
    trocando = trocar;
    $('confirma').hidden = true;
    $('fluxo').hidden = false;
    $('tituloPasso1').textContent = trocar ? 'Trocar de aparelho: confirme que é você' : 'Confirme a sua senha';
    $('campoCodigoAtual').hidden = !trocar;
    $('passo1').reset();
    $('passo2').reset();
    ['erro1', 'erro2'].forEach(id => mostrarErro(id, ''));
    passo(1);
    $('fluxo').scrollIntoView({ behavior: 'smooth', block: 'start' });
  }

  function fecharPaineis() {
    if (situacao && situacao.pendente) return;   // obrigado: nao ha o que cancelar
    $('fluxo').hidden = true;
    $('confirma').hidden = true;
  }

  function desenharQr(uri) {
    const caixa = $('qr');
    caixa.textContent = '';
    if (typeof window.qrcode !== 'function') { caixa.textContent = 'Use a chave ao lado.'; return; }
    const qr = window.qrcode(0, 'M');
    qr.addData(uri);
    qr.make();
    const img = new Image();
    img.alt = '';
    img.src = qr.createDataURL(6, 2);
    caixa.appendChild(img);
  }

  $('passo1').addEventListener('submit', async e => {
    e.preventDefault();
    mostrarErro('erro1', '');
    const senha = $('senha1').value;
    if (!senha) { mostrarErro('erro1', 'Digite a sua senha do painel.'); return; }
    if (trocando && !$('codigoAtual').value.trim()) { mostrarErro('erro1', 'Digite o código do aplicativo atual.'); return; }
    const botao = $('btnPasso1');
    botao.disabled = true;
    try {
      const d = await api('POST', '/iniciar', { senha, codigo: trocando ? $('codigoAtual').value.trim() : null });
      $('segredo').textContent = d.segredo;
      $('qrConta').textContent = d.conta;
      desenharQr(d.uri);
      $('senha1').value = '';
      passo(2);
    } catch (erro) {
      mostrarErro('erro1', erro.message);
    } finally { botao.disabled = false; }
  });

  $('codigoNovo').addEventListener('input', e => { e.target.value = e.target.value.replace(/\D/g, '').slice(0, 6); });

  $('passo2').addEventListener('submit', async e => {
    e.preventDefault();
    mostrarErro('erro2', '');
    const codigo = $('codigoNovo').value;
    if (!/^\d{6}$/.test(codigo)) { mostrarErro('erro2', 'O código tem 6 dígitos.'); return; }
    const botao = $('btnPasso2');
    botao.disabled = true;
    try {
      const d = await api('POST', '/ativar', { codigo });
      mostrarCodigos(d.codigos);
      passo(3);
      toast(trocando ? 'Aparelho trocado.' : 'Verificação em duas etapas ativada.');
    } catch (erro) {
      mostrarErro('erro2', erro.message);
      $('codigoNovo').select();
    } finally { botao.disabled = false; }
  });

  function mostrarCodigos(codigos) {
    codigosAtuais = codigos || [];
    const lista = $('listaCodigos');
    lista.textContent = '';
    codigosAtuais.forEach(c => { const li = document.createElement('li'); li.textContent = c; lista.appendChild(li); });
    $('guardei').checked = false;
    $('btnConcluir').disabled = true;
  }

  const textoCodigos = () => 'LanePets — códigos de recuperação do painel\n' +
    `Conta: ${situacao ? situacao.email : ''}\nGerados em: ${new Date().toLocaleString('pt-BR')}\n` +
    'Cada código entra uma vez, no lugar do código do aplicativo.\n\n' + codigosAtuais.join('\n') + '\n';

  async function copiar(texto, mensagem) {
    try { await navigator.clipboard.writeText(texto); toast(mensagem); }
    catch (_) { toast('Não foi possível copiar. Selecione e copie à mão.', 'error'); }
  }

  $('btnCopiarSegredo').addEventListener('click', () => copiar($('segredo').textContent.replace(/\s+/g, ''), 'Chave copiada.'));
  $('btnCopiarCodigos').addEventListener('click', () => copiar(textoCodigos(), 'Códigos copiados.'));
  $('btnBaixarCodigos').addEventListener('click', () => {
    const url = URL.createObjectURL(new Blob([textoCodigos()], { type: 'text/plain;charset=utf-8' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = 'lanepets-codigos-de-recuperacao.txt';
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  });
  $('guardei').addEventListener('change', e => { $('btnConcluir').disabled = !e.target.checked; });

  $('btnConcluir').addEventListener('click', async () => {
    const estavaPendente = situacao && situacao.pendente;
    codigosAtuais = [];
    $('listaCodigos').textContent = '';
    $('fluxo').hidden = true;
    $('confirma').hidden = true;
    if (estavaPendente) {
      /* Painel liberado: vai para a primeira tela que a conta pode abrir. */
      try {
        const r = await fetch('/api/admin/me', { headers: { 'X-LanePets-Admin': token() } });
        const j = await r.json();
        const p = j && j.data;
        const pode = chave => p && (p.acessoIrrestrito || (p.modulos && p.modulos[chave] && p.modulos[chave].visualizar));
        const destino = DESTINOS.find(([chave]) => pode(chave));
        location.href = destino ? destino[1] : 'acesso-negado.html';
        return;
      } catch (_) { location.reload(); return; }
    }
    carregar();
  });

  /* ------------------------------------------------------------------ novos codigos / desativar */

  function abrirConfirma(acao) {
    acaoConfirma = acao;
    $('fluxo').hidden = true;
    $('confirma').hidden = false;
    $('formConfirma').reset();
    mostrarErro('erroConfirma', '');
    const desativar = acao === 'desativar';
    $('tituloConfirma').textContent = desativar ? 'Desativar a verificação em duas etapas' : 'Gerar novos códigos de recuperação';
    $('textoConfirma').textContent = desativar
      ? 'O login volta a pedir só a senha. Para continuar, confirme a senha e um código do aplicativo.'
      : 'Os 10 códigos atuais deixam de valer e você recebe 10 novos. Confirme a senha e um código do aplicativo.';
    const botao = $('btnConfirma');
    botao.textContent = desativar ? 'Desativar' : 'Gerar novos códigos';
    botao.className = 'btn ' + (desativar ? 'btn-danger-solid' : 'btn-primary');
    $('confirma').scrollIntoView({ behavior: 'smooth', block: 'start' });
    setTimeout(() => $('senhaConfirma').focus(), 30);
  }

  $('formConfirma').addEventListener('submit', async e => {
    e.preventDefault();
    mostrarErro('erroConfirma', '');
    const senha = $('senhaConfirma').value, codigo = $('codigoConfirma').value.trim();
    if (!senha || !codigo) { mostrarErro('erroConfirma', 'Preencha a senha e o código.'); return; }
    const botao = $('btnConfirma');
    botao.disabled = true;
    try {
      if (acaoConfirma === 'desativar') {
        await api('POST', '/desativar', { senha, codigo });
        $('confirma').hidden = true;
        toast('Verificação em duas etapas desativada.', 'info');
        carregar();
      } else {
        const d = await api('POST', '/codigos', { senha, codigo });
        $('confirma').hidden = true;
        mostrarCodigos(d.codigos);
        $('fluxo').hidden = false;
        passo(3);
        toast('Códigos novos gerados.');
      }
    } catch (erro) {
      mostrarErro('erroConfirma', erro.message);
    } finally { botao.disabled = false; }
  });

  document.querySelectorAll('[data-cancelar]').forEach(b => b.addEventListener('click', fecharPaineis));
  $('btnAtivar').addEventListener('click', () => abrirFluxo(false));
  $('btnTrocar').addEventListener('click', () => abrirFluxo(true));
  $('btnCodigos').addEventListener('click', () => abrirConfirma('codigos'));
  $('btnDesativar').addEventListener('click', () => abrirConfirma('desativar'));

  carregar();
})();
