# Geçit MFT — Teslim Raporu

Tarih: 2026-11-27 · Ortam: Ubuntu 24.04 container, .NET SDK 10.0.115, SQL Server 2025 Developer, OpenSSH 9.6p1 (istemci ve eski/partner sunucuları)

## 1. Özet

| Kalem | Sonuç |
|---|---|
| Uçtan uca senaryolar (OpenSSH `sftp`/`ssh`, iki ayrı SFTP sunucusu) | **112 kontrol geçti, 0 başarısız** (21 senaryo: E2E-01..E2E-20 ve E2E-17b), temiz `data/` ile `./run.sh up && ./run.sh test` |
| Web arayüzü (Next.js + Ant Design) Playwright testi | **19 kontrol geçti, 0 başarısız** (UI-01..UI-06), konsol hatası ve antd uyarısı yok |
| xUnit birim ve SQL Server entegrasyon testleri | **47 geçti, 0 başarısız** (SQL Server entegrasyon testleri dahil) |
| Tek komutla ortam | `./run.sh up` temiz `data/` klasöründen çalıştırıldı ve tüm bileşenler ayağa kalktı |
| Araştırma kısıtı | FileOrbis web sitesi ve Confluence dokümanları bu ortamdan doğrudan okunamadı (kurumsal ağ politikası). Arama dizini özetleri kullanıldı (requirements §0, A-01). |

Sonuç anlık görüntüsü: [test-results-2026-11-27.txt](test-results-2026-11-27.txt). Ham çıktılar `e2e/out/results.txt` ve `e2e/out/*.log` dosyalarındadır (`./run.sh test` ile yeniden üretilir).

## 2. Gereksinim → kod → test → sonuç

### 2.1 SFTP sunucu ve istemci

| Gereksinim | Kod | Test | Sonuç |
|---|---|---|---|
| R-SFTP-01 Partner → banka SFTP sunucusu | `src/Gecit.Server/Sftp/SftpHost.cs`, `SftpSubsystem.cs` | E2E-01 | Geçti. Standart OpenSSH `sftp` ile 512 MB yükleme ve indirme yapıldı. |
| R-SFTP-02 Banka → partner SFTP istemcisi | `src/Gecit.Server/Outbound/OutboundSftpClient.cs` | E2E-02 | Geçti. Gerçek OpenSSH partner sunucusuna (:2224) push ve pull yapıldı. |
| R-SFTP-03 Host key doğrulaması | `OutboundSftpClient.Build` (`HostKeyReceived`) | E2E-05 | Geçti. Yanlış pin ve pin yokluğunda `HostKeyMismatch` döndü, dosya gönderilmedi. |
| R-SFTP-04/05 Kurum, kullanıcı, servis hesabı, SSH anahtarı | `Domain/Entities.cs`, `Api/AdminApi.cs`, `Security/SshKeyUtil.cs` | E2E-07, E2E-13, SshKeyTests | Geçti |
| R-SFTP-06/07 Klasör ve işlem yetkisi, partner izolasyonu | `Storage/VirtualFileSystem.cs` (`PermissionService`, `ToPhysical`) | E2E-03, VfsTests | Geçti. `../` ve mutlak yolla başka kuruma erişilemedi. Salt okuma yetkili kullanıcı yükleme yapamadı. Sembolik bağlantı reddedildi. |
| R-SFTP-08 Transfer arama (kurum, dosya, yön, zaman, sonuç) | `AdminApi` `/api/transfers`, `/admin#transferler` | E2E-20 | Geçti |
| R-SFTP-09 Akış halinde büyük dosya | `SftpSubsystem` (`WRITE`/`READ`, artımlı hash) | E2E-01 | Geçti. 512 MB yükleme ve indirme 21 sn sürdü. Sunucu RSS 177 MB'tan en çok 202 MB'a çıktı. |
| R-SFTP-10 Checksum | `SftpSubsystem.CloseAsync`, `HashingStream` | E2E-01, E2E-02 | Geçti. Yerel, sunucu, geri indirilen ve partner tarafındaki SHA-256 değerleri eşit. |
| R-SFTP-11 Yarım yükleme | `SftpSubsystem.AbortOpenHandlesAsync`, hazırlık alanı | E2E-04 | Geçti. İstemci öldürüldü, kayıt `Incomplete` oldu, hedefte ve listede dosya yok, hazırlık alanı temiz. |
| R-SFTP-12 SIEM | `Services/AuditService.cs` (RFC 5424 + JSONL, `foType`) | E2E-19 | Geçti. `foType` 3 ve 1, giriş ve geçiş olayları akışta. Gerçek SIEM'e gönderim test edilmedi (§4). |

### 2.2 Workflow

| Gereksinim | Kod | Test | Sonuç |
|---|---|---|---|
| R-WF-01/02 Yapılandırma, sıralama, adım sonuçları | `Workflow/WorkflowEngine.cs`, `/admin#workflow`, `/admin#calismalar` | E2E-14, UI ekran görüntüsü | Geçti |
| R-WF-03/04 Encrypt/Decrypt | `Workflow/FileCrypto.cs`, `WorkflowActions` | CryptoTests (değiştirme ve kesme tespiti), EncryptThenDecrypt | Geçti |
| R-WF-05/13 SandboxScan, fail-closed | `Workflow/SandboxClient.cs`, `WorkflowActions.ScanAsync` | E2E-15, SandboxContractTests, ScanVerdicts | Geçti. `malicious`, `down`, `timeout`, `error` ve `wrong-hash` durumlarının hiçbirinde dosya teslim edilmedi. |
| R-WF-06 Move | `WorkflowActions.CopyOrMoveAsync(move:true)` | E2E-14, MoveRemovesSourceAfterVerification, ConflictWithDifferentContentFails | Geçti. Kaynak yalnızca hedef hash doğrulandıktan sonra silindi. |
| R-WF-11/12 Copy (banka ek isteği) ve Copy/Move ayrımı | `WorkflowActions.CopyOrMoveAsync(move:false)` | E2E-14, CopyKeepsSource | Geçti. Copy kaynağı korudu, Move kaldırdı. |
| R-WF-07/08/09/10 Delete, CreateFolder, Compress, Extract | `WorkflowActions` | DeleteAndCreateFolder, CompressExtractAndZipSlip | Geçti. Zip-slip reddedildi. |
| R-WF-14 Yeniden çalıştırmada ikinci teslimat yok | `Delivery` defteri, `AlreadyDelivered` | E2E-16, LedgerPreventsSecondDelivery, SameContentAtTargetIsRecordedNotRewritten | Geçti. Copy sonrası çökme ve yeniden başlatmanın ardından arşivde tek dosya ve 2 teslimat var. Tamamlanmış akış tekrar çalıştırıldığında yeni teslimat oluşmadı. |
| R-WF-15 Örnek kabul akışı | E2E-14 tanımı | E2E-14 | Geçti |

### 2.3 İlk başarılı girişte eski erişimin kapatılması

| Gereksinim | Kod | Test | Sonuç |
|---|---|---|---|
| R-CUT-01 İlk başarılı girişte kalıcı kayıt | `AuthService.SucceedAsync` → `CutoverService.OnAuthenticatedAsync` | E2E-06 | Geçti. A hiç dosya işlemi yapmadan (0 transfer kaydı) geçiş tetiklendi ve tamamlandı. |
| R-CUT-02 Başarısız giriş geçiş başlatmaz | `AuthService.FailAsync` | E2E-10, FailedLoginDoesNotTrigger | Geçti |
| R-CUT-03 Kimliği doğrulanmış API/webhook | `Services/LegacyCloserClient.cs` (Bearer + HMAC + zaman damgası + Idempotency-Key), sözleşme spec §7 | E2E-06..09 | Geçti |
| R-CUT-04 Doğrulamadan önce dosya erişimi yok | `CutoverService.CheckFileAccessAsync`, `SftpSubsystem.GateAsync`, `PortalApi.Gate` | E2E-06 (sıralama kanıtı), E2E-08, GateDeniesUntilCompleted | Geçti |
| R-CUT-05 Timeout ve yanıt kaybında bekleme | `CutoverService.ProcessOneAsync` (önce GET, sonra aynı `closureId` ile POST) | E2E-08 | Geçti. Kapatma uygulandı ama yanıt kayboldu. Durum `ClosureRequested` kaldı, dosya erişimi reddedildi, durum sorgusuyla tamamlandı. `applyCount=1`. |
| R-CUT-06 Yeniden başlatma ve eşzamanlılık | Benzersiz indeks, DB kirası, başlangıçta kira bırakma | E2E-09, E2E-18, ConcurrentFirstLoginsCreateOneRecord | Geçti. 10 eşzamanlı giriş 1 kayıt ve 1 kapatma üretti. Yeniden başlatma sonrasında 1 kayıt kaldı ve `applyCount=1`. |
| R-CUT-07 Kullanıcı ve kurum kapsamı | `CutoverService.ResolveScopeAsync` | E2E-06 (B etkilenmedi), E2E-07 | Geçti |
| R-CUT-08 Web, SFTP ve SSH anahtarı kanalları | `SftpHost.AuthenticateAsync`, `PortalApi` | E2E-06 (sftp), E2E-12 (web), E2E-07 (sftp-key) | Geçti |
| R-CUT-09 Geçici parola ve parola değişimi koşulu | `GateDecision.PasswordChangeRequired` | E2E-11, E2E-12 | Geçti |

**Kritik test (E2E-06), iki ayrı çalışan SFTP sunucusu ve standart OpenSSH istemcisiyle:**

1. A ve B'nin eski sistemde (OpenSSH :2223) açık `sftp` oturumları vardı ve ikisi de dosya yükleyebiliyordu.
2. A yeni sisteme (Geçit :2222) ilk kez bağlandı. Yalnızca kimlik doğruladı, put/get yapmadı.
3. Geçiş otomatik tetiklendi. Kapatma isteği yalnızca A'nın eski kimliğini içeriyordu.
4. Yeni sistemde A'nın ilk dosya işlemi, kapatma doğrulandıktan sonra başladı. Örnek: doğrulama 10:51:13.35, ilk işlem 10:51:13.95.
5. A'nın açık eski oturumu dosya yükleyemedi ve sonlandı. A'nın eski sisteme yeni bağlantısı `Permission denied` aldı.
6. B'nin açık oturumu ve yeni eski-sistem bağlantısı çalışmaya devam etti. B için geçiş kaydı yok.

### 2.4 Migration

| Gereksinim | Kod | Test | Sonuç |
|---|---|---|---|
| R-MIG-01..04 Okuma, önizleme, eşleme, toplu içe aktarım | `Migration/MigrationService.cs`, `src/Gecit.Migrate` | E2E-17 | Geçti. Önizleme DB'ye yazmadı. |
| R-MIG-05 Copy/Move adımlarının otomatik üretimi | `MigrationService` iş grupları | E2E-17 | Geçti. 150 işten 50 workflow ve 200 adım üretildi (Copy 100, Move 50, SandboxScan 50). |
| R-MIG-06 Hatalı kayıt raporu | `errors-*.csv` | E2E-17 | Geçti. 9 hata kodunun tamamı raporlandı. |
| R-MIG-07 Mutabakat | `reconcile` | E2E-17, E2E-17b | Geçti |
| R-MIG-08 İkinci çalıştırmada çoğalma yok | `MigrationItem(Kind, LegacyKey)` | E2E-17 | Geçti. Her şey `unchanged`. Hesap, adım ve yetki sayıları aynı. |
| R-MIG-09 Hedef doğrulanmadan kaynak silinmez | `FilesAsync` | E2E-17b, MigrationMoveKeepsSourceOnIntegrityFailure | Geçti. Bozuk kopya simülasyonunda kaynak korundu. |
| R-MIG-10 Tedarikçi soruları | `docs/requirements.md` §8 | — | Yazıldı (M-01..M-15) |

### 2.5 Parola politikası ve aktivasyon

| Gereksinim | Kod | Test | Sonuç |
|---|---|---|---|
| R-PWD-01..05 Uzunluk, karmaşıklık, geçmiş, süre, kilit | `PasswordPolicyService`, `AuthService` | PasswordPolicyTests, Lockout, E2E-10, E2E-11 | Geçti. Kilit kanaldan bağımsız (SFTP ve web aynı sayacı paylaşıyor). |
| R-PWD-06/07 Parola değişimi, ilk girişte zorunlu değişim | `AuthService.ActivateAsync` / `ChangePasswordAsync` | E2E-11, E2E-12 | Geçti |
| R-PWD-08 Süreli, tek kullanımlık geçici parola (e-posta/SMS) | `IssueTemporaryPasswordAsync`, `INotificationSender` | E2E-11, TemporaryPasswordExpiresAndIsSingleUse | Geçti. Parola API yanıtında yok, süre dolunca ve kullanıldıktan sonra reddedildi. |
| R-PWD-09 Doğrudan SFTP aktivasyonu | `SftpHost.KeyboardInteractiveAsync`, `RunPasswdAsync` | E2E-11 | Geçti. `sftp kullanici@host` ve `ssh ... passwd` ile çalışıyor. |
| R-PWD-10 Servis hesabı aktivasyonu | `approve-activation` (dört göz ve parmak izi) | E2E-13 | Geçti |
| R-PWD-11 Loglarda parola yok | Loglama tasarımı | E2E-19 | Geçti. Suitte kullanılan 28 farklı parola ve geçici parola 8 log ve audit dosyasında arandı, hiçbiri bulunamadı. |
| R-PWD-12 Örnek profil işaretli | `PasswordPolicyService.SampleProfile`, UI bandı | E2E-11, PasswordPolicyTests | Geçti |

### 2.6 Web arayüzü (Next.js 16 + Ant Design 6)

| Gereksinim | Kod | Test | Sonuç |
|---|---|---|---|
| Yönetim ekranları (kurum, kullanıcı, servis hesabı, SSH anahtarı, yetki) | `web/src/app/(admin)/organizations`, `users`, `permissions` | UI-01, UI-02 | Geçti. Kurum, kullanıcı, yetki ve geçici parola arayüzden oluşturuldu. Parola arayüzde gösterilmedi. |
| Operasyon: transfer arama | `web/src/app/(admin)/transfers` | UI-04 | Geçti. Portal yüklemesi ve indirmesi kurum, dosya ve yön filtreleriyle bulundu. |
| Workflow yapılandırma, sıralama ve adım sonuçları | `web/src/components/WorkflowEditor.tsx`, `(admin)/workflows`, `(admin)/runs`, `(admin)/runs/[id]` | UI-05 | Geçti. Adımlar eklendi, silindi ve sıralandı. Move sonrası Copy uyarısı görüntülendi, kayıtta sıra korundu. |
| Geçiş kayıtları, parola politikası (örnek profil bandı), partner uç noktaları, audit | `(admin)/cutovers`, `password-policy`, `endpoints`, `audit` | UI-01 | Geçti. Sayfalar açıldı, örnek profil uyarısı göründü. |
| Partner portalı: geçici parola, zorunlu değişim, dosya erişimi | `web/src/app/portal/*` | UI-03 | Geçti. Zorunlu değişim yönlendirmesi çalıştı, zayıf parola reddedildi. Dosya yüklendi ve indirildi, içerik aynı. |

Test sırasında bulunan ve düzeltilen sorun: yüzlerce kurum, kullanıcı ve workflow kaydında Ant Design listeleri sanal kaydırma ve sayfalama yüzünden hedef kaydı göstermiyordu. Kurum seçimi aranabilir yapıldı (`OrgSelect`). Kurum ve workflow listelerine arama eklendi. Yeni kayıttan sonra liste o kayda göre filtreleniyor.

## 3. FileOrbis sürüm durumu (parola ve Copy özellikleri)

| Özellik | Tedarikçi beyanı | Güncel resmî kanıt (2026-11-27) | Yazılı teyit gerekli mi |
|---|---|---|---|
| Parola değiştirme | "~2 ay" | Bulunamadı (sürüm notları okunamadı) | Evet: sürüm numarası, yayın tarihi, kapsanan politika maddeleri |
| İlk girişte zorunlu değişim | "~2 ay" | Bulunamadı | Evet |
| Workflow Copy aksiyonu | Yok, planlı | Workflow belgesi bulunamadı | Evet |
| Migration'da Copy/Move otomatik üretimi | Geliştirme aşamasında | Bulunamadı | Evet |
| İlk giriş API'si | Yok (günlük Excel) | Resmî API sayfasında belirtilmiyor | Evet |

Geçit MFT tüm bu özellikleri ilk sürümde içerir.

## 4. Gerçek dış sistem gerektiren ve burada doğrulanmayan konular

| Konu | Burada ne doğrulandı | Gerçek ortamda yapılacak |
|---|---|---|
| Bankanın eski sistem kapatma servisi | Sözleşme (spec §7) ve OpenSSH tabanlı örnek uygulama (`LegacyCloser`) ile uçtan uca. `DenyGroups` ile yeni bağlantı engeli, süreç sonlandırma ile açık oturum kapatma, doğrulama, idempotency ve hata enjeksiyonu. | Bankanın gerçek eski SFTP ürünü için servis, bu sözleşmeyi aynı doğrulama alanlarıyla uygulamalı. mTLS ve gerçek token yönetimi eklenmeli. |
| Sandbox/AV tarama servisi | Yalnızca **test servisi** (`FakeSandbox`) ile. EICAR tespiti, `down`, `timeout`, `error`, `wrong-hash` ve asenkron `pending` davranışları. | Kurumsal sandbox için §6.4 sözleşmesine bağdaştırıcı yazılmalı ve gerçek zararlı örneklerle kabul testi yapılmalı. |
| E-posta ve SMS sağlayıcısı | Geçici parola `INotificationSender` üzerinden geliştirme outbox'ına yazıldı (izin 0700, loglara yazılmıyor). | Banka SMTP relay ve SMS ağ geçidi bağdaştırıcıları |
| SIEM | RFC 5424 syslog üretimi kodda var. JSON satır akışı test edildi. | Gerçek SIEM toplayıcısına UDP/TCP gönderim ve ayrıştırma kuralı |
| AD/LDAP, MFA | Kapsam dışı | — |
| Docker Compose (web imajı dahil) | Dosyalar yazıldı. Bu ortamda Docker daemon olmadığı için **çalıştırılmadı**. | Docker bulunan makinede `docker compose up --build` |
| Kapasite (V-01, V-02) | Tek oturumda 512 MB akış ölçüldü. Eşzamanlı 500 oturum ve 100 transfer yük testi **yapılmadı**. | Hedef donanımda yük testi |

## 5. Bilinen kısıtlar

Ayrıntılar architecture.md §10'dadır:

- ed25519 anahtar desteği yok.
- Şema `EnsureCreated` ile oluşturuluyor, migration betikleri yok.
- Depolama tek düğüm.
- SFTP okuma ve yazma işlemleri oturum içinde sıralı işleniyor.
