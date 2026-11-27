import { $, esc, fmt, bytes, toast, http, badge, table, formData } from '/assets/common.js';

const main = $('#main');
let me = null, orgs = [];
const orgName = (id) => orgs.find(o => o.id === id)?.code ?? (id ? id.slice(0, 8) : '');
const orgOptions = (sel, any) => (any ? '<option value="">(tümü)</option>' : '') + orgs.map(o => `<option value="${o.id}" ${o.id === sel ? 'selected' : ''}>${esc(o.code)}</option>`).join('');
const can = (r) => me?.roles?.includes(r);

async function loadOrgs() { orgs = await http('GET', '/api/organizations'); }

function loginView() {
  $('#nav').hidden = true; $('#logout').hidden = true; $('#who').textContent = '';
  main.innerHTML = `<div class="card login"><h2>Yönetici girişi</h2><form id="lf">
    <label>Kullanıcı adı<input name="username" autocomplete="username" required></label>
    <label>Parola<input name="password" type="password" autocomplete="current-password" required></label>
    <button class="primary">Giriş</button></form></div>`;
  $('#lf').onsubmit = async (e) => {
    e.preventDefault();
    try { await http('POST', '/api/auth/login', formData(e.target)); await boot(); } catch { toast('Giriş başarısız'); }
  };
}

const views = {
  async ozet() {
    const [hk, stats, tr, cut, pol] = await Promise.all([http('GET', '/api/system/host-key'), http('GET', '/api/system/stats'),
      http('GET', '/api/transfers?take=10'), http('GET', '/api/cutovers'), http('GET', '/api/password-policy')]);
    const pending = cut.filter(c => c.state !== 'Completed').length;
    return `${pol.isSample ? `<div class="banner bad">Etkin parola politikası <b>${esc(pol.name)}</b> bir örnek test profilidir; DenizBank değerleri girilmelidir.</div>` : ''}
      <div class="grid">
        <div class="card stat"><b>${orgs.length}</b><span>kurum</span></div>
        <div class="card stat"><b>${stats.activeSshSessions}</b><span>aktif SSH oturumu</span></div>
        <div class="card stat"><b>${cut.length}</b><span>geçiş kaydı</span></div>
        <div class="card stat"><b>${pending}</b><span>bekleyen/başarısız geçiş</span></div>
      </div>
      <div class="card"><h3>SFTP sunucu host key</h3><div class="mono">${esc(hk.fingerprint)}</div><div class="mono muted">${esc(hk.publicKey)}</div>
        <p class="muted">Partnerlere bant dışı (ör. imzalı e-posta) iletilmelidir.</p></div>
      <div class="card"><h3>Son transferler</h3>${transferTable(tr)}</div>`;
  },

  async kurumlar() {
    await loadOrgs();
    setTimeout(() => {
      $('#of').onsubmit = async (e) => { e.preventDefault(); try { await http('POST', '/api/organizations', formData(e.target)); toast('Kurum oluşturuldu'); route(); } catch (x) { toast(x.message); } };
      main.querySelectorAll('select[data-cut]').forEach(s => s.onchange = async () => {
        try { await http('PUT', `/api/organizations/${s.dataset.cut}`, { cutoverMode: s.value }); toast('Geçiş kapsamı güncellendi'); } catch (x) { toast(x.message); route(); }
      });
    });
    const modes = ['None', 'PerUser', 'PerOrganization'];
    return `<div class="card"><h2>Kurumlar</h2>
      ${table([['Kod', o => esc(o.code)], ['Ad', o => esc(o.name)], ['Kök', o => esc(o.rootFolder), 'mono'],
        ['Geçiş kapsamı', o => `<select data-cut="${o.id}" ${can('SecurityAdmin') ? '' : 'disabled'}>${modes.map(m => `<option ${m === o.cutoverMode ? 'selected' : ''}>${m}</option>`).join('')}</select>`],
        ['Eski ID', o => esc(o.legacyId)], ['Oluşturma', o => fmt(o.createdAt)]], orgs)}
      <h3>Yeni kurum</h3><form class="inline" id="of">
        <label>Kod<input name="code" required></label><label>Ad<input name="name" required></label>
        <label>Kök klasör<input name="rootFolder" required pattern="[a-z0-9._-]+"></label>
        <label>Geçiş kapsamı<select name="cutoverMode">${modes.map(m => `<option>${m}</option>`).join('')}</select></label>
        <button class="primary">Oluştur</button></form>
      <p class="muted">PerUser: yalnızca giriş yapan kullanıcının eski kimlikleri kapatılır. PerOrganization: kuruma eşli tüm kullanıcı ve servis hesapları kapatılır.</p></div>`;
  },

  async kullanicilar(params) {
    const org = params.get('org') || '';
    const users = await http('GET', `/api/users${org ? `?org=${org}` : ''}`);
    setTimeout(() => {
      $('#fo').onchange = (e) => location.hash = `kullanicilar?org=${e.target.value}`;
      $('#uf').onsubmit = async (e) => { e.preventDefault(); try { await http('POST', '/api/users', formData(e.target)); toast('Kullanıcı oluşturuldu (PendingActivation)'); route(); } catch (x) { toast(x.message); } };
      main.querySelectorAll('[data-act]').forEach(b => b.onclick = () => userAction(b.dataset.act, b.dataset.id, users.find(u => u.id === b.dataset.id)));
    });
    return `<div class="card"><h2>Kullanıcılar ve servis hesapları</h2>
      <div class="row"><label>Kurum<select id="fo">${orgOptions(org, true)}</select></label></div>
      ${table([['Kullanıcı', u => `<b>${esc(u.username)}</b><div class="muted">${esc(orgName(u.organizationId))} · ${esc(u.kind)}</div>`],
        ['Durum', u => badge(u.status) + (u.mustChangePassword ? ' <span class="badge warn">parola değişimi</span>' : '') + (u.lockoutUntil && new Date(u.lockoutUntil + 'Z') > new Date() ? ' <span class="badge bad">kilitli</span>' : '')],
        ['İlk giriş', u => u.firstLoginAt ? `${fmt(u.firstLoginAt)}<div class="muted">${esc(u.firstLoginChannel)}</div>` : '<span class="muted">—</span>'],
        ['Eski kimlik', u => u.legacyIdentities.map(esc).join('<br>')],
        ['SSH anahtarları', u => u.keys.map(k => `<div class="mono">${esc(k.algorithm)} ${esc(k.fingerprint)}</div>`).join('')],
        ['İşlem', u => `<div class="row">
          ${u.kind === 'Human' ? `<button class="small" data-act="temp" data-id="${u.id}">Geçici parola</button>` : ''}
          <button class="small" data-act="key" data-id="${u.id}">Anahtar ekle</button>
          ${u.kind === 'Service' && u.status === 'PendingActivation' && can('Approver') ? `<button class="small primary" data-act="approve" data-id="${u.id}">Aktivasyonu onayla</button>` : ''}
          <button class="small" data-act="legacy" data-id="${u.id}">Eski kimlik eşle</button>
          <button class="small" data-act="unlock" data-id="${u.id}">Kilidi aç</button></div>`]], users)}
      <h3>Yeni kullanıcı / servis hesabı</h3><form class="inline" id="uf">
        <label>Kurum<select name="organizationId" required>${orgOptions(org)}</select></label>
        <label>Kullanıcı adı<input name="username" required></label>
        <label>Tür<select name="kind"><option>Human</option><option>Service</option></select></label>
        <label>E-posta<input name="email" type="email"></label><label>Telefon<input name="phone"></label>
        <button class="primary">Oluştur</button></form>
      <p class="muted">İnsan kullanıcılar e-posta/SMS ile süreli, tek kullanımlık geçici parola alır ve ilk girişte parolasını değiştirir. Servis hesapları parolasızdır; açık anahtar kaydedilir ve hesabı oluşturandan farklı bir onaylayıcı parmak izini teyit ederek aktive eder.</p></div>`;
  },

  async yetkiler(params) {
    const org = params.get('org') || orgs[0]?.id || '';
    const [perms, users] = org ? await Promise.all([http('GET', `/api/permissions?org=${org}`), http('GET', `/api/users?org=${org}`)]) : [[], []];
    const flags = ['List', 'Read', 'Write', 'Delete', 'Rename', 'MkDir'];
    setTimeout(() => {
      $('#po').onchange = (e) => location.hash = `yetkiler?org=${e.target.value}`;
      $('#pf').onsubmit = async (e) => {
        e.preventDefault();
        const f = e.target, sel = flags.filter(x => f[x].checked);
        try { await http('POST', '/api/permissions', { organizationId: org, userId: f.userId.value || null, path: f.path.value, perms: sel }); toast('Yetki kaydedildi'); route(); } catch (x) { toast(x.message); }
      };
      main.querySelectorAll('[data-del]').forEach(b => b.onclick = async () => { await http('DELETE', `/api/permissions/${b.dataset.del}`); route(); });
    });
    return `<div class="card"><h2>Klasör ve işlem yetkileri</h2>
      <div class="row"><label>Kurum<select id="po">${orgOptions(org)}</select></label></div>
      ${table([['Yol', p => esc(p.path), 'mono'], ['Kapsam', p => p.userId ? esc(users.find(u => u.id === p.userId)?.username ?? p.userId) : '<i>kurumun tüm kullanıcıları</i>'],
        ['İzinler', p => esc(p.perms)], ['', p => `<button class="small" data-del="${p.id}">Sil</button>`]], perms)}
      <h3>Yetki ekle / güncelle</h3><form class="inline" id="pf">
        <label>Yol<input name="path" value="/" required></label>
        <label>Kullanıcı<select name="userId"><option value="">(kurumun tümü)</option>${users.map(u => `<option value="${u.id}">${esc(u.username)}</option>`).join('')}</select></label>
        ${flags.map(x => `<label><input type="checkbox" name="${x}" ${x === 'List' ? 'checked' : ''}> ${x}</label>`).join('')}
        <button class="primary">Kaydet</button></form>
      <p class="muted">En uzun yol öneki geçerlidir; kullanıcıya özel kural kurum kuralını geçersiz kılar.</p></div>`;
  },

  async transferler(params) {
    const q = new URLSearchParams(params); q.set('take', '500');
    const rows = await http('GET', `/api/transfers?${q}`);
    setTimeout(() => {
      $('#tf').onsubmit = (e) => {
        e.preventDefault();
        const o = formData(e.target), p = new URLSearchParams();
        Object.entries(o).forEach(([k, v]) => { if (v) p.set(k, k === 'from' || k === 'to' ? new Date(v).toISOString() : v); });
        location.hash = `transferler?${p}`;
      };
    });
    const v = (k) => esc(params.get(k) || '');
    return `<div class="card"><h2>Transfer arama</h2>
      <form class="inline" id="tf">
        <label>Kurum<select name="org">${orgOptions(params.get('org'), true)}</select></label>
        <label>Kullanıcı<input name="user" value="${v('user')}"></label><label>Dosya<input name="file" value="${v('file')}"></label>
        <label>Yön<select name="direction"><option value="">(tümü)</option>${['Inbound', 'Outbound'].map(d => `<option ${params.get('direction') === d ? 'selected' : ''}>${d}</option>`).join('')}</select></label>
        <label>Sonuç<select name="result"><option value="">(tümü)</option>${['Success', 'Failed', 'Incomplete', 'HostKeyMismatch', 'InProgress', 'Denied'].map(d => `<option ${params.get('result') === d ? 'selected' : ''}>${d}</option>`).join('')}</select></label>
        <label>Başlangıç<input type="datetime-local" name="from"></label><label>Bitiş<input type="datetime-local" name="to"></label>
        <button class="primary">Ara</button></form></div>
      <div class="card">${transferTable(rows)}</div>`;
  },

  async workflow(params) {
    const list = await http('GET', '/api/workflows');
    const actions = await http('GET', '/api/workflow-actions');
    const editId = params.get('edit');
    const def = editId ? list.find(w => w.id === editId) : null;
    let steps = def ? def.steps.map(s => ({ action: s.action, config: s.configJson })) :
      [{ action: 'SandboxScan', config: '{"timeoutSeconds":60}' }, { action: 'Copy', config: '{"targetFolder":"/archive"}' }, { action: 'Move', config: '{"targetFolder":"/processing"}' }];
    const renderSteps = () => {
      $('#steps').innerHTML = steps.map((s, i) => `<li><div class="row"><b>${i + 1}.</b>
        <select data-i="${i}" class="sa">${actions.map(a => `<option ${a === s.action ? 'selected' : ''}>${a}</option>`).join('')}</select>
        <button type="button" class="small" data-up="${i}" ${i === 0 ? 'disabled' : ''}>↑</button>
        <button type="button" class="small" data-down="${i}" ${i === steps.length - 1 ? 'disabled' : ''}>↓</button>
        <button type="button" class="small" data-rm="${i}">Kaldır</button></div>
        <textarea data-i="${i}" class="sc">${esc(s.config)}</textarea></li>`).join('');
      main.querySelectorAll('.sa').forEach(x => x.onchange = () => steps[x.dataset.i].action = x.value);
      main.querySelectorAll('.sc').forEach(x => x.oninput = () => steps[x.dataset.i].config = x.value);
      main.querySelectorAll('[data-up]').forEach(b => b.onclick = () => { const i = +b.dataset.up; [steps[i - 1], steps[i]] = [steps[i], steps[i - 1]]; renderSteps(); });
      main.querySelectorAll('[data-down]').forEach(b => b.onclick = () => { const i = +b.dataset.down; [steps[i + 1], steps[i]] = [steps[i], steps[i + 1]]; renderSteps(); });
      main.querySelectorAll('[data-rm]').forEach(b => b.onclick = () => { steps.splice(+b.dataset.rm, 1); renderSteps(); });
    };
    setTimeout(() => {
      renderSteps();
      $('#addstep').onclick = () => { steps.push({ action: 'Copy', config: '{"targetFolder":"/archive"}' }); renderSteps(); };
      $('#wf').onsubmit = async (e) => {
        e.preventDefault();
        const o = formData(e.target);
        try {
          const body = { ...o, enabled: e.target.enabled.checked, steps: steps.map(s => ({ action: s.action, config: JSON.parse(s.config || '{}') })) };
          await http(def ? 'PUT' : 'POST', def ? `/api/workflows/${def.id}` : '/api/workflows', body);
          toast('Workflow kaydedildi'); location.hash = 'workflow';
        } catch (x) { toast('Kaydedilemedi: ' + x.message); }
      };
    });
    return `<div class="card"><h2>Workflow tanımları</h2>
      ${table([['Ad', w => `<a href="#workflow?edit=${w.id}">${esc(w.name)}</a>`], ['Kurum', w => esc(orgName(w.organizationId))],
        ['Tetik', w => `<span class="mono">${esc(w.triggerFolder)}/${esc(w.filePattern)}</span>`],
        ['Adımlar', w => w.steps.map(s => esc(s.action)).join(' → ')], ['Sürüm', w => w.version], ['Durum', w => w.enabled ? badge('Active') : badge('Disabled')],
        ['', w => `<a href="#calismalar?definition=${w.id}">çalışmalar</a>`]], list)}</div>
      <div class="card"><h2>${def ? 'Workflow düzenle: ' + esc(def.name) : 'Yeni workflow'}</h2>
      <form id="wf"><div class="row">
        <label>Ad<input name="name" required value="${esc(def?.name)}"></label>
        <label>Kurum<select name="organizationId" required>${orgOptions(def?.organizationId)}</select></label>
        <label>Tetik klasörü<input name="triggerFolder" value="${esc(def?.triggerFolder ?? '/inbox')}"></label>
        <label>Dosya deseni<input name="filePattern" value="${esc(def?.filePattern ?? 'MUTABAKAT_*.csv')}"></label>
        <label><input type="checkbox" name="enabled" ${def?.enabled === false ? '' : 'checked'}> Etkin</label></div>
        <h3>Adımlar (sırayla çalışır)</h3><ul class="steps" id="steps"></ul>
        <div class="row"><button type="button" id="addstep">Adım ekle</button><button class="primary">Kaydet</button>${def ? '<a href="#workflow">vazgeç</a>' : ''}</div>
      </form>
      <p class="muted">Aksiyonlar: SandboxScan (fail-closed), Copy (kaynak korunur), Move (hedef doğrulanınca kaynak silinir), Delete, CreateFolder ({yyyy}{MM}{dd}), Encrypt/Decrypt (AES-256-GCM, keyId), Compress/Extract (ZIP, zip-slip korumalı).</p></div>`;
  },

  async calismalar(params) {
    const q = params.get('definition') ? `?definition=${params.get('definition')}` : '';
    const runs = await http('GET', `/api/workflow-runs${q}`);
    setTimeout(() => main.querySelectorAll('[data-retry]').forEach(b => b.onclick = async () => {
      try { await http('POST', `/api/workflow-runs/${b.dataset.retry}/retry`); toast('Yeniden çalıştırıldı (tamamlanan adımlar tekrarlanmaz)'); setTimeout(route, 1500); } catch (x) { toast(x.message); }
    }));
    return `<div class="card"><h2>Workflow çalışmaları</h2>
      ${table([['Dosya', r => `<span class="mono">${esc(r.sourcePath)}</span><div class="muted mono">${esc(r.sourceSha256.slice(0, 16))}…</div>`],
        ['Durum', r => badge(r.state)], ['Oluşturma', r => fmt(r.createdAt)],
        ['Adım sonuçları', r => r.stepRuns.map(s => `<div>${s.order}. <b>${esc(s.action)}</b> ${badge(s.state)} <span class="muted">${esc(s.message ?? '')}</span>${s.outputPath ? ` <span class="mono">${esc(s.outputPath)}</span>` : ''}</div>`).join('')],
        ['', r => can('Admin') || can('Operator') ? `<button class="small" data-retry="${r.id}">Yeniden çalıştır</button>` : '']], runs)}</div>`;
  },

  async gecis() {
    const recs = await http('GET', '/api/cutovers');
    setTimeout(() => main.querySelectorAll('[data-retry]').forEach(b => b.onclick = async () => {
      try { await http('POST', `/api/cutovers/${b.dataset.retry}/retry`); toast('Yeniden tetiklendi'); route(); } catch (x) { toast(x.message); }
    }));
    return `<div class="card"><h2>Eski SFTP erişimi kapatma (geçiş) kayıtları</h2>
      <p class="muted">Kayıt, ilk başarılı kimlik doğrulamada oluşur. Eski sistem yeni bağlantıları engellediğini ve açık oturumları sonlandırdığını doğrulayana kadar yeni sistemde dosya erişimi açılmaz.</p>
      ${table([['Kapsam', c => `${esc(c.scopeType)}<div class="muted">${esc(orgName(c.organizationId))}</div>`],
        ['Tetikleyen', c => `${esc(c.triggerUsername)}<div class="muted">${esc(c.channel)} · ${esc(c.sourceIp ?? '')}</div>`],
        ['Tetik zamanı', c => fmt(c.triggeredAt)], ['Durum', c => badge(c.state)], ['Deneme', c => c.attempts],
        ['Tamamlanma', c => fmt(c.completedAt)], ['Closure ID', c => esc(c.closureId), 'mono'],
        ['Eski kimlikler', c => (JSON.parse(c.subjectsJson || '[]')).map(s => esc(s.legacyUsername)).join(', ')],
        ['Son hata', c => `<span class="muted">${esc(c.lastError ?? '')}</span>`],
        ['', c => c.state === 'Failed' && can('SecurityAdmin') ? `<button class="small" data-retry="${c.id}">Yeniden tetikle</button>` : '']], recs)}</div>`;
  },

  async politika() {
    const p = await http('GET', '/api/password-policy');
    setTimeout(() => {
      $('#pp').onsubmit = async (e) => {
        e.preventDefault();
        const o = formData(e.target);
        ['requireUpper', 'requireLower', 'requireDigit', 'requireSpecial', 'disallowUsername', 'isSample'].forEach(k => o[k] = e.target[k].checked);
        try { await http('PUT', '/api/password-policy', o); toast('Politika kaydedildi'); route(); } catch (x) { toast(x.message); }
      };
    });
    const n = (k, l) => `<label>${l}<input type="number" name="${k}" value="${p[k]}" ${can('SecurityAdmin') ? '' : 'disabled'}></label>`;
    const c = (k, l) => `<label><input type="checkbox" name="${k}" ${p[k] ? 'checked' : ''} ${can('SecurityAdmin') ? '' : 'disabled'}> ${l}</label>`;
    return `${p.isSample ? '<div class="banner bad">Bu bir ÖRNEK TEST PROFİLİDİR. DenizBank parola politikasının gerçek değerleri henüz verilmedi.</div>' : ''}
      <div class="card"><h2>Parola politikası</h2><form id="pp">
      <div class="row"><label>Profil adı<input name="name" value="${esc(p.name)}" required></label>${c('isSample', 'Örnek/test profili')}</div>
      <h3>Uzunluk ve karmaşıklık</h3><div class="row">${n('minLength', 'En az uzunluk')}${c('requireUpper', 'Büyük harf')}${c('requireLower', 'Küçük harf')}${c('requireDigit', 'Rakam')}${c('requireSpecial', 'Özel karakter')}${c('disallowUsername', 'Kullanıcı adını içeremez')}</div>
      <h3>Geçmiş ve süre</h3><div class="row">${n('historyCount', 'Parola geçmişi (adet)')}${n('maxAgeDays', 'Geçerlilik (gün, 0=sınırsız)')}${n('tempPasswordValidityMinutes', 'Geçici parola süresi (dk)')}</div>
      <h3>Hatalı deneme ve kilitlenme</h3><div class="row">${n('maxFailedAttempts', 'Hatalı deneme sınırı')}${n('lockoutMinutes', 'Kilit süresi (dk)')}</div>
      ${can('SecurityAdmin') ? '<p><button class="primary">Kaydet</button></p>' : '<p class="muted">Değiştirmek için SecurityAdmin rolü gerekir.</p>'}
      <p class="muted">Son güncelleme: ${fmt(p.updatedAt)} · ${esc(p.updatedBy ?? '')}</p></form></div>`;
  },

  async uclar() {
    const eps = await http('GET', '/api/endpoints');
    setTimeout(() => {
      $('#ef').onsubmit = async (e) => { e.preventDefault(); try { await http('POST', '/api/endpoints', { ...formData(e.target), verifyByReadBack: e.target.verifyByReadBack.checked }); toast('Uç nokta eklendi'); route(); } catch (x) { toast(x.message); } };
      main.querySelectorAll('[data-scan]').forEach(b => b.onclick = async () => {
        try { const r = await http('POST', `/api/endpoints/${b.dataset.scan}/scan-hostkey`); if (confirm(`Gözlenen host key:\n${r.observed}\n\nPartnerle bant dışı doğruladıysanız sabitlensin mi?`)) { await http('PUT', `/api/endpoints/${b.dataset.scan}/pin`, { hostKeySha256: r.observed }); route(); } } catch (x) { toast(x.message); }
      });
      main.querySelectorAll('[data-push]').forEach(b => b.onclick = async () => {
        const p = prompt('Gönderilecek dosya (kurum köküne göre yol)', '/outbox/'); if (!p) return;
        const r = await http('POST', `/api/endpoints/${b.dataset.push}/push`, { localPath: p }); toast(r.success ? `Gönderildi, SHA-256 ${r.sha256}` : `Başarısız: ${r.result} ${r.error}`);
      });
      main.querySelectorAll('[data-pull]').forEach(b => b.onclick = async () => {
        const p = prompt('Uzak dosya adı'); if (!p) return;
        const r = await http('POST', `/api/endpoints/${b.dataset.pull}/pull`, { remoteName: p, localFolder: '/inbox' }); toast(r.success ? `Alındı, SHA-256 ${r.sha256}` : `Başarısız: ${r.result} ${r.error}`);
      });
    });
    return `<div class="card"><h2>Partner SFTP uç noktaları (banka → partner)</h2>
      ${table([['Ad', e => `${esc(e.name)}<div class="muted">${esc(orgName(e.organizationId))}</div>`], ['Adres', e => `${esc(e.username)}@${esc(e.host)}:${e.port}<div class="mono">${esc(e.remoteDirectory)}</div>`],
        ['Sabitlenmiş host key', e => e.hostKeySha256 ? `<span class="mono">${esc(e.hostKeySha256)}</span>` : '<span class="badge bad">yok — bağlantı kurulmaz</span>'],
        ['', e => `<div class="row"><button class="small" data-scan="${e.id}">Host key tara/sabitle</button><button class="small" data-push="${e.id}">Gönder</button><button class="small" data-pull="${e.id}">Al</button></div>`]], eps)}
      <h3>Yeni uç nokta</h3><form class="inline" id="ef">
        <label>Kurum<select name="organizationId">${orgOptions()}</select></label><label>Ad<input name="name" required></label>
        <label>Host<input name="host" required></label><label>Port<input name="port" type="number" value="22"></label>
        <label>Kullanıcı<input name="username" required></label><label>Parola<input name="password" type="password" autocomplete="new-password"></label>
        <label>Özel anahtar yolu<input name="privateKeyPath"></label><label>Host key (SHA256:…)<input name="hostKeySha256"></label>
        <label>Uzak klasör<input name="remoteDirectory" value="/"></label><label><input type="checkbox" name="verifyByReadBack" checked> Geri okuyarak doğrula</label>
        <button class="primary">Ekle</button></form></div>`;
  },

  async audit(params) {
    const t = params.get('type') || '';
    const rows = await http('GET', `/api/audit?take=500${t ? `&type=${t}` : ''}`);
    const types = ['', 'LoginSuccess', 'LoginFailure', 'AccountLocked', 'Upload', 'Download', 'UploadIncomplete', 'AccessDenied', 'CutoverTriggered', 'CutoverCompleted', 'CutoverAttemptFailed', 'CutoverStalled', 'HostKeyMismatch', 'WorkflowStep', 'PasswordChanged', 'TempPasswordIssued', 'ServiceAccountActivated', 'AdminChange'];
    setTimeout(() => $('#at').onchange = (e) => location.hash = `audit?type=${e.target.value}`);
    return `<div class="card"><h2>Audit</h2><p class="muted">Aynı olaylar SIEM için RFC 5424 syslog / JSON satırları olarak da yazılır (foType: 3 = upload, 1 = download).</p>
      <label>Tür<select id="at">${types.map(x => `<option ${x === t ? 'selected' : ''}>${x}</option>`).join('')}</select></label>
      ${table([['Zaman', a => fmt(a.time)], ['Tür', a => esc(a.type) + (a.foType ? ` <span class="badge">${a.foType}</span>` : '')], ['Kullanıcı', a => esc(a.username)],
        ['Kanal', a => esc(a.channel)], ['IP', a => esc(a.sourceIp)], ['Ayrıntı', a => esc(a.detail), 'mono']], rows)}</div>`;
  }
};

function transferTable(rows) {
  return table([['Başlangıç', t => fmt(t.startedAt)], ['Kurum', t => esc(t.organizationCode)], ['Kullanıcı', t => esc(t.username)],
    ['Yön', t => `${esc(t.direction)}<div class="muted">${esc(t.operation)} · ${esc(t.channel)}</div>`], ['Dosya', t => esc(t.path), 'mono'],
    ['Boyut', t => bytes(t.bytes)], ['SHA-256', t => esc(t.sha256 ?? ''), 'mono'], ['Sonuç', t => badge(t.result) + (t.error ? `<div class="muted">${esc(t.error)}</div>` : '')],
    ['Uzak', t => esc(t.remoteHost ?? ''), 'mono']], rows);
}

async function route() {
  const [name, qs] = (location.hash.slice(1) || 'ozet').split('?');
  document.querySelectorAll('nav a').forEach(a => a.classList.toggle('active', a.getAttribute('href') === '#' + name));
  try { main.innerHTML = await (views[name] || views.ozet)(new URLSearchParams(qs || '')); }
  catch (e) { if (e.status === 401) loginView(); else main.innerHTML = `<div class="banner bad">${esc(e.message)}</div>`; }
}

async function boot() {
  try { me = await http('GET', '/api/me'); } catch { return loginView(); }
  $('#who').textContent = `${me.name} · ${me.roles.join(', ')}`;
  $('#nav').hidden = false; $('#logout').hidden = false;
  $('#logout').onclick = async () => { await http('POST', '/api/auth/logout'); loginView(); };
  await loadOrgs();
  route();
}
window.addEventListener('hashchange', () => me && route());
boot();
