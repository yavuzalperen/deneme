# Geçit MFT — Mimari

Tarih: 2026-11-27 · İlgili: [spec.md](spec.md), [requirements.md](requirements.md)

## 1. Teknoloji seçimi

| Katman | Seçim | Gerekçe |
|---|---|---|
| Çalışma zamanı | .NET 10 (LTS) | Banka talebi (2026-11-27) |
| Veritabanı | Microsoft SQL Server 2025 (yerelde Developer Edition), EF Core 10 (`Microsoft.EntityFrameworkCore.SqlServer`) | Banka talebi: SQL. Benzersiz indeks, `rowversion` ve koşullu `UPDATE` ile eşzamanlılık. |
| SSH taşıma katmanı (sunucu) | `Microsoft.DevTunnels.Ssh` 3.12 (MIT, Microsoft) | Microsoft Dev Tunnels ve Visual Studio Codespaces'te üretimde kullanılan, sunucu tarafını destekleyen, bakımı süren olgun bir SSH-2 uygulaması. Anahtar değişimi, şifreleme, MAC, `password`, `publickey` ve `keyboard-interactive` bu kitaplıktadır. |
| SFTP protokolü (sunucu) | Geçit içinde SFTP v3 alt sistemi (`Gecit.Server/Sftp`) | Kitaplık SFTP alt sistemini içermez. Dosya erişim kapısı, hazırlık alanı, artımlı hash ve audit gereksinimleri protokol katmanında tam kontrol gerektirir. Uygulama `draft-ietf-secsh-filexfer-02`'yi izler. OpenSSH 9.6 `sftp` istemcisiyle test edildi. |
| SFTP istemcisi (giden) | `SSH.NET` 2025.x (Renci, MIT) | .NET'teki en yaygın ve olgun SFTP istemcisi. `HostKeyReceived` olayıyla parmak izi sabitleme yapılır. |
| API | ASP.NET Core 10 minimal API, cookie kimlik doğrulama (HttpOnly, SameSite=Strict), CSRF başlığı | — |
| Web arayüzü | Next.js 16 (App Router, TypeScript), React 19, Ant Design 6 (tr_TR yerelleştirme) | Banka talebi (2026-11-27). Next.js `/api/*` ve `/portal/api/*` isteklerini aynı origin üzerinden backend'e yönlendirir (rewrite). Böylece backend'in cookie ve CSRF modeli değişmez, CORS açılmaz. |
| Parola hash | PBKDF2-HMAC-SHA512 (`Rfc2898DeriveBytes.Pbkdf2`) | FIPS uyumlu yerleşik API |
| Sırların korunması | ASP.NET Data Protection (partner parolaları) | Üretimde HSM veya Key Vault ile anahtar halkası korunur |
| Log | `Microsoft.Extensions.Logging` + JSON konsol + syslog (RFC 5424) audit | SIEM |
| Test | xUnit (birim/entegrasyon), bash + OpenSSH `sftp` (E2E) | Standart istemciyle gerçek protokol testi |

### 1.1 Değerlendirilen alternatifler

| Alternatif | Neden seçilmedi |
|---|---|
| OpenSSH `sshd` + `internal-sftp` (yeni sistemin SFTP sunucusu olarak) | En olgun SFTP sunucusu. Ancak sanal kullanıcılar için işletim sistemi hesabı veya PAM/NSS modülü gerekir. Cutover kapısı (kimlik doğrulama sonrası, dosya işleminden önce bekletme), hazırlık alanı ve dosya bazlı audit, sshd'nin dışına çıkan ek bileşenler ister. Eski sistem simülasyonunda **gerçek** OpenSSH sshd kullanıldı. |
| Rebex File Server (ticari) | Olgun SSH ve SFTP sunucusu, ed25519 destekli. Ticari lisans gerektirir. Üretim kararında ed25519 zorunluysa yalnızca SSH taşıma katmanı (`SftpHost`) değiştirilir. SFTP protokolü, kapı ve audit katmanı aynı kalır. |
| FxSsh | Bakımı zayıf, üretim kullanımı sınırlı |

## 2. Bileşenler

```
                        ┌──────────────────────── Geçit MFT düğümü (Gecit.Server) ────────────────────────┐
 Partner (OpenSSH sftp)│  SftpHost (DevTunnels.Ssh) ──► SftpSubsystem ──► VirtualFileSystem ──► Storage   │
   ───── 2222/tcp ────►│        │ kimlik doğrulama            │ FileAccessGate        (data/storage)      │
                        │        ▼                             ▼                                           │
 Web kullanıcısı       │  AuthService ──► CutoverService ──► CutoverWorker ──HMAC/HTTPS──┐               │
   ── 8080/http ─────► │   (parola/anahtar/KI)  (kayıt)       (kira + backoff)            │               │
   /portal /admin /api │  WorkflowEngine ◄── UploadCompleted olayı                        │               │
                        │      │ SandboxScan ──HTTP──► Tarama servisi                     │               │
                        │  OutboundClient (SSH.NET, host key pin) ──SFTP──► Partner sunucusu              │
                        │  AuditSink ──► SQL + syslog/JSON ──► SIEM                        │               │
                        └──────────────────────────────┬───────────────────────────────────┼───────────────┘
                                                       │ EF Core                           ▼
                                                SQL Server 2025          Bankanın eski erişim kapatma servisi
                                                                         (örnek: Gecit.LegacyCloser)
                                                                                 │ grup ataması + oturum sonlandırma
                                                                                 ▼
                                                                         Eski SFTP sistemi (OpenSSH sshd, 2223/tcp)
```

| Proje | Sorumluluk |
|---|---|
| `src/Gecit.Core` | Varlıklar, `GecitDbContext`, servisler (`AuthService`, `PasswordPolicyService`, `CutoverService`, `WorkflowEngine` ve aksiyonlar, `VirtualFileSystem`, `AuditService`, `TransferService`, `MigrationService`) |
| `src/Gecit.Server` | Barındırıcı: SFTP sunucusu (`SftpHost`, `SftpSubsystem`), REST API, arka plan işçileri (`CutoverWorker`, `WorkflowWorker`), giden SFTP (`OutboundSftpClient`) |
| `web/` | Next.js + Ant Design arayüzü. Yönetim sayfaları: `/`, `/organizations`, `/users`, `/permissions`, `/transfers`, `/workflows`, `/workflows/new`, `/workflows/[id]`, `/runs`, `/runs/[id]`, `/cutovers`, `/password-policy`, `/endpoints`, `/audit`. Portal: `/portal/login`, `/portal/change-password`, `/portal/files`. Yetki kararları backend'de verilir. Arayüz yalnızca rol bazlı gösterim yapar. |
| `src/Gecit.Migrate` | `gecit-migrate` komut satırı aracı (preview / import / reconcile) |
| `tools/Gecit.LegacyCloser` | Bankanın kapatma servisi için **örnek uygulama**. OpenSSH tabanlı eski sistemi `DenyGroups` ve süreç sonlandırma ile kapatır. |
| `tools/Gecit.FakeSandbox` | Tarama sözleşmesinin **test** uygulaması. EICAR ⇒ malicious. Kontrol uç noktasıyla kapalı, timeout ve error kiplerine alınabilir. |
| `tests/Gecit.Tests` | xUnit birim ve SQL Server entegrasyon testleri |
| `e2e/` | OpenSSH `sftp` ile uçtan uca senaryolar |

## 3. Veri modeli (özet)

```
Organization 1─* UserAccount 1─* SshPublicKey
     │                 │ 1─* PasswordHistory, TemporaryCredential
     │                 └─* LegacyIdentity *─1 Organization
     ├─* FolderPermission
     ├─* PartnerEndpoint
     └─* WorkflowDefinition 1─* WorkflowStep
                    WorkflowRun 1─* WorkflowStepRun ; WorkflowRun 1─* Delivery
CutoverRecord (ScopeType, ScopeKey UNIQUE; ClosureId UNIQUE)
Transfer, AuditEvent, PasswordPolicy, AdminUser, MigrationItem (Kind, LegacyKey UNIQUE)
```

Kritik benzersiz indeksler:

- `CutoverRecord(ScopeType, ScopeKey)`: eşzamanlı ilk girişlerde tek kayıt
- `WorkflowRun(IdempotencyKey)`: aynı yükleme için tek run
- `Delivery(RunId, StepOrder)`: tek teslimat
- `MigrationItem(Kind, LegacyKey)`: migration tekrarında çoğalma yok
- `UserAccount(Username)`, `Organization(Code)`, `SshPublicKey(UserId, Fingerprint)`, `LegacyIdentity(LegacyUsername)`

## 4. SSH/SFTP ayrıntıları

- Host key: ECDSA nistp384. İlk açılışta `data/keys/host_ecdsa384` dosyasına PKCS8 olarak yazılır, izinleri 0600'dür. Parmak izi açılışta loglanır ve `/api/system/host-key` üzerinden yayınlanır (partnerlere bant dışı iletim için).
- Algoritmalar: `ecdh-sha2-nistp384/256`, `diffie-hellman-group16-sha512`, `diffie-hellman-group14-sha256`; `aes256-gcm@openssh.com`, `aes256-ctr`; `hmac-sha2-512/256(-etm)`.
- **Bilinen kısıt:** ed25519 anahtarları (istemci ve host) seçilen kitaplıkta desteklenmez. ed25519 anahtarı yüklenmeye çalışılırsa yönetim API'si açık bir hata döner. Partnerlerin ECDSA veya RSA ≥ 3072 kullanması gerekir. Migration aracı ed25519 anahtarlarını hatalı kayıt raporuna `UnsupportedKeyType` olarak yazar.
- Akış ve backpressure: SFTP `WRITE` paketleri `SshStream` üzerinden sıralı işlenir. Kanal penceresi (2 MB) dolunca istemci beklemeye geçer. Bellek kullanımı oturum başına paket tamponuyla sınırlıdır.
- Oturum kaydı: Her SSH oturumuna bir `SessionId` atanır. Audit ve transfer kayıtları bu kimlikle ilişkilendirilir.

## 5. Cutover tasarımı

- **Tetikleme noktası:** `AuthService` başarılı sonucu döndürdükten **hemen sonra**, aynı istek bağlamında `CutoverService.OnAuthenticated` çağrılır. Bu adımda dosya işlemine veya rapora bağımlılık yoktur.
- **Kalıcılık:** `CutoverRecord` INSERT işlemi `UNIQUE (ScopeType, ScopeKey)` ile korunur. Çakışma (SQL hata 2601/2627) olursa mevcut kayıt okunur. Böylece eşzamanlı 10 giriş tek kayıt ve tek `ClosureId` üretir.
- **İşleme:** `CutoverWorker` 1 sn aralıkla tarar ve ayrıca bellek içi sinyalle anında uyanır. Kayıt `UPDATE … SET LeaseOwner=@me, LeaseUntil=now+30s WHERE Id=@id AND (LeaseUntil IS NULL OR LeaseUntil < now)` ile kiralanır. Etkilenen satır 1 değilse kayıt başka işçidedir.
- **Yeniden başlatma:** Durum DB'dedir. Kira süresi dolunca kayıt yeni süreçte devam eder. `ClosureId` değişmez.
- **Yanıt kaybı:** HTTP timeout (10 sn) veya bağlantı kopması kaydı `ClosureRequested` durumunda tutar. Bir sonraki denemede önce GET çağrılır.
- **Kapı:** `FileAccessGate` her dosya işleminde DB'den durumu okur. Önbellek yoktur, yalnızca `Completed` durumu 5 sn önbelleğe alınır. Böylece `Completed` öncesinde hiçbir dosya işlemi geçemez.

## 6. Workflow tasarımı

- `UploadCompleted` olayı (SFTP `CLOSE`, portal yükleme, pull transferi) `WorkflowTriggerService`'e gider. Eşleşen her tanım için `WorkflowRun` INSERT edilir (benzersiz idempotency anahtarı). Ardından `WorkflowWorker` sinyallenir.
- `WorkflowWorker` run'ları kira ile alır ve adımları sırayla işler. Her adım başlamadan önce `StepRun.State = Running` yazılır, bitince sonuç ve `Delivery` aynı transaction'da kaydedilir.
- Atomik dosya yazımı: hedef klasörde `.gecit-tmp-{runId}-{step}` adına yazılır, `fsync` uygulanır, ardından `File.Move(overwrite:false)` çağrılır.
- Test kancası `Gecit__Testing__CrashAfterDeliveryWrite=<adımAksiyonu>`: hedef dosya yazıldıktan sonra, DB kaydından önce süreci sonlandırır. Yarım kalan akışın yeniden çalıştırılmasını test eder. Yalnızca `Development` ortamında etkindir.

## 7. Güvenlik

- Parolalar ve geçici parolalar loglanmaz. Log kapsamında `password`, `secret` ve `token` alanları redakte edilir. Notification outbox loglara değil izin kısıtlı bir klasöre yazar. E2E-19 loglarda düz metin parola arar.
- Yönetici API'si cookie (HttpOnly, SameSite=Strict) ve rol tabanlı yetkilendirme kullanır. Durum değiştiren çağrılar için anti-forgery başlığı (`X-Gecit-Csrf`) gerekir.
- Partner izolasyonu: `VirtualFileSystem.Resolve(org, virtualPath)` mutlak yolu `Path.GetFullPath` ile normalleştirir ve kurum kökü önekini zorunlu tutar. Sembolik bağlantılar reddedilir (`FileAttributes.ReparsePoint`).
- Kapatma servisi çağrıları: Bearer + HMAC + zaman damgası. Üretimde TLS ve mTLS kullanılır.

## 8. Dağıtım

- **Yerel (tek komut):** `./run.sh up`. SQL Server (yerel kurulum varsa doğrudan, yoksa docker), eski SFTP sistemi (OpenSSH sshd, 2223), LegacyCloser (5080), FakeSandbox (5090), Gecit.Server (SFTP 2222, API 8080) ve web arayüzü (Next.js, 3000) başlatılır.
- **Docker Compose:** `docker compose up --build`. `mssql`, `legacy-sftp` (sshd ve closer aynı konteynerde), `sandbox` ve `gecit` servislerini içerir.
- **Üretim önerisi:** iki veya daha fazla Gecit düğümü (TCP yük dengeleyici, aynı host key), paylaşımlı depolama (NFS/SMB), SQL Server Always On. Cutover ve workflow işçileri DB kiralama ile çok düğüm güvenlidir.

## 9. Ölçek varsayımları

Bkz. spec §11 V-01/V-02. Tanımlı kullanıcı sayısı ile eşzamanlılık ayrı ele alınmıştır. Oturum başına bellek yaklaşık 200 KB (SSH tamponları ve SFTP paket tamponu) olarak öngörülür. Ölçüm raporda verilmiştir.

## 10. Bilinen kısıtlar (ilk sürüm)

| Kısıt | Etki | Plan |
|---|---|---|
| ed25519 anahtarları desteklenmiyor (SSH kitaplığı) | ed25519 kullanan partnerler ECDSA veya RSA ≥ 3072 anahtar üretmeli. Migration aracı bu anahtarları hata raporuna yazar. | Kitaplık desteği veya ticari bileşen değerlendirmesi |
| Keyboard-interactive istemleri tek tek sorulur | Kitaplık çoklu istemli bilgi isteğini OpenSSH'in ayrıştıramadığı biçimde kodluyor. Bu yüzden her istem ayrı turda gönderilir. Kullanıcı deneyimi aynıdır. | — |
| Şema `EnsureCreated` ile oluşturuluyor | Sürümler arası şema değişikliği için EF Core migration betikleri henüz yok | İkinci sürümde `dotnet ef migrations` ve DBA onaylı SQL betikleri |
| Tek düğüm depolama | Yatay ölçek için paylaşımlı dosya sistemi gerekir | NFS/SMB ve çok düğüm testi |
| AD/LDAP ve MFA yok | Yerel kimlik deposu kullanılıyor | `IIdentityProvider` bağdaştırıcısı |
| Next.js rewrite hedefi derleme anında sabitlenir | `GECIT_API_URL` derlemede verilmelidir (Dockerfile bunu yapar) | — |
| Docker Compose doğrulanmadı | Geliştirme ortamında Docker daemon yoktu. Yerel kip (`./run.sh`) tam test edildi. | Docker bulunan ortamda doğrulama |
| SFTP `READ` ve `WRITE` istekleri oturum içinde sıralı işlenir | Tek oturumda paralel istek boru hattı sınırlı. Ölçümde 512 MB yükleme ve indirme yaklaşık 20 sn sürdü (yerel döngü). | Gerekirse handle bazlı eşzamanlılık |
