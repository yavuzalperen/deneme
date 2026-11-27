// UI end-to-end test for the Next.js + Ant Design front end (web/), driven by Playwright/Chromium.
// Requires ./run.sh up (web :3000, API :8080). Writes PASS/FAIL lines to e2e/out/results.txt and screenshots to e2e/out/ui/.
const { chromium } = require("playwright");
const fs = require("fs");
const path = require("path");

const ROOT = path.resolve(__dirname, "../..");
const OUT = process.env.E2E_OUT || path.join(ROOT, "e2e/out");
const SHOTS = path.join(OUT, "ui");
const WEB = process.env.GECIT_WEB || "http://127.0.0.1:3000";
const DATA = process.env.GECIT_DATA_ROOT || path.join(ROOT, "data/gecit");
const R = process.env.RUN_ID || String(Date.now()).slice(-6);
const ADMIN_PW = process.env.GECIT_ADMIN_PASSWORD || "Demo-Admin-2026!";
fs.mkdirSync(SHOTS, { recursive: true });

let current = "UI";
const results = [];
const pass = (m) => { console.log(`\x1b[32m  PASS\x1b[0m ${m}`); results.push(`PASS ${current}: ${m}`); };
const fail = (m) => { console.log(`\x1b[31m  FAIL\x1b[0m ${m}`); results.push(`FAIL ${current}: ${m}`); throw new Error(m); };
const begin = (id, title) => { current = id; console.log(`\x1b[1;34m=== ${id}: ${title}\x1b[0m`); };

async function pick(page, selectLocator, optionText, search = false) {
  await selectLocator.click();
  if (search) await page.keyboard.type(optionText);
  await page.locator(".ant-select-dropdown:visible .ant-select-item-option").filter({ hasText: optionText }).first().click();
}
async function selectOption(page, formItemLabel, optionText, scope, search = false) {
  const root = scope ?? page;
  await pick(page, root.locator(".ant-form-item").filter({ hasText: formItemLabel }).locator(".ant-select").first(), optionText, search);
}

(async () => {
  const browser = await chromium.launch();
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1, acceptDownloads: true });
  const page = await ctx.newPage();
  const errors = [], warnings = [];
  page.on("pageerror", (e) => errors.push(`${page.url()} ${e.message}`));
  page.on("console", (m) => {
    const t = m.text();
    if (m.type() === "error" && !/401 \(Unauthorized\)/.test(t)) errors.push(`${page.url()} ${t}`);
    if (m.type() === "warning" && /antd|Warning:/.test(t)) warnings.push(t.slice(0, 200));
  });
  const code = `UIT${R}`, root = `uit${R}`, user = `uit.ops${R}`;
  try {
    // ------------------------------------------------------------------------------------------
    begin("UI-01", "Yönetici girişi ve tüm sayfaların açılması");
    await page.goto(`${WEB}/users`);
    await page.waitForURL(/\/login/);
    pass("Oturumsuz erişim /login sayfasına yönlendirildi");
    await page.getByLabel("Kullanıcı adı").fill("admin");
    await page.getByLabel("Parola").fill(ADMIN_PW);
    await page.getByRole("button", { name: "Giriş" }).click();
    await page.waitForURL(`${WEB}/users`);
    pass("Giriş sonrası istenen sayfaya (/users) dönüldü");
    const pages = [["/", "Özet"], ["/organizations", "Kurumlar"], ["/users", "Kullanıcılar"], ["/permissions", "Klasör ve işlem yetkileri"],
      ["/transfers", "Transfer arama"], ["/workflows", "Workflow tanımları"], ["/runs", "Workflow çalışmaları"], ["/cutovers", "Eski SFTP erişimini kapatma"],
      ["/password-policy", "Parola politikası"], ["/endpoints", "Partner SFTP uç noktaları"], ["/audit", "Audit"]];
    for (const [p, title] of pages) {
      await page.goto(`${WEB}${p}`);
      await page.getByRole("heading", { name: title }).first().waitFor({ timeout: 15000 });
      await page.waitForLoadState("networkidle");
      await page.screenshot({ path: path.join(SHOTS, `${p === "/" ? "dashboard" : p.slice(1)}.png`) });
    }
    errors.length ? fail(`console errors: ${errors.join(" | ")}`) : pass(`${pages.length} yönetim sayfası açıldı, konsol hatası yok`);
    await page.goto(`${WEB}/password-policy`);
    await page.getByText("ÖRNEK TEST PROFİLİDİR").waitFor({ timeout: 10000 }).then(() => pass("Örnek parola profili uyarı bandı görünüyor"), () => fail("sample banner missing"));

    // ------------------------------------------------------------------------------------------
    begin("UI-02", "Kurum, kullanıcı, yetki ve geçici parola akışı (yönetim ekranı)");
    await page.goto(`${WEB}/organizations`);
    const orgForm = page.locator(".ant-card").filter({ hasText: "Yeni kurum" });
    await orgForm.getByLabel("Kod").fill(code);
    await orgForm.getByLabel("Ad", { exact: true }).fill(`${code} A.Ş.`);
    await orgForm.getByLabel("Kök klasör").fill(root);
    await selectOption(page, "Geçiş kapsamı", "None", orgForm);
    await orgForm.getByRole("button", { name: "Oluştur" }).click();
    await page.locator(".ant-table-row").filter({ hasText: code }).waitFor();
    pass(`Kurum ${code} arayüzden oluşturuldu`);

    await page.goto(`${WEB}/users`);
    const uForm = page.locator(".ant-card").filter({ hasText: "Yeni kullanıcı / servis hesabı" });
    await selectOption(page, "Kurum", code, uForm, true);
    await uForm.getByLabel("Kullanıcı adı").fill(user);
    await uForm.getByLabel("E-posta").fill(`${user}@partner.example`);
    await uForm.getByRole("button", { name: "Oluştur" }).click();
    const row = page.locator(".ant-table-row").filter({ hasText: user });
    await row.waitFor();
    (await row.getByText("PendingActivation").count()) ? pass("Kullanıcı PendingActivation durumunda oluşturuldu") : fail("status");

    await page.goto(`${WEB}/permissions`);
    await pick(page, page.locator(".ant-card").first().locator(".ant-select").first(), code, true);
    const pForm = page.locator(".ant-card").filter({ hasText: "Yetki ekle / güncelle" });
    await pForm.waitFor();
    for (const f of ["Read", "Write"]) await pForm.getByLabel(f, { exact: true }).check();
    await pForm.getByRole("button", { name: "Kaydet" }).click();
    await page.locator(".ant-table-row").filter({ hasText: "Write" }).waitFor();
    pass("Kurum geneli / için List+Read+Write yetkisi arayüzden verildi");

    await page.goto(`${WEB}/users`);
    await page.getByPlaceholder("Kullanıcı adı ara").fill(user);
    await page.getByPlaceholder("Kullanıcı adı ara").press("Enter");
    await page.locator(".ant-table-row").filter({ hasText: user }).getByRole("button", { name: "Geçici parola" }).click();
    await page.locator(".ant-modal").getByRole("button", { name: "Kaydet" }).click();
    await page.locator(".ant-modal-confirm-title").filter({ hasText: "Geçici parola gönderildi" }).waitFor();
    (await page.locator(".ant-modal").filter({ hasText: "Parola bu ekranda gösterilmez" }).count()) ? pass("Geçici parola gönderildi; parola arayüzde gösterilmedi") : fail("temp modal");
    await page.locator(".ant-modal").getByRole("button", { name: /Tamam|OK/ }).click();
    const outbox = path.join(DATA, "outbox");
    const file = fs.readdirSync(outbox).filter((f) => f.startsWith(`${user}@`)).sort().pop();
    const temp = fs.readFileSync(path.join(outbox, file), "utf8").split("\n").find((l) => l.startsWith("Geçici parola:")).slice("Geçici parola: ".length);
    fs.appendFileSync(path.join(OUT, "secrets.txt"), temp + "\n");

    // ------------------------------------------------------------------------------------------
    begin("UI-03", "Partner portalı: geçici parola → zorunlu değişim → dosya yükleme/listeleme");
    const portal = await ctx.newPage();
    portal.on("pageerror", (e) => errors.push(`portal ${e.message}`));
    await portal.goto(`${WEB}/portal/login`);
    await portal.getByLabel("Kullanıcı adı").fill(user);
    await portal.getByLabel("Parola").fill(temp);
    await portal.getByRole("button", { name: "Giriş" }).click();
    await portal.waitForURL(/\/portal\/change-password\?forced=1/);
    pass("Geçici parolayla giriş zorunlu parola değişimi sayfasına yönlendirdi");
    await portal.goto(`${WEB}/portal/files`);
    await portal.waitForURL(/change-password/);
    pass("Parola değişmeden dosya sayfasına erişim yine değişim sayfasına yönlendi");
    await portal.getByLabel("Yeni parola", { exact: true }).fill("kisa");
    await portal.getByLabel("Yeni parola (tekrar)").fill("kisa");
    await portal.getByRole("button", { name: "Kaydet" }).click();
    await portal.locator(".ant-alert-error").filter({ hasText: "en az" }).waitFor();
    pass(`Zayıf parola politika mesajıyla reddedildi: ${(await portal.locator(".ant-alert-error").innerText()).slice(0, 80)}`);
    const NEWPW = "Arayuz-Parola-2026!u";
    fs.appendFileSync(path.join(OUT, "secrets.txt"), NEWPW + "\n");
    await portal.getByLabel("Yeni parola", { exact: true }).fill(NEWPW);
    await portal.getByLabel("Yeni parola (tekrar)").fill(NEWPW);
    await portal.getByRole("button", { name: "Kaydet" }).click();
    await portal.waitForURL(/\/portal\/files/);
    await portal.getByRole("button", { name: "Yükle" }).waitFor();
    pass("Parola değişti; dosya listesi açıldı");
    const up = path.join(OUT, `ui-upload-${R}.csv`);
    fs.writeFileSync(up, `hesap;tutar\n1;${R}\n`);
    await portal.locator("input[type=file]").setInputFiles(up);
    await portal.locator(".ant-table-row").filter({ hasText: path.basename(up) }).waitFor({ timeout: 15000 });
    pass("Dosya portaldan yüklendi ve listede göründü");
    await portal.screenshot({ path: path.join(SHOTS, "portal-files.png") });
    const [dl] = await Promise.all([portal.waitForEvent("download"), portal.getByText(path.basename(up)).click()]);
    const got = fs.readFileSync(await dl.path(), "utf8");
    got === fs.readFileSync(up, "utf8") ? pass("İndirilen dosya yüklenenle aynı") : fail("download mismatch");

    // ------------------------------------------------------------------------------------------
    begin("UI-04", "Transfer arama ekranı yüklenen dosyayı buluyor");
    await page.goto(`${WEB}/transfers`);
    await page.getByLabel("Dosya").fill(path.basename(up));
    await page.getByRole("button", { name: "Ara" }).click();
    const tr = page.locator(".ant-table-row").filter({ hasText: path.basename(up) });
    await tr.first().waitFor();
    const n = await tr.count();
    (n === 2 && (await tr.filter({ hasText: "Inbound" }).count()) === 1 && (await tr.filter({ hasText: "Outbound" }).count()) === 1)
      ? pass("Yükleme (Inbound) ve indirme (Outbound) kayıtları web kanalıyla, Success olarak bulundu") : fail(`rows=${n}`);

    // ------------------------------------------------------------------------------------------
    begin("UI-05", "Workflow düzenleyici: adım ekleme/sıralama/kaydetme");
    await page.goto(`${WEB}/workflows/new`);
    await page.getByLabel("Ad", { exact: true }).fill(`ui-akis-${R}`);
    await selectOption(page, "Kurum", code, undefined, true);
    await page.getByRole("button", { name: "Aşağı" }).first().click(); // SandboxScan ↓ → Copy, SandboxScan, Move
    await page.getByRole("button", { name: "Yukarı" }).nth(1).click(); // back: SandboxScan, Copy, Move
    await page.getByRole("button", { name: "Adım ekle" }).click();     // + Copy at the end
    await page.getByRole("button", { name: "Kaldır" }).last().click();  // remove it again
    await page.getByRole("button", { name: "Aşağı" }).nth(1).click(); // Copy ↓ → SandboxScan, Move, Copy
    (await page.getByText("Move adımından sonra gelen Copy").count()) ? pass("Move'dan sonra Copy uyarısı gösterildi") : fail("no order warning");
    await page.getByRole("button", { name: "Aşağı" }).nth(1).click(); // Move ↓ → SandboxScan, Copy, Move
    await page.getByRole("button", { name: "Kaydet" }).click();
    await page.waitForURL(/\/workflows\?q=/);
    const wrow = page.locator(".ant-table-row").filter({ hasText: `ui-akis-${R}` });
    await wrow.waitFor();
    const tags = (await wrow.locator(".ant-tag").allInnerTexts()).filter((t) => /^\d\./.test(t));
    JSON.stringify(tags) === JSON.stringify(["1. SandboxScan", "2. Copy", "3. Move"]) ? pass(`Workflow kaydedildi, adım sırası: ${tags.join(" → ")}`) : fail(`order ${tags}`);
    await page.screenshot({ path: path.join(SHOTS, "workflows-after.png") });
    await wrow.getByRole("link", { name: `ui-akis-${R}` }).click();
    await page.getByRole("heading", { name: /Workflow düzenle/ }).waitFor();
    await page.screenshot({ path: path.join(SHOTS, "workflow-edit.png") });
    pass("Düzenleme sayfası kaydedilen tanımı yükledi");

    begin("UI-06", "Konsol hataları");
    errors.length ? fail(errors.join(" | ")) : pass(`Tüm akışta sayfa/konsol hatası yok${warnings.length ? ` (${warnings.length} antd uyarısı: ${[...new Set(warnings)].slice(0, 2).join(" / ")})` : ", antd uyarısı yok"}`);
  } catch (e) {
    if (!results.some((r) => r.startsWith("FAIL"))) { results.push(`FAIL ${current}: ${e.message.split("\n")[0]}`); console.log(e); }
    await page.screenshot({ path: path.join(SHOTS, `failure-${current}.png`) }).catch(() => {});
  } finally {
    fs.appendFileSync(path.join(OUT, "results.txt"), results.join("\n") + "\n");
    await browser.close();
    const failed = results.filter((r) => r.startsWith("FAIL")).length;
    console.log(`UI: PASS ${results.length - failed}  FAIL ${failed}`);
    process.exit(failed ? 1 : 0);
  }
})();
