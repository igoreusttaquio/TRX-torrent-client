// TRX Torrent: landing page. Sem rastreadores, sem cookies: só lê a última versão no GitHub.
(() => {
  'use strict';

  // ---------- Repositório ----------
  // No GitHub Pages (dono.github.io/repo) descobre o repositório pelo endereço;
  // em qualquer outro lugar usa o padrão abaixo.
  const FALLBACK = 'igoreusttaquio/TRX-torrent-client';
  const repo = (() => {
    const host = location.hostname;
    const first = location.pathname.split('/').filter(Boolean)[0];
    if (host.endsWith('.github.io') && first) return `${host.split('.')[0]}/${first}`;
    return FALLBACK;
  })();
  const repoUrl = `https://github.com/${repo}`;
  const assetUrl = (name) => `${repoUrl}/releases/latest/download/${name}`;

  document.querySelectorAll('[data-repo-link]').forEach((a) => {
    a.href = repoUrl + (a.dataset.repoPath || '');
  });
  document.querySelectorAll('[data-asset]').forEach((a) => {
    a.href = assetUrl(a.dataset.asset);
  });

  // ---------- Tema ----------
  const root = document.documentElement;
  document.querySelector('.theme')?.addEventListener('click', () => {
    const next = root.dataset.theme === 'claro' ? 'escuro' : 'claro';
    root.dataset.theme = next;
    localStorage.setItem('trx-tema', next);
  });

  // ---------- Sistema do visitante ----------
  const platform = (navigator.userAgentData?.platform || navigator.platform || navigator.userAgent).toLowerCase();
  const ua = navigator.userAgent.toLowerCase();
  const os = /android|iphone|ipad/.test(ua) ? 'mobile'
    : platform.includes('win') ? 'windows'
    : platform.includes('mac') ? 'mac'
    : platform.includes('linux') || ua.includes('x11') ? 'linux'
    : 'other';

  const primary = {
    windows: { asset: 'TRX-Torrent-Setup-x64.exe', label: 'Baixar para Windows' },
    linux: { asset: 'trx-torrent_amd64.deb', label: 'Baixar para Linux (.deb)' },
  }[os];

  const heroButton = document.querySelector('[data-download="auto"]');
  const heroLabel = document.querySelector('[data-download-label]');
  if (primary && heroButton) {
    heroButton.href = assetUrl(primary.asset);
    heroLabel.textContent = primary.label;
  }
  const card = document.querySelector(`.dl[data-os="${os}"]`);
  if (card && !card.classList.contains('soon')) {
    card.classList.add('mine');
    card.querySelector('.tag')?.removeAttribute('hidden');
  }

  // ---------- Última versão ----------
  const formatSize = (bytes) => bytes >= 1e6 ? `${Math.round(bytes / 1e6)} MB` : `${Math.round(bytes / 1e3)} KB`;
  const formatDate = (iso) => new Date(iso).toLocaleDateString('pt-BR', { day: 'numeric', month: 'long', year: 'numeric' });

  fetch(`https://api.github.com/repos/${repo}/releases/latest`, { headers: { Accept: 'application/vnd.github+json' } })
    .then((r) => (r.ok ? r.json() : Promise.reject(r.status)))
    .then((release) => {
      const version = String(release.tag_name || '').replace(/^v/i, '');
      if (!version) return;
      document.querySelectorAll('[data-latest-label]').forEach((el) => { el.textContent = `Versão ${version}`; });
      const line = document.querySelector('[data-release-line]');
      if (line) {
        line.innerHTML = '';
        const link = document.createElement('a');
        link.href = release.html_url;
        link.textContent = `Versão ${version}`;
        line.append(link, ` · publicada em ${formatDate(release.published_at)}`);
      }
      const sizes = Object.fromEntries((release.assets || []).map((a) => [a.name, a.size]));
      document.querySelectorAll('[data-asset]').forEach((a) => {
        const size = sizes[a.dataset.asset];
        if (size && a.classList.contains('btn')) {
          const s = document.createElement('span');
          s.className = 'size';
          s.textContent = formatSize(size);
          s.style.cssText = 'opacity:.7;font-weight:500';
          a.append(s);
        }
      });
      const fine = document.querySelector('[data-download-fine]');
      const mine = primary && sizes[primary.asset];
      if (fine && mine) {
        fine.textContent = `Grátis e de código aberto · ${formatSize(mine)} · versão ${version}`;
      }
    })
    .catch(() => { /* sem versão publicada ainda, ou sem internet: a página continua útil */ });

  // ---------- Copiar comandos ----------
  document.querySelectorAll('[data-copy]').forEach((button) => {
    button.addEventListener('click', async () => {
      try {
        await navigator.clipboard.writeText(button.dataset.copy);
        button.classList.add('done');
        button.setAttribute('aria-label', 'Copiado');
        setTimeout(() => { button.classList.remove('done'); button.setAttribute('aria-label', 'Copiar comando'); }, 1600);
      } catch { /* navegador sem permissão: o texto continua visível para copiar à mão */ }
    });
  });
})();
