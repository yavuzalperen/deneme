// Shared helpers (no framework, no build step).
export const $ = (s, el = document) => el.querySelector(s);
export const esc = (v) => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
export const fmt = (d) => d ? new Date(d.endsWith('Z') ? d : d + 'Z').toLocaleString('tr-TR') : '';
export const bytes = (n) => n == null ? '' : n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(1)} KB` : n < 1073741824 ? `${(n / 1048576).toFixed(1)} MB` : `${(n / 1073741824).toFixed(2)} GB`;

export function toast(msg) {
  const t = $('#toast'); t.textContent = msg; t.style.display = 'block';
  clearTimeout(t._h); t._h = setTimeout(() => t.style.display = 'none', 5000);
}

export async function http(method, url, body, isForm) {
  const opt = { method, headers: { 'X-Gecit-Csrf': '1' }, credentials: 'same-origin' };
  if (body !== undefined) {
    if (isForm) opt.body = body; else { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(body); }
  }
  const r = await fetch(url, opt);
  const text = await r.text();
  let data; try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  if (!r.ok) { const e = new Error(typeof data === 'string' ? data : (data?.errors?.join(' ') || data?.error || data?.title || r.statusText)); e.status = r.status; throw e; }
  return data;
}

export function badge(v) {
  const ok = ['Success', 'Completed', 'Succeeded', 'Active', 'AlreadyDelivered', 'clean'];
  const warn = ['InProgress', 'Pending', 'Running', 'Triggered', 'ClosureRequested', 'PendingActivation', 'Incomplete', 'Blocked', 'Skipped'];
  const cls = ok.includes(v) ? 'ok' : warn.includes(v) ? 'warn' : 'bad';
  return `<span class="badge ${cls}">${esc(v)}</span>`;
}

export function table(cols, rows) {
  return `<div class="table-wrap"><table><thead><tr>${cols.map(c => `<th>${esc(c[0])}</th>`).join('')}</tr></thead><tbody>${
    rows.length ? rows.map(r => `<tr>${cols.map(c => `<td class="${c[2] || ''}">${c[1](r)}</td>`).join('')}</tr>`).join('')
      : `<tr><td colspan="${cols.length}" class="muted">Kayıt yok</td></tr>`}</tbody></table></div>`;
}

export function formData(form) {
  const o = {};
  for (const el of form.elements) {
    if (!el.name) continue;
    if (el.type === 'checkbox') o[el.name] = el.checked;
    else if (el.type === 'number') o[el.name] = el.value === '' ? null : Number(el.value);
    else o[el.name] = el.value === '' ? null : el.value;
  }
  return o;
}
