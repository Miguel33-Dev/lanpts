/**
 * LanePets — permissoes no painel administrativo.
 *
 * Este arquivo faz UMA coisa: adaptar a tela ao que o usuario pode.
 * Ele esconde item de menu, esconde botao e bloqueia a pagina.
 *
 * O QUE ELE NAO FAZ: proteger dado. Quem protege dado e a API — cada endpoint
 * confere a permissao no servidor e responde 403 por conta propria. Se alguem
 * apagar este script pelo DevTools, os botoes reaparecem e continuam sem
 * funcionar, porque o backend recusa a chamada do mesmo jeito.
 *
 * Como usar em qualquer tela:
 *
 *   <script src="js/admin-permissoes.js"></script>
 *
 *   <button data-permissao="produtos:excluir">Excluir</button>
 *      -> some quando o usuario nao pode excluir produtos
 *
 *   LanePermissoes.pronto(function (p) { if (p.pode('clientes','criar')) ... });
 */
(function () {
  const CHAVE_TOKEN = 'lanePetsAuthToken';

  /* Cada pagina do painel e o modulo que da direito de abri-la. Espelha o
     mapa do AdminAreaGuardMiddleware no backend: se divergirem, quem manda e
     o backend — a tela apenas ficaria mais restritiva ou mais frouxa na
     aparencia, nunca no acesso ao dado. */
  const MODULOS_DA_PAGINA = {
    'index.html': ['pets', 'clientes'],
    'clientes.html': ['clientes'],
    'clientes_pacote.html': ['pets'],
    'agendamentos.html': ['agendamentos'],
    'produtos.html': ['produtos'],
    'entradas_e_saidas.html': ['pagamentos'],
    'dashboard_financeiro.html': ['dashboard'],
    'relatorio.html': ['relatorios'],
    'gestao-publica.html': ['seguros', 'avaliacoes'],
    'migrar-dados.html': ['configuracoes'],
    'pedidos.html': ['pedidos'],
    'usuarios-admin.html': ['usuarios'],
    'eventos.html': ['usuarios'],
    'unidades.html': ['unidades'],
    'pagamentos.html': ['pagamentos'],
    'integridade.html': ['usuarios']
  };

  let estado = null;
  const espera = [];

  function token() {
    try { return sessionStorage.getItem(CHAVE_TOKEN) || ''; } catch (_) { return ''; }
  }

  function arquivoDe(href) {
    if (!href) return '';
    const limpo = String(href).split('?')[0].split('#')[0];
    return limpo.substring(limpo.lastIndexOf('/') + 1).toLowerCase();
  }

  function pode(modulo, acao) {
    if (!estado) return false;
    const m = estado.modulos && estado.modulos[modulo];
    // Modulo exclusivo do Administrador Geral: acesso total nao abre.
    if (m && m.somenteGeral) return !!m[acao || 'visualizar'];
    if (estado.acessoIrrestrito) return true;
    return !!(m && m[acao || 'visualizar']);
  }

  function podeVerAlgum(lista) {
    return (lista || []).some(m => pode(m, 'visualizar'));
  }

  /** Perfil AdminGeral, conforme gravado no banco — nunca deduzido do e-mail. */
  function souAdminGeral() {
    return !!(estado && estado.usuario && estado.usuario.adminGeral);
  }

  /* ------------------------------------------------------------------
     MENU
     Itens sem permissao saem do DOM. Um grupo ("Operação", "Catálogo") que
     ficou sem nenhum item sai junto, senao sobraria um titulo solto.
     ------------------------------------------------------------------ */
  function ajustarMenu() {
    const nav = document.querySelector('.sidebar-nav');
    if (!nav) return;

    nav.querySelectorAll('a.nav-item').forEach(link => {
      const modulos = MODULOS_DA_PAGINA[arquivoDe(link.getAttribute('href'))];
      if (modulos && !podeVerAlgum(modulos)) link.remove();
    });

    inserirItemPagamentos(nav);
    inserirItemUsuarios(nav);

    nav.querySelectorAll('p.nav-group').forEach(titulo => {
      let irmao = titulo.nextElementSibling;
      let temItem = false;
      while (irmao && !irmao.classList.contains('nav-group')) {
        if (irmao.classList.contains('nav-item')) { temItem = true; break; }
        irmao = irmao.nextElementSibling;
      }
      if (!temItem) titulo.remove();
    });
  }

  /* A area "Administração > Usuários Administrativos" nao existe no HTML das
     telas antigas. Ela e acrescentada aqui, e SO para o Administrador Geral —
     nem um administrador com acesso total ve este item, porque administrar
     administradores nao e uma ferramenta do petshop, e a autoridade sobre os
     outros administradores. O backend recusa a rota do mesmo jeito. */
  /* Item 8 (25/09): "Pagamentos" entra no grupo Financeiro, logo depois de
     "Entradas e Saídas", para quem tem o modulo pagamentos. Injetado aqui para
     nao ter de editar o menu das 14 paginas. */
  function inserirItemPagamentos(nav) {
    if (!pode('pagamentos', 'visualizar') || nav.querySelector('a[href="pagamentos.html"]')) return;
    const item = document.createElement('a');
    item.className = 'nav-item';
    item.href = 'pagamentos.html';
    item.innerHTML = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="2.5" y="5.5" width="19" height="13" rx="2.5"/><path d="M2.5 10h19M6.5 15h4"/></svg><span>Pagamentos</span>';
    if (arquivoDe(location.pathname) === 'pagamentos.html') { item.classList.add('active'); item.setAttribute('aria-current', 'page'); }
    const ancora = nav.querySelector('a[href="entradas_e_saidas.html"]') || nav.querySelector('a[href="relatorio.html"]');
    if (ancora) ancora.insertAdjacentElement('afterend', item);
    else {
      const grupo = document.createElement('p'); grupo.className = 'nav-group'; grupo.textContent = 'Financeiro';
      nav.appendChild(grupo); nav.appendChild(item);
    }
  }

  /* Seguranca (30/10): "Minha segurança" (verificacao em duas etapas da propria conta) para TODO administrador. */
  const ITEM_SEGURANCA = { href: 'seguranca-conta.html', rotulo: 'Minha segurança',
    icone: '<path d="M12 3 4.5 6v5.5c0 4.6 3.2 8.4 7.5 9.5 4.3-1.1 7.5-4.9 7.5-9.5V6L12 3Z"/><path d="m9 12 2 2 4-4"/>' };

  function inserirItemUsuarios(nav) {
    /* Item 5 do roadmap: "Unidades" aparece para quem tem o modulo unidades
       (nao so para o Geral). Usuarios e Log de eventos continuam exclusivos
       do Administrador Geral. */
    const itens = [];
    if (pode('unidades', 'visualizar')) {
      itens.push({ href: 'unidades.html', rotulo: 'Unidades',
        icone: '<path d="M3 21h18"/><path d="M5 21V8l7-5 7 5v13"/><path d="M9 21v-6h6v6"/><path d="M9 10h.01M15 10h.01"/>' });
    }
    if (!souAdminGeral()) { itens.push(ITEM_SEGURANCA); adicionarItens(nav, itens); return; }

    /* Item 15 do roadmap: "Log de eventos" entra no mesmo grupo, tambem so
       para o Administrador Geral (o backend recusa a rota com 403 para os
       demais, e o middleware bloqueia a pagina). */
    itens.push(
      { href: 'usuarios-admin.html', rotulo: 'Usuários Administrativos',
        icone: '<path d="M16 20v-1.8a3.6 3.6 0 0 0-3.6-3.6H6.6A3.6 3.6 0 0 0 3 18.2V20"/><circle cx="9.5" cy="7.5" r="3.4"/><path d="M19 11.5v3M20.5 13h-3"/>' },
      { href: 'eventos.html', rotulo: 'Log de eventos',
        icone: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8Z"/><path d="M14 3v5h5"/><path d="M9 13h6M9 17h4"/>' },
      /* Item 19: integridade do banco (so Geral). */
      { href: 'integridade.html', rotulo: 'Integridade do banco',
        icone: '<ellipse cx="12" cy="5.5" rx="7.5" ry="2.8"/><path d="M4.5 5.5v6c0 1.5 3.4 2.8 7.5 2.8s7.5-1.3 7.5-2.8v-6"/><path d="M4.5 11.5v6c0 1.5 3.4 2.8 7.5 2.8"/><path d="m15 18 2 2 4-4"/>' },
      ITEM_SEGURANCA
    );
    adicionarItens(nav, itens);
  }

  function adicionarItens(nav, itens) {
    const faltando = itens.filter(i => !nav.querySelector(`a[href="${i.href}"]`));
    if (!faltando.length) return;

    if (![...nav.querySelectorAll('p.nav-group')].some(g => g.textContent.trim() === 'Administração')) {
      const grupo = document.createElement('p');
      grupo.className = 'nav-group';
      grupo.textContent = 'Administração';
      nav.appendChild(grupo);
    }

    faltando.forEach(i => {
      const item = document.createElement('a');
      item.className = 'nav-item';
      item.href = i.href;
      item.innerHTML = `<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${i.icone}</svg><span>${i.rotulo}</span>`;
      if (arquivoDe(location.pathname) === i.href) {
        item.classList.add('active');
        item.setAttribute('aria-current', 'page');
      }
      nav.appendChild(item);
    });
  }

  /* Sessao pendente (30/10): o menu mostra so "Minha segurança" — o resto nao abriria mesmo. */
  function ajustarMenuPendente() {
    const nav = document.querySelector('.sidebar-nav');
    if (!nav) return;
    nav.querySelectorAll('a.nav-item, p.nav-group').forEach(el => el.remove());
    adicionarItens(nav, [ITEM_SEGURANCA]);
  }

  /* ------------------------------------------------------------------
     BOTOES E BLOCOS  —  data-permissao="modulo:acao"
     ------------------------------------------------------------------ */
  function ajustarElementos(raiz) {
    (raiz || document).querySelectorAll('[data-permissao]').forEach(el => {
      const [modulo, acao] = String(el.getAttribute('data-permissao')).split(':');
      if (!pode(modulo, acao || 'visualizar')) el.remove();
    });
  }

  function identificarUsuario() {
    const u = estado && estado.usuario;
    if (!u) return;
    document.querySelectorAll('.topbar-user-info strong').forEach(el => { el.textContent = u.nome; });
    document.querySelectorAll('.topbar-user-info span').forEach(el => { el.textContent = u.perfilRotulo; });
    document.querySelectorAll('.topbar-user .avatar').forEach(el => {
      /* So palavras que comecam com letra: "Ana (Caieiras)" vira "AC", nao "A(". */
      const partes = String(u.nome || 'LP').trim().split(/\s+/).map(p => p.replace(/^[^\p{L}]+/u, '')).filter(Boolean);
      el.textContent = ((partes[0] || 'L')[0] + (partes[1] || partes[0] || 'P')[0]).toUpperCase();
    });
  }

  function bloquearPagina() {
    const modulos = MODULOS_DA_PAGINA[arquivoDe(location.pathname)];
    if (!modulos || podeVerAlgum(modulos)) return false;
    location.replace('acesso-negado.html?modulo=' + encodeURIComponent(modulos[0]));
    return true;
  }

  /* ------------------------------------------------------------------
     29/09: SINO — o que esta esperando a equipe agir (GET /api/admin/notificacoes).
     Sem "lido/nao lido": resolvida a pendencia, o aviso some. Atualiza a cada
     minuto, ao voltar para a aba e, onde houver tempo real, a cada aviso do SignalR.
     ------------------------------------------------------------------ */
  const ICONE_SINO = '<svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M6 8a6 6 0 1 1 12 0c0 7 3 8 3 8H3s3-1 3-8"/><path d="M10.3 20a1.9 1.9 0 0 0 3.4 0"/></svg>';
  const escSino = t => String(t == null ? '' : t).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  let sinoTimer = null;

  function montarSino() {
    const destino = document.querySelector('.topbar-right');
    if (!destino || document.getElementById('lp-sino')) return;
    const caixa = document.createElement('div');
    caixa.className = 'lp-sino';
    caixa.id = 'lp-sino';
    caixa.innerHTML = `
      <button class="lp-sino__botao" type="button" aria-haspopup="true" aria-expanded="false" aria-label="Pendências" title="Pendências">
        ${ICONE_SINO}<span class="lp-sino__contador" hidden></span>
      </button>
      <div class="lp-sino__painel" role="dialog" aria-label="Pendências" hidden>
        <p class="lp-sino__titulo">Pendências</p>
        <div class="lp-sino__lista"><p class="lp-sino__vazio">Carregando…</p></div>
      </div>`;
    const usuario = destino.querySelector('.topbar-user');
    destino.insertBefore(caixa, usuario || null);

    const botao = caixa.querySelector('.lp-sino__botao'), painel = caixa.querySelector('.lp-sino__painel');
    const abrir = aberto => { painel.hidden = !aberto; botao.setAttribute('aria-expanded', String(aberto)); if (aberto) atualizarSino(); };
    botao.addEventListener('click', e => { e.stopPropagation(); abrir(painel.hidden); });
    document.addEventListener('click', e => { if (!caixa.contains(e.target)) abrir(false); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && !painel.hidden) { abrir(false); botao.focus(); } });
    document.addEventListener('visibilitychange', () => { if (!document.hidden) atualizarSino(); });
    if (window.LaneAdmin && typeof window.LaneAdmin.aoMudar === 'function') window.LaneAdmin.aoMudar(() => atualizarSino());
    clearInterval(sinoTimer);
    sinoTimer = setInterval(atualizarSino, 60000);
    atualizarSino();
  }

  async function atualizarSino() {
    const caixa = document.getElementById('lp-sino');
    if (!caixa) return;
    const contador = caixa.querySelector('.lp-sino__contador'), lista = caixa.querySelector('.lp-sino__lista');
    try {
      const r = await fetch('/api/admin/notificacoes', { headers: { 'X-LanePets-Admin': token() } });
      const corpo = await r.json();
      if (!r.ok || !corpo.ok) throw new Error(corpo.error || ('HTTP ' + r.status));
      const { total, itens } = corpo.data;
      contador.hidden = !total;
      contador.textContent = total > 99 ? '99+' : String(total);
      caixa.querySelector('.lp-sino__botao').setAttribute('aria-label', total ? `Pendências: ${total}` : 'Pendências: nenhuma');
      lista.innerHTML = itens.length
        ? itens.map(i => `<a class="lp-sino__item" href="${escSino(i.link)}"><b>${i.quantidade > 99 ? '99+' : i.quantidade}</b><span>${escSino(i.texto)}</span></a>`).join('')
        : '<p class="lp-sino__vazio">Nada pendente agora. Tudo em dia!</p>';
    } catch (erro) {
      console.warn('[LanePets] não foi possível carregar as pendências:', erro);
      lista.innerHTML = '<p class="lp-sino__vazio">Não foi possível carregar as pendências agora.</p>';
    }
  }

  /* Seguranca (30/10): entrou com um codigo de recuperacao -> lembra quantos restam (uma vez, na primeira tela). */
  function avisarCodigosDeRecuperacao() {
    let restantes = null;
    try { restantes = sessionStorage.getItem('lanePetsAvisoCodigos'); sessionStorage.removeItem('lanePetsAvisoCodigos'); } catch (_) {}
    if (restantes === null || typeof window.toast !== 'function') return;
    const n = Number(restantes);
    window.toast(n <= 3
      ? `Você entrou com um código de recuperação. Restam ${n}: gere novos em "Minha segurança".`
      : `Você entrou com um código de recuperação. Restam ${n}.`, n <= 3 ? 'error' : 'info', 7000);
  }

  async function carregar() {
    const t = token();
    if (!t) { location.replace('admin-login.html?retorno=' + encodeURIComponent(location.pathname)); return; }

    let resposta;
    try {
      resposta = await fetch('/api/admin/me', { headers: { 'X-LanePets-Admin': t } });
    } catch (_) {
      console.error('[LanePets] não foi possível carregar as permissões.');
      return;
    }

    if (resposta.status === 401) {
      try { sessionStorage.removeItem(CHAVE_TOKEN); } catch (_) {}
      location.replace('admin-login.html?retorno=' + encodeURIComponent(location.pathname));
      return;
    }

    const corpo = await resposta.json().catch(() => null);
    if (!corpo || !corpo.ok) { console.error('[LanePets] permissões indisponíveis.'); return; }

    estado = corpo.data;
    window.LanePermissoes.estado = estado;
    window.LanePermissoes.usuario = estado.usuario;

    /* Seguranca (30/10): perfil obrigado a ter verificacao em duas etapas e ainda sem — so "Minha segurança" abre
       (a API recusa o resto com 403 ERR-4031 de qualquer jeito). */
    if (estado.mfaPendente && arquivoDe(location.pathname) !== 'seguranca-conta.html') {
      location.replace('seguranca-conta.html?obrigatorio=1');
      return;
    }
    if (estado.mfaPendente) { ajustarMenuPendente(); identificarUsuario(); return; }

    if (bloquearPagina()) return;

    ajustarMenu();
    ajustarElementos();
    identificarUsuario();
    montarSino();
    avisarCodigosDeRecuperacao();
    espera.splice(0).forEach(fn => { try { fn(window.LanePermissoes); } catch (e) { console.error(e); } });
  }

  window.LanePermissoes = {
    pode,
    podeVerAlgum,
    souAdminGeral,
    ajustarElementos,
    get estadoAtual() { return estado; },
    /** Executa quando as permissoes ja chegaram (ou na hora, se ja chegaram). */
    pronto(fn) { if (estado) fn(window.LanePermissoes); else espera.push(fn); }
  };

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', carregar);
  else carregar();
})();
