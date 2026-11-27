# Geçit MFT — Kaynaklı Gereksinim Matrisi

Belge tarihi: 2026-11-27 · Kapsam: DenizBank kurum içi SFTP + dosya iş akışı ürünü · İşlevsel referans: FileOrbis

## 0. Kaynaklar, kanıt seviyeleri ve araştırma kısıtı

**Araştırma kısıtı (2026-11-27).** Bu oturumun çalıştığı ortamda `www.fileorbis.com` ve `fileorbis.atlassian.net` alan adlarına doğrudan erişim kurumsal ağ politikasıyla engellendi. curl, proxy'den HTTP 403 aldı. WebFetch ise `ENOTFOUND` hatası verdi. Ortamın kendi ağ ayarı "unrestricted" olduğu için engelin üst seviye bir politikadan geldiği anlaşılıyor. Resmî sayfaların içeriği bu nedenle yalnızca arama motoru dizinindeki özetlerden okundu. Confluence (atlassian) dokümanları hiç okunamadı. Aşağıdaki "Kanıt" sütununda her iddianın seviyesi ayrıca işaretlendi. **[D]** ile işaretli maddeler, erişim açıldığında doğrudan okunarak yeniden doğrulanmalıdır (bkz. §9, Açık Konu A-01).

| Kod | Kaynak | Erişim şekli | Tarih |
|---|---|---|---|
| S1 | https://www.fileorbis.com/platform/smart-sftp/ — "Smart SFTP Gateway: Secure & Automated File Transfer" | Arama dizini özeti **[D]** | Okuma 2026-11-27; sayfa tarihi görülemedi |
| S2 | https://www.fileorbis.com/platform/add-ons/ftp-sftp-add-on/ — "FTP/SFTP Integration with Enterprise Security" | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| S3 | https://fileorbis.atlassian.net/wiki/spaces/fileorbis/pages/393571 (doküman ana sayfası) | **Okunamadı** (DNS/politika) | — |
| S4 | https://fileorbis.atlassian.net/wiki/spaces/fileorbis/pages/321716240/SIEM+Integration | **Okunamadı** (DNS/politika) | — |
| S5 | https://www.fileorbis.com/content-aware-file-sharing/custom-api-and-automations/ — "Custom APIs & Automations for File Sharing" | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| S6 | https://www.fileorbis.com/data-security/fileorbis-secure-api/ — "Secure File API" | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| S7 | https://www.fileorbis.com/data-security/scheduled-security-actions/ — "Scheduled Security Actions" | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| S8 | https://www.fileorbis.com/content-aware-file-sharing/content-aware-approval/, https://www.fileorbis.com/content-based-approval-workflows/ (Approval Add-on) | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| S9 | https://www.fileorbis.com/?p=4075 — "Data Governance Manager Platform" | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| S10 | https://www.fileorbis.com/sftp-security-best-practices-for-sensitive-enterprise-data/, https://www.fileorbis.com/5-reasons-to-leverage-smart-sftp-for-secure-file-sharing/ | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| S12 | https://www.fileorbis.com/enhancing-workplace-productivity-with-fileorbiss-advanced-content-collaboration-features/ | Arama dizini özeti **[D]** | Okuma 2026-11-27 |
| K | DenizBank'ın bu proje için ilettiği gereksinim metni | Kullanıcı | 2026-11-27 |

**Sürüm araştırması sonucu.** FileOrbis için resmî sürüm notu veya "what's new" sayfası arama dizininde bulunamadı (sorgular: "FileOrbis release notes password policy change password first login", "FileOrbis version 2025 2026 what's new"). Sürüm notlarının Confluence alanında (S3) olması muhtemel. Ancak S3'e erişilemediği için **hiçbir FileOrbis özelliği için yayımlanma sürümü doğrulanamadı**. "Sürüm" sütunundaki tüm FileOrbis değerleri bu yüzden "doğrulanmadı" olarak işaretlendi. Gartner ve G2 gibi üçüncü taraf sayfalar sürüm bilgisi vermiyor.

## 2. SFTP sunucu ve istemci gereksinimleri

| ID | DenizBank ihtiyacı (K) | FileOrbis karşılığı / modül | Kanıt | FileOrbis sürümü | Geçit MFT davranışı | Kabul testi |
|---|---|---|---|---|---|---|
| R-SFTP-01 | Partnerlerin bankaya bağlandığı SFTP sunucusu | Smart SFTP / FTP-SFTP Add-On | S1, S2 [D] | Doğrulanmadı | SSH-2 + SFTP v3 sunucusu (port 2222). Sanal kullanıcılar, işletim sistemi hesabı yok. | E2E-01 |
| R-SFTP-02 | Bankanın partnerlere bağlandığı SFTP istemcisi | S1: "inbound and outbound SFTP traffic" | S1 [D]. Uzak bağlantı tanımı ayrıntısı bulunamadı. | Doğrulanmadı | Partner uç noktası tanımı (host, port, kullanıcı, parola/anahtar, sabitlenmiş host key) ve push/pull işleri | E2E-02 |
| R-SFTP-03 | Uzak sunucu host key doğrulaması | Kanıt bulunamadı | — | — | SHA256 parmak izi sabitleme. Uyuşmazlıkta bağlantı reddedilir ve `HostKeyMismatch` sonucu kaydedilir. Pin tanımlı değilse bağlantı da reddedilir (TOFU yok). | E2E-05 |
| R-SFTP-04 | Kurum, kullanıcı, servis hesabı yönetimi | FileOrbis kullanıcı/grup yönetimi, AD/LDAP | S1 [D] | Doğrulanmadı | Organization, User (Human/Service), durum (PendingActivation/Active/Locked/Disabled) | UT-ADM-*, E2E-13 |
| R-SFTP-05 | SSH anahtarı yönetimi | "Key-based SSH authentication" (S1), "SSH key management" (S10). S2 ise "certificate-based" diyor; SSH anahtarını kapsayıp kapsamadığı belirsiz. | S1, S2, S10 [D] | Doğrulanmadı | Kullanıcı başına birden çok açık anahtar (ed25519, ecdsa, rsa ≥ 3072), parmak izi, etkin/pasif, son kullanım zamanı | E2E-13 |
| R-SFTP-06 | Klasör ve işlem bazlı yetki | FileOrbis klasör yetkileri ("granular access controls") | S1 [D] | Doğrulanmadı | Kurum kökü altında klasör izinleri: List, Read, Write, Delete, Rename, MkDir. Kullanıcı veya kurum düzeyinde atanabilir. | E2E-03, UT-ACL-* |
| R-SFTP-07 | Partner izolasyonu | Kanıt (kök/sanal klasör) bulunamadı | — | — | Her kurum kendi sanal kökünde. `..` ve sembolik bağlantı ile kaçış engellenir. Başka kurumun yolu yoksa "no such file" olarak görünür. | E2E-03 |
| R-SFTP-08 | Operasyon ekibi transferi kurum, dosya, yön, zaman ve sonuçla bulabilsin | S2: transfer logları "within FileOrbis audit systems" | S2 [D] | Doğrulanmadı | `Transfers` tablosu, yönetim ekranında filtreli arama ve `/api/transfers` | E2E-20 |
| R-SFTP-09 | Büyük dosyaların akış halinde işlenmesi | S1: "AV scanning during the transfer stream" | S1 [D] | Doğrulanmadı | Dosya belleğe alınmaz. 32 KB'lık SFTP paketleri diske yazılırken SHA-256 artımlı hesaplanır. | E2E-01 (512 MB), UT-STREAM |
| R-SFTP-10 | Checksum doğrulaması | S1: "file hash" loglanıyor | S1 [D] | Doğrulanmadı | Her transferde SHA-256 hesaplanır ve kaydedilir. Giden transferde uzak dosya boyutu ve isteğe bağlı geri okuma ile hash doğrulanır. | E2E-01, E2E-02 |
| R-SFTP-11 | Yarım yüklemenin teslim edilmemesi | Kanıt bulunamadı | — | — | Yükleme `.gecit-part` hazırlık alanına yazılır. Ancak SSH_FXP_CLOSE ile tamamlandığında hedefe atomik olarak taşınır ve iş akışı tetiklenir. Bağlantı kopunca `Incomplete` kaydedilir. | E2E-04 |
| R-SFTP-12 | SIEM entegrasyonu | S1: "Syslog export to SIEM platforms". S4 (okunamadı). | S1 [D] | Doğrulanmadı | RFC 5424 syslog (UDP/TCP) ve JSON satırları. Sayısal `foType` olay kodu: Upload=3, Download=1. Ayrıca LoginSuccess, LoginFailure, CutoverStarted, CutoverCompleted olayları. | UT-AUDIT, E2E-19 |
| R-SFTP-13 | AD/LDAP | S1: "Active Directory, LDAP, MFA" | S1 [D] | Doğrulanmadı | İlk sürümde yerel kimlik deposu ve `IIdentityProvider` arayüzü. AD/LDAP bağdaştırıcısı ikinci sürüm (spec §10). | — (kapsam dışı, belgelendi) |

## 3. Workflow gereksinimleri

| ID | DenizBank ihtiyacı | FileOrbis karşılığı | Kanıt | Sürüm | Geçit MFT davranışı | Kabul testi |
|---|---|---|---|---|---|---|
| R-WF-01 | Yönetici adımları yapılandırabilsin ve sıralayabilsin | Workflow Add-On | — | Doğrulanmadı | Workflow tanımı (tetikleyici: kurum + klasör + dosya deseni) ve sıralı adım listesi. Yönetim ekranında yukarı/aşağı sıralama. | E2E-14, UI |
| R-WF-02 | Her adımın sonucu görülebilsin | Kanıt yok | — | — | `WorkflowRun` ve `WorkflowStepRun` (durum, başlangıç/bitiş, girdi/çıktı yolu, hash, hata) | E2E-14 |
| R-WF-03 | Encrypt | S1/S7 şifrelemeden söz ediyor. | S7 [D] | Doğrulanmadı | AES-256-GCM, akış halinde ve parça bazında. Anahtar kimliği adım yapılandırmasında. Çıktı `.genc`. | UT-WF-ENC |
| R-WF-04 | Decrypt | Resmî belgede ayrıntı bulunamadı | — | Doğrulanmadı | Encrypt'in tersi. Bütünlük etiketi doğrulanmazsa adım başarısız olur. | UT-WF-ENC |
| R-WF-05 | Sandbox Scan | S1: "Sandbox analysis for zero-day detection", AV, CDR. | S1 [D] | Doğrulanmadı | HTTP tarama sözleşmesi (spec §6). Fail-closed: sonuç alınamazsa akış durur ve dosya teslim edilmez. | E2E-14, E2E-15 |
| R-WF-06 | Move | S7: arşiv/karantinaya taşıma. | S7 [D] | Doğrulanmadı | Hedefe kopyalar, hedef hash'ini doğrular, ardından kaynağı siler. Teslimat defterine kaydeder. | UT-WF-MOVE, E2E-14 |
| R-WF-07 | Delete | S7: saklama süresi sonunda silme. | S7 [D] | Doğrulanmadı | Belirtilen yolu siler. Yol kurum kökü dışına çıkamaz. | UT-WF-DEL |
| R-WF-08 | Create Folder | Resmî belgede ayrıntı bulunamadı | — | Doğrulanmadı | Tarih şablonlu (`{yyyy}/{MM}/{dd}`) klasör oluşturur, idempotent | UT-WF-MKDIR |
| R-WF-09 | Compress | Resmî belgede ayrıntı bulunamadı | — | Doğrulanmadı | ZIP (Deflate), akış halinde | UT-WF-ZIP |
| R-WF-10 | Extract | Resmî belgede ayrıntı bulunamadı | — | Doğrulanmadı | ZIP açma. Zip-slip, dosya sayısı ve toplam boyut sınırları (zip bombası koruması) uygulanır. | UT-WF-ZIP |
| R-WF-11 | **Copy (banka ek isteği)** | Resmî belgede bulunamadı | — | Doğrulanmadı | Hedefe kopyalar, kaynak yerinde kalır, hash doğrulanır | UT-WF-COPY, E2E-14 |
| R-WF-12 | Copy ve Move'un ayrı test edilmesi | — | K | — | Copy kaynağı korur, Move kaynağı kaldırır. Move'da hedef doğrulanmadan kaynak silinmez. | UT-WF-COPY, UT-WF-MOVE |
| R-WF-13 | Tarama sonucu alınamazsa dosya teslim edilmez | Kanıt yok | K | — | Timeout, 5xx veya `error` sonuçları `ScanUnavailable` olarak işlenir ve akış `Blocked` durumuna geçer. Sonraki teslim adımları çalışmaz. | E2E-15 |
| R-WF-14 | Yeniden çalıştırmada ikinci teslimat oluşmaz | Kanıt yok | K | — | Teslimat defterinde (`RunId`, `StepIndex`) benzersizdir. Hedefte aynı hash varsa adım atlanır ve `AlreadyDelivered` kaydedilir. | E2E-16, UT-WF-IDEM |
| R-WF-15 | Örnek akış: yükle → tara → temizse arşive kopyala → işleme klasörüne taşı | — | K | — | `samples/workflows/mutabakat.json` | E2E-14 |
| R-WF-16 | Migration'da Copy/Move adımlarının otomatik oluşturulması | Resmî belgede bulunamadı | — | Doğrulanmadı | Manifestten otomatik üretim (R-MIG-05) | E2E-17 |

### 3.1 Bankanın istemediği ama Workflow / platformun sunduğu ek işlevler

| İşlev | Kaynak | Banka talebi | Geçit MFT'de |
|---|---|---|---|
| Encrypt / Decrypt | — | Talep edilmedi | Uygulandı (aksiyon kataloğu tamlığı için) |
| Compress / Extract | — | Talep edilmedi | Uygulandı |
| Delete | — | Talep edilmedi | Uygulandı |
| Create Folder | — | Talep edilmedi | Uygulandı |
| Zamanlanmış güvenlik aksiyonları (saklama süresi silme, karantina, şifreleme) | S7 [D] | Talep edilmedi | Uygulanmadı. Zamanlanmış tetikleyici ikinci sürüm. |
| İçerik farkında onay akışı (Approval Add-on) | S8 [D] | Talep edilmedi | Uygulanmadı |
| CDR (Content Disarm & Reconstruction) | S1 [D] | Talep edilmedi | Tarama sözleşmesinde `sanitizedUrl` alanı için yer ayrıldı. Davranışı uygulanmadı. |
| DLP doğrulaması | S1 [D] | Talep edilmedi | Uygulanmadı |
| Sınıflandırma (Data Governance Manager) | S9 [D] | Talep edilmedi | Uygulanmadı |

## 4. İlk başarılı girişte eski SFTP erişiminin kapatılması (cutover)

| ID | DenizBank ihtiyacı | FileOrbis karşılığı | Kanıt | Sürüm | Geçit MFT davranışı | Kabul testi |
|---|---|---|---|---|---|---|
| R-CUT-01 | İlk **başarılı kimlik doğrulamada** kalıcı geçiş kaydı (kurum, kullanıcı, kanal, zaman, benzersiz işlem kimliği) | Resmî belgede bulunamadı | — | — | Kimlik doğrulama başarılı olduğu anda `CutoverRecords` tablosuna aynı transaction içinde yazılır. `CutoverId` GUID'dir. Kapsam anahtarı (`ScopeType`, `ScopeKey`) üzerinde benzersiz indeks vardır. | E2E-06 |
| R-CUT-02 | Başarısız girişte geçiş başlamaz | — | K | — | Kayıt yalnızca başarılı kimlik doğrulamadan sonra açılır | E2E-10 |
| R-CUT-03 | Eski sistemi kapatan servise kimliği doğrulanmış API/webhook | Resmî belgede bulunamadı | — | — | HMAC-SHA256 imzalı ve Bearer korumalı `POST /v1/closures`, `GET /v1/closures/{id}`. İdempotency anahtarı `closureId`. Sözleşme: spec §7. | E2E-06, E2E-08 |
| R-CUT-04 | Eski sistem doğrulayana kadar yeni sistemde dosya erişimi verilmez | — | K | — | Dosya işlemleri `CutoverGate` arkasında. Durum `Completed` olana ve doğrulama alanları (`newConnectionsBlocked`, `activeSessionsTerminated`) `true` olana kadar `SSH_FX_PERMISSION_DENIED` döner. | E2E-06 |
| R-CUT-05 | Timeout / yanıt kaybında geçiş beklemede kalır | — | K | — | Durum `ClosureRequested` kalır. Arka plan işçisi aynı `closureId` ile durum sorgular veya isteği yeniden dener. | E2E-08 |
| R-CUT-06 | Yeniden başlatma ve eşzamanlı girişler mükerrer işlem üretmez | — | K | — | Benzersiz indeks, satır kiralama (lease) ve idempotent `closureId` birlikte çalışır. Eski sistem tarafı da `closureId` başına tek kapatma uygular. | E2E-09, E2E-18 |
| R-CUT-07 | Kapsam seçimi: kullanıcı bazlı / kurum bazlı | — | K | — | `CutoverPolicy`: kurum için `None`, `PerUser` veya `PerOrganization`. Kurum bazlıda kapsam, kuruma eşlenmiş tüm eski kimliklerdir (kullanıcılar ve servis hesapları). | E2E-06 (B etkilenmez), E2E-07 |
| R-CUT-08 | Web girişi, doğrudan SFTP girişi, SSH anahtarlı servis hesabı akışları | — | K | — | Üç kanal da aynı `CutoverService.OnAuthenticated` çağrısını yapar. Kanal kayda yazılır. | E2E-06, E2E-12, E2E-13 |
| R-CUT-09 | Geçici parolayla girişte parola değişimi; eski erişim kapanmadan veya parola değişmeden yeni dosya erişimi yok | — | K | — | Geçici parolayla yapılan giriş de geçişi tetikler (başarılı kimlik doğrulamadır). Dosya erişimi `cutover = Completed` **ve** `mustChangePassword = false` koşullarının ikisini birden ister. | E2E-11, E2E-12 |

## 5. Migration otomasyonu

| ID | DenizBank ihtiyacı | FileOrbis karşılığı | Kanıt | Sürüm | Geçit MFT davranışı | Kabul testi |
|---|---|---|---|---|---|---|
| R-MIG-01 | Eski sistem dışa aktarımını okuma | — | — | — | `samples/legacy-export/` biçimi: `accounts.csv`, `keys.csv`, `permissions.csv`, `jobs.csv`, `files/` | E2E-17 |
| R-MIG-02 | Önizleme | Kanıt yok | — | — | `gecit-migrate preview`: oluşturulacak, güncellenecek, atlanacak ve hatalı kayıtlar. DB'ye yazmaz. | E2E-17 |
| R-MIG-03 | Kimlik ve klasör eşleme | Kanıt yok | — | — | `mapping.json`: eski kurum → yeni kurum, eski kullanıcı → yeni kullanıcı, eski yol → yeni yol | E2E-17 |
| R-MIG-04 | Toplu içe aktarım | Kanıt yok | — | — | Tek komut. `LegacyId` doğal anahtarıyla upsert. | E2E-17 |
| R-MIG-05 | Manifestten Copy/Move adımlarını otomatik üretme | Resmî belgede bulunamadı | — | — | `jobs.csv`'deki her satır bir workflow ve adım olur. Operatör adım girmez. | E2E-17 |
| R-MIG-06 | Hatalı kayıt raporu | — | — | — | `reports/errors-*.csv`: satır, alan, hata kodu, açıklama | E2E-17 |
| R-MIG-07 | Kaynak-hedef mutabakatı | — | — | — | `gecit-migrate reconcile`: hesap, anahtar, yetki, dosya sayısı ve SHA-256 karşılaştırması | E2E-17 |
| R-MIG-08 | İkinci çalıştırmada çoğalma yok | — | K | — | Hesap, anahtar, kural ve teslimat için doğal anahtarlar ve benzersiz indeksler. İkinci çalıştırmada her şey `Unchanged` olarak raporlanır. | E2E-17 |
| R-MIG-09 | Hedef bütünlüğü doğrulanmadan kaynak silinmez | — | K | — | Move modunda kopyalama, hedef hash doğrulaması, ardından kaynak silme. Uyuşmazlıkta kaynak korunur ve hata raporlanır. | UT-MIG-MOVE |

## 6. Parola politikası ve ilk aktivasyon

**Güncel resmî kanıt araştırması (2026-11-27):** "FileOrbis release notes password policy change password first login" ve benzeri sorgularda FileOrbis'e ait sonuç çıkmadı. Sonuçlar yalnızca başka ürünlere (FileCloud, Files.com, Oracle) aitti ve kanıt olarak **kullanılmadı**. Sürüm notlarının bulunması muhtemel Confluence alanına (S3) erişilemedi. **Sonuç: Özelliğin yayımlandığına dair resmî kanıt bulunamadı.**

| ID | Özellik | FileOrbis durumu | Yayım sürümü | Yazılı teyit gerekli mi | Geçit MFT (ilk sürüm) | Kabul testi |
|---|---|---|---|---|---|---|
| R-PWD-01 | Minimum uzunluk | Bilinmiyor | Doğrulanmadı | Evet | Yapılandırılabilir | UT-PWD |
| R-PWD-02 | Karmaşıklık (büyük/küçük harf, rakam, özel karakter, kullanıcı adı içermeme) | Bilinmiyor | Doğrulanmadı | Evet | Yapılandırılabilir | UT-PWD |
| R-PWD-03 | Parola geçmişi | Bilinmiyor | Doğrulanmadı | Evet | Son N hash ile karşılaştırma | UT-PWD |
| R-PWD-04 | Geçerlilik süresi | Bilinmiyor | Doğrulanmadı | Evet | Süresi dolan parola `mustChangePassword` durumuna düşer | UT-PWD |
| R-PWD-05 | Hatalı deneme ve kilitlenme | Bilinmiyor | Doğrulanmadı | Evet | N hatalı denemede M dakika kilit. Kilit kanaldan bağımsızdır. | UT-PWD, E2E-10 |
| R-PWD-06 | Kullanıcının parola değiştirmesi | Bilinmiyor | Doğrulanmadı | Evet | Web ekranı ve SFTP kullanıcıları için `ssh ... passwd` aktivasyon komutu | E2E-11, E2E-12 |
| R-PWD-07 | İlk girişte zorunlu değişim | Bilinmiyor | Doğrulanmadı | Evet | Zorunlu değişim tamamlanmadan dosya erişimi yok | E2E-11, E2E-12 |
| R-PWD-08 | E-posta/SMS ile süreli, tek kullanımlık geçici parola | Bilinmiyor | — | Evet | `INotificationSender` (Email/SMS). Yalnızca hash saklanır. Süre sonu yapılandırılabilir. Tek kullanımdan sonra yeniden kullanılamaz. | UT-PWD-TEMP, E2E-11 |
| R-PWD-09 | Doğrudan SFTP kullanıcısına çalışır aktivasyon yolu | — | — | — | `ssh -p 2222 kullanici@host passwd` ile geçici parola girilir, ardından yeni parola. Yalnızca standart OpenSSH istemcisi gerekir. | E2E-11 |
| R-PWD-10 | SSH anahtarlı servis hesapları için ayrı aktivasyon | — | — | — | Parolasız. Yönetici açık anahtarı kaydeder, ikinci bir yönetici onaylar (dört göz). | E2E-13 |
| R-PWD-11 | Loglarda parola bulunmaz | — | — | — | Yapılandırılmış log, parola alanları için redaksiyon. Test, loglarda düz metin parola arar. | E2E-19 |
| R-PWD-12 | Bankanın gerçek değerleri yok, örnek profil açıkça işaretli | — | — | — | Profil adı `TEST-PROFILI (ORNEK - BANKA DEGERI DEGIL)`, `IsSample = true`. Yönetim ekranında uyarı bandı gösterilir. | UI, UT-PWD |

## 7. Operasyon ve kapasite (NFR)

| ID | Gereksinim | Kaynak | Geçit MFT |
|---|---|---|---|
| R-NFR-01 | Binlerce tanımlı kullanıcı | K | 10.000 tanımlı kullanıcıya kadar test verisiyle doğrulanacak model. Tanımlı kullanıcı sayısı ≠ eşzamanlılık. |
| R-NFR-02 | Eşzamanlı oturum hedefi | **Varsayım V-01** | Düğüm başına 500 eşzamanlı SSH oturumu |
| R-NFR-03 | Eşzamanlı transfer hedefi | **Varsayım V-02** | Düğüm başına 100 eşzamanlı aktif transfer, 2 GB+ dosya |
| R-NFR-04 | Tek komutla yerel ortam | K | `./run.sh up` (docker yoksa yerel). `docker compose up` alternatifi. |
| R-NFR-05 | Veritabanı SQL | K (2026-11-27 ek talep: ".NET 10, veritabanı SQL") | Microsoft SQL Server 2025 + EF Core 10 |
| R-NFR-06 | Teknoloji | K | .NET 10 |

## 9. Açık konular

| ID | Konu | Durum |
|---|---|---|
| A-01 | FileOrbis resmî sayfaları ve Confluence dokümanları bu ortamdan doğrudan okunamadı. [D] işaretli maddeler doğrudan okumayla doğrulanmalı. S4'teki SIEM olay kodu tablosu görülmedi. Type=1/Type=3 değerleri yalnızca T2'ye dayanıyor. | Açık |
| A-08 | DenizBank gerçek parola politikası değerleri | Bankadan bekleniyor |
