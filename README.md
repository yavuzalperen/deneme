# Geçit MFT

Geçit MFT, DenizBank için kurum içinde çalışan bir SFTP ve dosya iş akışı ürünüdür. İşlevsel referansı FileOrbis Smart SFTP, FTP/SFTP Add-On ve Workflow Add-On'dur. Kod ve arayüz özgündür.

- **SFTP sunucusu:** Partnerler bankaya bağlanır. Erişim kurum, kullanıcı, servis hesabı, SSH anahtarı, klasör ve işlem bazında yetkilendirilir.
- **SFTP istemcisi:** Banka partnere bağlanır. Partnerin host key'i sabitlenir.
- **Workflow:** Desteklenen aksiyonlar SandboxScan, Copy, Move, Delete, CreateFolder, Encrypt, Decrypt, Compress ve Extract. Akış idempotenttir, aynı dosya ikinci kez teslim edilmez.
- **İlk başarılı girişte eski SFTP erişimini otomatik kapatma:** Bankanın kapatma servisine imzalı bir API çağrısı gider. Eski sistem kapatmayı doğrulayana kadar yeni sistemde dosya erişimi açılmaz.
- **Parola politikası ve aktivasyon:** Süreli, tek kullanımlık geçici parola ile ilk girişte zorunlu değişim. Değişim SFTP, `passwd` komutu ve web portal üzerinden yapılabilir. Servis hesapları dört göz onayıyla aktive edilir.
- **`gecit-migrate`:** Eski sistem dışa aktarımı için önizleme, eşleme, içe aktarım ve Copy/Move adımlarının otomatik üretimi. Hata raporu ve mutabakat üretir, tekrar çalıştırmada kayıt çoğalmaz.

| Belge | İçerik |
|---|---|
| [docs/requirements.md](docs/requirements.md) | Kaynaklı gereksinim matrisi, FileOrbis karşılıkları, tedarikçi soruları |
| [docs/spec.md](docs/spec.md) | Ürün ve teknik spesifikasyon, API sözleşmeleri (kapatma, sandbox) |
| [docs/architecture.md](docs/architecture.md) | Mimari, teknoloji seçimi, bilinen kısıtlar |
| [docs/report.md](docs/report.md) | Teslim raporu: gereksinim → kod → test → sonuç |

## Gereksinimler

- Linux. Eski ve partner SFTP sunucuları gerçek OpenSSH ve işletim sistemi hesapları kullandığı için `root` gerekir.
- .NET 10 SDK.
- Node.js 22 (web arayüzü için; `npm ci` ilk çalıştırmada bağımlılıkları kurar).
- `openssh-server`, `openssh-client`, `sshpass`, `expect`, `python3`, `curl`.
- SQL Server 2022/2025. Şu üç yoldan biri yeterlidir:
  - yerel kurulum (`mssql-server`),
  - Docker,
  - `GECIT_SQL` ortam değişkeninde bir bağlantı dizesi.

Ubuntu 24.04 için:

```bash
sudo apt-get install -y dotnet-sdk-10.0 openssh-server openssh-client sshpass expect python3 curl
```

## Tek komutla başlatma

```bash
sudo ./run.sh up
```

Bu komut sırasıyla şunları yapar:

1. SQL Server'ı başlatır veya mevcut olanı kullanır.
2. Çözümü .NET 10 ile derler.
3. Aşağıdaki bileşenleri ayağa kaldırır.

| Bileşen | Adres |
|---|---|
| Web arayüzü: Next.js + Ant Design. Yönetim (`/`), partner portalı (`/portal`) | http://127.0.0.1:3000 |
| Geçit MFT REST API | http://127.0.0.1:8080/api |
| Geçit MFT SFTP | `sftp -P 2222 <kullanıcı>@127.0.0.1` |
| Eski SFTP sistemi (OpenSSH) | :2223 |
| Partner SFTP sunucusu (OpenSSH, giden transfer testleri için) | :2224 |
| Eski erişim kapatma servisi: bankanın servisi için örnek uygulama (`tools/Gecit.LegacyCloser`) | http://127.0.0.1:5080 |
| Test tarama servisi (`tools/Gecit.FakeSandbox`, **gerçek tarayıcı değildir**) | http://127.0.0.1:5090 |

Demo yönetici hesapları yalnızca Development ortamında `appsettings.Development.json` dosyasından yüklenir:

- `admin` / `Demo-Admin-2026!` (Admin, Operator, SecurityAdmin)
- `approver` / `Demo-Approver-2026!` (Approver)

Servis sırları (closer token, HMAC, sandbox token, SA parolası) ilk çalıştırmada rastgele üretilir ve `data/.env.local` dosyasına izin 600 ile yazılır.

Diğer komutlar:

```bash
sudo ./run.sh status
```

```bash
sudo ./run.sh down
```

Docker kullanılabilen bir makinede alternatif olarak `cp .env.example .env` ile ortam dosyasını oluşturup değerleri değiştirin, sonra şunu çalıştırın:

```bash
docker compose up --build
```

Bu komut `web` servisini de (Next.js standalone, :3000) ayağa kaldırır.

Not: Docker Compose dosyaları bu geliştirme ortamında Docker daemon olmadığı için **çalıştırılarak doğrulanmadı**. Uçtan uca test paketi yerel kip (`./run.sh up`) için yazıldı.

## Testler ve demo

```bash
sudo ./run.sh test
```

Bu komut uçtan uca senaryoları ve ardından xUnit birim ve SQL Server entegrasyon testlerini çalıştırır. Uçtan uca senaryolar standart OpenSSH `sftp`/`ssh` istemcisiyle çalışır. Yalnızca uçtan uca senaryoları çalıştırmak için:

```bash
sudo ./run.sh demo
```

Tek bir senaryo dosyasını çalıştırmak için:

```bash
sudo e2e/run-all.sh e2e/tests/30-cutover.sh
```

| Dosya | Senaryolar |
|---|---|
| `e2e/tests/10-sftp.sh` | E2E-01 büyük dosya (varsayılan 512 MB, `BIG_MB`) ve SHA-256, E2E-03 partner izolasyonu, E2E-04 yarım yükleme, E2E-20 transfer arama |
| `e2e/tests/20-outbound.sh` | E2E-02 giden push/pull ve checksum, E2E-05 host key uyuşmazlığı |
| `e2e/tests/30-cutover.sh` | E2E-06 **kritik test** (A/B kullanıcıları, açık eski oturum), E2E-07 kurum kapsamı, E2E-08 kapatma sonrası yanıt kaybı, E2E-09 eşzamanlı girişler, E2E-10 başarısız giriş ve kilitlenme, E2E-18 yeniden başlatma |
| `e2e/tests/40-activation.sh` | E2E-11 SFTP aktivasyonu ve `passwd`, E2E-12 web aktivasyonu, E2E-13 servis hesabı (dört göz) |
| `e2e/tests/50-workflow.sh` | E2E-14 kabul akışı, E2E-15 fail-closed tarama, E2E-16 çökme sonrası tekrar çalıştırmada ikinci teslimat olmaması |
| `e2e/tests/60-migration.sh` | E2E-17 önizleme, içe aktarım, 150 işten otomatik adım üretimi, hata raporu, mutabakat, tekrar çalıştırma, Move kipi |
| `e2e/tests/90-logs.sh` | E2E-19 loglarda ve audit'te parola bulunmadığının kontrolü, SIEM alanları |

`e2e/ui/ui-test.cjs` dosyası web arayüzünü Playwright (Chromium) ile test eder. Testin kapsamı: yönetim girişi, 11 sayfa, arayüzden kurum, kullanıcı, yetki ve geçici parola oluşturma, portalda zorunlu parola değişimi, dosya yükleme ve indirme, transfer arama, workflow adımlarını sıralama ve kaydetme, konsol hataları. Yalnızca bu testi çalıştırmak için:

```bash
sudo ./run.sh ui-test
```

Sonuçlar `e2e/out/results.txt` dosyasına, ekran görüntüleri `e2e/out/ui/` klasörüne yazılır.

## Örnek kullanım

### Partner kullanıcısını aktive etme (yalnızca standart OpenSSH)

Yönetim ekranında (http://127.0.0.1:3000) kurum ve kullanıcı oluşturun, ardından **Geçici parola**'ya basın. Parola e-posta veya SMS ile gider. Geliştirme ortamında ileti `data/gecit/outbox/` klasörüne yazılır. Kullanıcı ilk bağlantıda geçici parolayı ve yeni parolayı girer:

```bash
sftp -P 2222 kullanici@127.0.0.1
```

`password` yöntemi dışında bir kimlik doğrulama yöntemi desteklemeyen istemciler için parola değişimi:

```bash
ssh -p 2222 kullanici@127.0.0.1 passwd
```

### Migration

Mevcut eski sistem dışa aktarımının içe aktarılmaya hazır olup olmadığını önizleyin:

```bash
dotnet src/Gecit.Migrate/bin/Release/net10.0/Gecit.Migrate.dll preview --export samples/legacy-export --files
```

İçe aktarın:

```bash
dotnet src/Gecit.Migrate/bin/Release/net10.0/Gecit.Migrate.dll import --export samples/legacy-export --files
```

Kaynak ile hedefi karşılaştırın:

```bash
dotnet src/Gecit.Migrate/bin/Release/net10.0/Gecit.Migrate.dll reconcile --export samples/legacy-export
```

Bu komutlar için `ConnectionStrings__Gecit` ve `Gecit__DataRoot` ortam değişkenleri tanımlı olmalıdır.

- `ConnectionStrings__Gecit`: SQL Server bağlantı dizesi. `./run.sh up` yerel kipte bunu `Server=127.0.0.1,1433;Database=Gecit;User Id=sa;Password=<SA parolası>;TrustServerCertificate=True;Encrypt=False` olarak kurar. SA parolası `data/.env.local` dosyasındaki `GECIT_SA_PASSWORD` değeridir. Yerel SQL Server kurulumunda ise `/var/opt/mssql/.gecit-sa` dosyasındadır.
- `Gecit__DataRoot`: Geçit veri kökü. Yerel kipte `data/gecit` klasörüdür.

Raporlar `reports/` klasörüne yazılır.

## Depo düzeni

```
src/Gecit.Core        varlıklar, EF Core (SQL Server), kimlik, parola, cutover, workflow, migration servisleri
src/Gecit.Server      SSH/SFTP sunucusu, giden SFTP istemcisi, REST API, işçiler
web/                  Next.js 16 + Ant Design 6 web arayüzü (yönetim ekranları ve partner portalı)
src/Gecit.Migrate     gecit-migrate komut satırı aracı
tools/                LegacyCloser (bankanın kapatma servisi için örnek uygulama), FakeSandbox (test tarama servisi)
tests/Gecit.Tests     xUnit birim ve SQL Server entegrasyon testleri
e2e/                  OpenSSH istemcili uçtan uca senaryolar, e2e/ui: Playwright arayüz testi
samples/legacy-export örnek eski sistem dışa aktarımı (bilerek hatalı kayıtlar içerir)
```
