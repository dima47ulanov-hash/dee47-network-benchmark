(() => {
  const section = document.getElementById('windows-app');
  if (!section) return;
  const byId = id => document.getElementById('windows-' + id);
  const github = 'https://github.com/dima47ulanov-hash/dee47-network-benchmark/blob/main/docs/';
  let release = null;

  function applyLanguage() {
    const ru = document.documentElement.lang === 'ru';
    const lang = ru ? 'ru' : 'en';
    for (const element of section.querySelectorAll('[data-windows-lang]')) {
      element.hidden = element.dataset.windowsLang !== lang;
    }
    const screenshot = byId('screenshot');
    const source = '/vpn-benchmark/windows-' + lang + '.png';
    if (screenshot.getAttribute('src') !== source) screenshot.src = source;
    byId('feedback').textContent = ru ? 'Обратная связь' : 'Feedback';
    byId('changes-title').textContent = ru ? 'Изменения' : 'Release notes';
    byId('method-title').textContent = ru ? 'Методология Windows' : 'Windows methodology';
    byId('method-link').textContent = ru ? 'Полная методология' : 'Full methodology';
    byId('method-link').href = github + (ru ? 'methodology.ru.md' : 'methodology.md');
    if (!release || release.withdrawn) {
      byId('version').textContent = release?.withdrawn
        ? (ru ? 'Текущий релиз отозван.' : 'The current release was withdrawn.')
        : (ru ? 'Проверенная сборка пока недоступна.' : 'A verified build is not currently available.');
      return;
    }
    const date = new Intl.DateTimeFormat(lang, { dateStyle: 'medium' }).format(new Date(release.published || release.issued));
    byId('version').textContent = 'Stable ' + release.version + ' · ' + date;
  }

  new MutationObserver(applyLanguage).observe(document.documentElement, { attributes: true, attributeFilter: ['lang'] });
  applyLanguage();
  fetch('/windows-benchmark/feed/stable.json', { cache: 'no-cache', credentials: 'omit' })
    .then(response => { if (!response.ok) throw new Error('Release unavailable'); return response.json(); })
    .then(envelope => {
      // The server exposes this envelope only after signature and asset verification.
      const bytes = Uint8Array.from(atob(envelope.payload), character => character.charCodeAt(0));
      const data = JSON.parse(new TextDecoder().decode(bytes));
      if (data.app !== 'dee47.NetworkBenchmark' || data.channel !== 'stable' ||
          !/^\d+\.\d+\.\d+$/.test(data.version) || Date.parse(data.expires) <= Date.now()) return;
      release = data;
      applyLanguage();
      if (data.withdrawn) return;
      for (const [kind, id] of [['installer', 'exe'], ['portable', 'portable'], ['checksums', 'checksums']]) {
        const file = data.files.find(entry => entry.kind === kind);
        if (!file || !/^[0-9A-Za-z][0-9A-Za-z._-]{0,150}$/.test(file.name)) continue;
        const link = byId(id);
        link.href = '/windows-benchmark/versions/v' + data.version + '/' + file.name;
        link.hidden = false;
      }
      byId('changes-notes').textContent = data.notes;
      byId('changes').hidden = !data.notes;
    })
    .catch(() => { /* Keep the fallback status visible. */ });
})();
