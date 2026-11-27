# Geçit MFT — Ürün ve Teknik Spesifikasyon

Sürüm: 1.0 (ilk çalışan sürüm) · Tarih: 2026-11-27 · Gereksinim kaynağı: [requirements.md](requirements.md) · Mimari: [architecture.md](architecture.md)

## 1. Ürün özeti

Geçit MFT, DenizBank'ın kurum içinde çalışan bağımsız bir yönetilen dosya transferi (MFT) ürünüdür. İşlevsel referans FileOrbis Smart SFTP ve Workflow'dur. Kod ve arayüz özgündür. Ürün altı bileşenden oluşur:

1. **SFTP sunucusu.** Partnerler bankaya bağlanır (gelen).
2. **SFTP istemcisi.** Banka partnere bağlanır (giden). Host key sabitlenir.
3. **Workflow motoru.** Yükleme tamamlanınca sıralı adımlar çalışır: Encrypt, Decrypt, SandboxScan, Copy, Move, Delete, CreateFolder, Compress, Extract.
4. **Cutover (geçiş) servisi.** İlk başarılı girişte eski SFTP erişimi bankanın kapatma servisi üzerinden kapatılır. Kapatma doğrulanmadan yeni sistemde dosya erişimi açılmaz.
5. **Kimlik ve parola politikası.** Yapılandırılabilir politika, süreli ve tek kullanımlık geçici parola, ilk girişte zorunlu değişim, servis hesabı aktivasyonu.
6. **Migration aracı (`gecit-migrate`).** Eski sistem dışa aktarımından önizleme, eşleme, içe aktarım, Copy/Move kuralı üretimi, hata raporu ve mutabakat.

Web arayüzü Next.js ve Ant Design ile ayrı bir uygulamadır (`web/`). Yönetim ekranları (`/`, `/organizations`, `/users` …) operasyon ve güvenlik yöneticileri içindir. Partner portalı (`/portal/login`, `/portal/change-password`, `/portal/files`) web kanalıyla giriş yapan insan kullanıcılar içindir.

## 2. Roller

| Rol | Yetki |
|---|---|
| `Admin` | Kurum, kullanıcı, anahtar, yetki, partner uç noktası, workflow tanımları |
| `Operator` | Transfer arama, workflow çalışmalarını görme ve yeniden çalıştırma, geçiş durumunu görme |
| `SecurityAdmin` | Parola politikası, geçiş kapsamı (kurum `CutoverMode`) |
| `Approver` | Servis hesabı aktivasyonunu onaylama (dört göz: oluşturan kişi onaylayamaz) |
| Partner kullanıcısı (insan) | SFTP veya portal ile kendi kurum kökünde, verilen izinler ölçüsünde dosya işlemi |
| Servis hesabı | Yalnızca SSH anahtarıyla SFTP |

## 3. Kimlikler ve dosya alanı

- **Kurum** (`Organization`): `Code` benzersizdir. Her kurumun bir depolama kökü (`RootPath`) ve geçiş kipi (`CutoverMode`: `None` | `PerUser` | `PerOrganization`) vardır.
- **Kullanıcı** (`UserAccount`): `Username` sistem genelinde benzersizdir. `Kind`: `Human` | `Service`. `Status`: `PendingActivation` | `Active` | `Locked` | `Disabled`.
- **Eski kimlik** (`LegacyIdentity`): Eski SFTP sistemindeki kullanıcı adı ile yeni kullanıcının ve kurumun eşlemesidir. Geçiş kapsamı bu tablodan hesaplanır.
- **SSH anahtarı** (`SshPublicKey`): ECDSA (nistp256/384/521) ve RSA (≥ 2048, öneri 3072). SHA256 parmak izi kullanıcı başına benzersizdir.
- **Klasör izni** (`FolderPermission`): `List`, `Read`, `Write`, `Delete`, `Rename`, `MkDir` bayrakları. Kullanıcıya veya kurumun tüm kullanıcılarına (`UserId = null`) atanır. En uzun yol öneki geçerlidir. Kullanıcı izni kurum iznini geçersiz kılar.
- **Sanal dosya sistemi:** SFTP kullanıcısı `/` olarak kendi kurum kökünü görür. Yollar normalleştirilir. `..` kök dışına çıkamaz. Sembolik bağlantılar izlenmez. Başka kurumun alanı hiçbir şekilde adreslenemez.

## 4. SFTP sunucusu (gelen)

- Protokol: SSH-2, SFTP v3 (OpenSSH `sftp`, WinSCP, FileZilla uyumlu). Port: 2222 (yapılandırılabilir).
- Kimlik doğrulama yöntemleri: `publickey`, `password`, `keyboard-interactive`.
- `keyboard-interactive` normal kullanıcıya tek "Parola:" istemi gösterir. Geçici parolası olan kullanıcıya üç istem ardışık turlarda gösterilir: "Geçici veya mevcut parola", "Yeni parola", "Yeni parola (tekrar)". Bu sayede standart `sftp kullanici@host` komutu, ek araç gerektirmeden aktivasyonu tamamlar (bkz. §9.3).
- `exec passwd` komutu (`ssh -p 2222 kullanici@host passwd`) parola değişimi içindir.
- Desteklenen SFTP işlemleri: `OPEN`, `CLOSE`, `READ`, `WRITE`, `LSTAT`, `STAT`, `FSTAT`, `SETSTAT`/`FSETSTAT` (yok sayılır ve başarı döner), `OPENDIR`, `READDIR`, `REMOVE`, `MKDIR`, `RMDIR`, `REALPATH`, `RENAME`. Desteklenmeyen işlemler `SSH_FX_OP_UNSUPPORTED` döner.
- **Yükleme yaşam döngüsü:**
  1. `OPEN(write)` ile `staging/{transferId}.gecit-part` dosyası açılır ve `Transfer(Result=InProgress)` kaydı oluşur.
  2. `WRITE` paketleri sırayla yazılır ve SHA-256 artımlı hesaplanır. Sıra dışı ofset gelirse hash yeniden okuma ile hesaplanır.
  3. `CLOSE` geldiğinde dosya fsync edilir ve hedefe atomik olarak taşınır (aynı dosya sistemi). Kayıt `Result=Success` ve `Sha256` ile güncellenir, audit `Upload (foType=3)` yazılır ve workflow tetiklenir.
  4. `CLOSE` gelmeden oturum biterse hazırlık dosyası silinir, kayıt `Result=Incomplete` olur. Hedef klasörde hiçbir şey görünmez ve workflow tetiklenmez.
- **İndirme:** `OPEN(read)` ile `Transfer(Operation=Download)` kaydı açılır. Okunan baytlar üzerinden SHA-256 hesaplanır. Dosyanın tamamı sıralı okunduysa `Result=Success`, kısmi okunduysa `Incomplete` olur. Audit `Download (foType=1)` yazılır.
- Her dosya işlemi `FileAccessGate`'ten geçer (§8.4).

## 5. SFTP istemcisi (giden) ve partner uç noktaları

- `PartnerEndpoint`: `Host`, `Port`, `Username`, kimlik (parola: Data Protection ile şifreli; özel anahtar: dosya yolu), `HostKeySha256` (zorunlu), `RemoteDirectory`.
- İşlemler: `POST /api/endpoints/{id}/push` (yerel kurum alanından uzağa), `POST /api/endpoints/{id}/pull` (uzaktan yerel alana).
- **Host key doğrulaması:** Bağlantı sırasında sunucu host key'inin SHA256 parmak izi pinle karşılaştırılır. Uyuşmazlıkta kimlik doğrulama başlamadan bağlantı kesilir, `Transfer.Result=HostKeyMismatch` olur ve audit `HostKeyMismatch` yazılır. Pin boşsa bağlantı kurulmaz (TOFU yoktur). Pin, `POST /api/endpoints/{id}/scan-hostkey` ile okunup **yönetici onayıyla** kaydedilir.
- **Bütünlük:** Gönderimde SHA-256 akış sırasında hesaplanır. Gönderim sonrası uzak dosya boyutu doğrulanır. `verifyByReadBack=true` ise uzak dosya geri okunup hash karşılaştırılır. Uzağa önce `.gecit-part` adıyla yazılır, sonra yeniden adlandırılır.

## 6. Workflow

### 6.1 Tanım

`WorkflowDefinition` şu alanlardan oluşur: `Name`, `OrganizationId`, `TriggerFolder` (ör. `/inbox`), `FilePattern` (glob, ör. `MUTABAKAT_*.csv`), `Enabled` ve sıralı `Steps[]`. Her adımın `Order`, `Action` ve `Config` (JSON) alanları vardır. Yönetim ekranında adım eklenir, silinir ve yukarı/aşağı taşınır. Tanım değişince sürüm numarası artar. Çalışmakta olan akışlar başladıkları sürümün adım listesinin anlık görüntüsünü kullanır.

### 6.2 Çalışma modeli

- Tetikleyici: `UploadCompleted` olayı. Klasör ve desen eşleşmesi aranır.
- `WorkflowRun` idempotency anahtarı `DefinitionId + SourcePath + SourceSha256` üzerinde benzersizdir.
- Migration aracı, aynı (kurum, kaynak klasör, desen) üzerindeki eski işleri **tek** workflow'da birleştirir: önce Copy adımları (iş sırasıyla), en sonda tek Move. Aynı grupta birden fazla Move varsa `ConflictingMoves` hatası verilir. Ayrı workflow'lar aynı dosya üzerinde yarışamaz. Aynı içerik aynı yola tekrar yüklenirse yeni run açılmaz. İçerik farklıysa yeni run açılır.
- Her run bir **geçerli dosya** (`CurrentPath`) taşır. Adımlar bu dosya üzerinde çalışır ve bir sonraki geçerli dosyayı belirler.
- Her adım için `WorkflowStepRun` kaydı tutulur: `State` (`Pending`, `Running`, `Succeeded`, `Skipped`, `AlreadyDelivered`, `Failed`, `Blocked`), `StartedAt`, `EndedAt`, `InputPath`, `OutputPath`, `Sha256`, `Message`.
- Bir adım başarısız olursa run `Failed` olur. SandboxScan sonuç vermezse run `Blocked` olur. Sonraki adımlar çalışmaz.
- **Yeniden çalıştırma:** `POST /api/workflow-runs/{id}/retry` çağrısı ilk tamamlanmamış adımdan devam eder. Süreç çökerse kira (`LeaseUntil`) süresi dolan `Running` run'lar işçi tarafından otomatik devralınır.
- **Teslimat defteri:** Copy ve Move hedefe yazdığında `Delivery(RunId, StepOrder)` kaydı aynı transaction'da oluşur. Bu çift benzersizdir. Yeniden çalıştırmada:
  - Defter kaydı varsa adım `AlreadyDelivered` olur.
  - Defter kaydı yok ama hedefte aynı SHA-256'lı dosya varsa (çökme dosya yazımı ile DB kaydı arasında olduysa) adım `AlreadyDelivered` olur ve defter kaydı oluşturulur.
  - Hedefte farklı içerikli dosya varsa `onConflict` uygulanır (varsayılan `fail`).

  İkinci teslimat oluşmaz.

### 6.3 Aksiyonlar

| Aksiyon | Config | Davranış | CurrentPath sonrası |
|---|---|---|---|
| `SandboxScan` | `timeoutSeconds` (60), `pollIntervalMs` (1000), `quarantineFolder` (opsiyonel) | Dosyayı tarama servisine akış halinde gönderir (§6.4). `clean` ve hash eşleşmesi başarıdır. `malicious` olursa `Failed` olur, dosya karantinaya alınabilir. Diğer tüm sonuçlar `Blocked` (fail-closed) olur. | değişmez |
| `Copy` | `targetFolder`, `onConflict` (`fail`, `overwrite`, `skip-if-same`) | Geçici ada kopyalar, hash doğrular, atomik olarak yeniden adlandırır. Kaynak yerinde kalır. | değişmez |
| `Move` | `targetFolder`, `onConflict` | Copy ile aynı adımları uygular, sonra **hedef hash doğrulandıktan sonra** kaynağı siler | hedef |
| `Delete` | `path` (opsiyonel; boşsa geçerli dosya) | Siler | `null` (geçerli dosya silindiyse) |
| `CreateFolder` | `path` (şablon: `{yyyy}`, `{MM}`, `{dd}`, `{runId}`) | Klasörü idempotent olarak oluşturur | değişmez |
| `Encrypt` | `keyId`, `deleteInput` | AES-256-GCM, 64 KB'lık parçalar, `.genc` | çıktı |
| `Decrypt` | `keyId`, `deleteInput` | GCM etiketi doğrulanmazsa `Failed` | çıktı |
| `Compress` | `deleteInput` | ZIP (Deflate) | çıktı |
| `Extract` | `targetFolder`, `maxEntries` (1000), `maxTotalBytes` (10 GB) | Zip-slip ve boyut sınırı denetimi uygulanır | çıkarılan klasör |

`targetFolder` her zaman kurum köküne görelidir ve kök dışına çıkamaz. Tüm aksiyonlar akış halindedir ve dosyayı belleğe almaz.

### 6.4 Sandbox tarama sözleşmesi (`ISandboxScanner`, HTTP)

Gerçek bir tarama servisi (ör. kurumsal sandbox veya AV geçidi) aşağıdaki sözleşmeyi bir bağdaştırıcı ile sağlamalıdır.

```
POST /v1/scans
  Authorization: Bearer <token>
  Content-Type: application/octet-stream
  X-File-Name: <ad>           X-File-Sha256: <hex>       X-Correlation-Id: <runId>:<stepOrder>
  <gövde: dosya baytları, akış>
→ 202 {"scanId":"...","status":"pending"}
→ 200 {"scanId":"...","status":"clean|malicious|error","sha256":"...","engine":"...","details":"..."}

GET /v1/scans/{scanId}
→ 200 {"scanId":"...","status":"pending|clean|malicious|error","sha256":"...","engine":"...","details":"...","sanitizedUrl":null}
→ 404 bilinmeyen tarama
```

Karar kuralları (fail-closed):

| Durum | Adım sonucu | Teslimat |
|---|---|---|
| `clean` ve `sha256` gönderilenle aynı | `Succeeded` | devam |
| `clean` ama `sha256` farklı | `Blocked` (bütünlük) | yok |
| `malicious` | `Failed` (+ karantina) | yok |
| `error`, `pending` iken timeout, 4xx/5xx, bağlantı hatası, geçersiz JSON | `Blocked` (`ScanUnavailable`) | yok |

`Blocked` run operatör tarafından yeniden denenebilir. Deneme tarama adımından başlar.

## 7. Eski erişim kapatma (cutover) API sözleşmesi

Bu sözleşmeyi **bankanın eski SFTP sistemini yöneten servisi** uygular. Geçit MFT istemcidir. Depodaki `tools/Gecit.LegacyCloser` bu sözleşmenin OpenSSH tabanlı eski sistem için çalışan örnek uygulamasıdır.

### 7.1 Kimlik doğrulama ve bütünlük

- `Authorization: Bearer <token>` (servis hesabı token'ı). Üretimde ek olarak mTLS önerilir.
- `X-Gecit-Timestamp: <unix saniye>` ve `X-Gecit-Signature: hex(HMAC-SHA256(secret, timestamp + "." + body))`. Sunucu ±300 sn dışındaki istekleri reddeder (401).
- `Idempotency-Key: <closureId>`.

### 7.2 İstek

```
POST /v1/closures
{
  "closureId": "6f1c…",                 // Geçit tarafından üretilir, cutover kaydında saklanır, her denemede aynı
  "cutoverId": "9a2d…",
  "scope": { "type": "user" | "organization", "organizationCode": "ACME" },
  "subjects": [ { "legacyUsername": "acme_a", "kind": "human" | "service" } ],
  "trigger": { "channel": "sftp" | "web" | "sftp-key", "username": "acme.a", "authenticatedAt": "2026-11-27T10:00:00Z" },
  "requestedAt": "2026-11-27T10:00:00Z"
}
```

### 7.3 Yanıt

```
202 Accepted | 200 OK
{
  "closureId": "6f1c…",
  "status": "pending" | "completed" | "failed",
  "subjects": [
    { "legacyUsername": "acme_a", "newConnectionsBlocked": true, "activeSessionsTerminated": true, "terminatedSessionCount": 1 }
  ],
  "verifiedAt": "2026-11-27T10:00:01Z",
  "error": null
}
```

- Aynı `closureId` ile tekrar gelen POST işlemi **yeniden uygulamaz**. Mevcut kaynağı 200 ile döner. Gövde farklıysa 409 döner.
- `GET /v1/closures/{closureId}` aynı gövdeyi döner, bilinmiyorsa 404.
- `completed` yalnızca **her** subject için `newConnectionsBlocked = true` ve `activeSessionsTerminated = true` olduğunda verilir. Açık oturum sonlandırılamadıysa (ör. süreç ölmüyor) durum `pending` kalır ve servis yeniden dener, ya da `failed` döner.

### 7.4 Geçit tarafı durum makinesi ve yeniden deneme

```
(ilk başarılı kimlik doğrulama)
        │  INSERT CutoverRecord (ScopeType, ScopeKey benzersiz) — çakışırsa mevcut kayıt kullanılır
        ▼
   Triggered ──POST──► ClosureRequested ──(status=completed ve doğrulama alanları true)──► Completed
        ▲                │   │
        │                │   └─ timeout / bağlantı hatası / 5xx / yanıt kaybı: durum korunur, Attempts++, NextAttemptAt = backoff
        │                └──── status=pending: NextAttemptAt = now + poll
        └── status=failed: Failed (operatör yeniden tetikleyebilir; dosya erişimi kapalı kalır)
```

- İşçi her denemede önce `GET /v1/closures/{closureId}` çağırır. 404 dönerse aynı `closureId` ile POST eder. Yanıt kaybolsa bile eski sistemde kapatma bir kez uygulanır ve sonraki GET `completed` döner.
- Backoff: 1, 2, 4, 8, 16, 30, 60 sn ve ardından her 60 sn. 10 denemeden sonra audit `CutoverStalled` olayı (alarm) yazılır.
- Eşzamanlılık:
  - Kayıt oluşturma benzersiz indeksle korunur.
  - İşleme, `LeaseOwner` ve `LeaseUntil` alanlarının koşullu `UPDATE` ile alınmasıyla korunur. Birden çok düğüm veya yeniden başlatma iki işçinin aynı kaydı aynı anda işlemesine izin vermez.
  - Aynı kaydı iki işçi sırayla işlese bile `closureId` sabittir ve eski sistem tarafı idempotenttir.

### 7.5 Kapsam

| `CutoverMode` | Tetikleyici | `ScopeKey` | Subjects |
|---|---|---|---|
| `None` | — | — | Geçiş yok. Dosya erişimi cutover'a bağlı değildir. |
| `PerUser` | Kullanıcının ilk başarılı girişi | `user:{userId}` | Yalnızca o kullanıcıya eşlenmiş eski kimlikler. Aynı kurumdaki diğer kullanıcılar etkilenmez. |
| `PerOrganization` | Kurumdaki herhangi bir kullanıcının veya servis hesabının ilk başarılı girişi | `org:{orgId}` | Kuruma eşlenmiş **tüm** eski kimlikler (insan + servis) |

## 8. Kimlik doğrulama, parola ve erişim kapısı

### 8.1 Parola politikası

`PasswordPolicy` alanları: `MinLength`, `RequireUpper`, `RequireLower`, `RequireDigit`, `RequireSpecial`, `DisallowUsername`, `HistoryCount`, `MaxAgeDays`, `MaxFailedAttempts`, `LockoutMinutes`, `TempPasswordValidityMinutes`.

Yalnızca `SecurityAdmin` değiştirebilir. Değişiklikler audit'e yazılır.

**Varsayılan profil:** `TEST-PROFILI (ORNEK - BANKA DEGERI DEGIL)`, `IsSample = true`. Değerler: 12 / büyük harf / küçük harf / rakam / özel karakter / 5 geçmiş / 90 gün / 5 deneme / 15 dk / geçici parola 1440 dk. Bunlar **örnek test değerleridir**. Bankanın gerçek değerleri verildiğinde yeni profil olarak girilmelidir. Yönetim ekranı `IsSample` profili etkinken kırmızı uyarı bandı gösterir.

Parola hash'i: PBKDF2-HMAC-SHA512, 210.000 iterasyon, 16 bayt salt.

### 8.2 Hatalı deneme ve kilit

Başarısız deneme sayacı **kanaldan bağımsızdır** (SFTP, web ve keyboard-interactive aynı sayacı paylaşır). `MaxFailedAttempts` aşılınca `LockoutUntil = now + LockoutMinutes` atanır. Kilitliyken doğru parola da reddedilir. Başarılı giriş sayacı sıfırlar. **Başarısız giriş geçiş başlatmaz.**

### 8.3 Geçici parola ve aktivasyon

- `POST /api/users/{id}/temporary-password {channel: email|sms}`: 16 karakterlik rastgele parola üretilir. **Yalnızca hash** `TemporaryCredential` tablosunda saklanır. Süre `TempPasswordValidityMinutes`'tır. Yeni geçici parola eskisini geçersiz kılar. Parola `INotificationSender` ile iletilir ve API yanıtında **dönmez**.
- Geliştirme ortamında `DevOutboxNotificationSender` iletiyi `data/outbox/` klasörüne (izin 0700) yazar. Log'a yazmaz. Üretimde SMTP/SMS sağlayıcı bağdaştırıcısı kullanılır (gerçek sağlayıcı ile doğrulama kapsam dışıdır, bkz. rapor).
- Geçici parola ile başarılı kimlik doğrulama `UsedAt` alanını doldurur (tek kullanım) ve `MustChangePassword = true` atar. Kullanılmış veya süresi dolmuş geçici parola reddedilir ve başarısız deneme sayılır.
- Zorunlu değişim tamamlanana kadar dosya erişimi yoktur. Değişim yolları:
  1. **Web:** `/portal` girişinden sonra parola değiştirme ekranına zorunlu yönlendirme.
  2. **SFTP (keyboard-interactive):** `sftp kullanici@host` komutu "Geçici parola / Yeni parola / Yeni parola (tekrar)" sorar. Politika ihlalinde neden gösterilir ve yeniden sorulur (en çok 3 kez). Başarılı olursa oturum açılır.
  3. **SFTP (exec):** `ssh -p 2222 kullanici@host passwd`.
- Yalnızca `password` yöntemiyle bağlanan ve keyboard-interactive desteklemeyen istemciler için: Geçici parola ile oturum açılır ancak tüm dosya işlemleri `PERMISSION_DENIED` döner ve "Parola değişimi gerekli: ssh -p 2222 kullanici@host passwd veya portal" mesajı verilir.

### 8.4 Servis hesabı aktivasyonu (SSH anahtarı)

1. `Admin` servis hesabını oluşturur. Durum `PendingActivation` olur, hesabın parolası yoktur.
2. `Admin` açık anahtarı kaydeder.
3. **Farklı** bir `Approver` parmak izini (bant dışı teyitle) onaylar: `POST /api/users/{id}/approve-activation {fingerprint}`. Durum `Active` olur.
4. Onay olmadan anahtarla kimlik doğrulama reddedilir.
5. İlk başarılı anahtar girişi, kanalı `sftp-key` olarak kaydeder ve geçişi tetikler.

### 8.5 FileAccessGate

Her SFTP dosya işlemi (`OPEN`, `OPENDIR`, `REMOVE`, `MKDIR`, `RMDIR`, `RENAME`, `STAT`) ve portal dosya çağrısı aşağıdaki sırayla denetlenir:

1. `MustChangePassword` → red (`PasswordChangeRequired`).
2. Kullanıcı için geçiş gerekiyorsa (kurum `CutoverMode != None` ve kullanıcının kapsamında `LegacyIdentity` varsa) kapsam kaydı `Completed` olmalıdır. Değilse en fazla `GateWaitSeconds` (varsayılan 15) boyunca 250 ms aralıkla beklenir. Hâlâ tamamlanmamışsa red (`CutoverPending`).
3. Klasör izni.

`REALPATH` ve `pwd` dosya erişimi sayılmaz ve kapı denetiminden geçmez.

## 9. Kanal akışları

### 9.1 Doğrudan SFTP (parola)

TCP bağlantısı → SSH el sıkışması → `password` veya `keyboard-interactive` → başarılı → `CutoverService.OnAuthenticated(user, channel="sftp")` → kayıt (yoksa) + işçi sinyali → SFTP alt sistemi açılır → ilk dosya işleminde `FileAccessGate`.

### 9.2 Web

`/portal/login` sayfası → `POST /portal/api/login` → başarılı → `OnAuthenticated(channel="web")` → `MustChangePassword` ise `/portal/change-password?forced=1` → `/portal/files` (dosya API'leri `FileAccessGate` arkasında; geçiş bekliyorsa 423 ve "dosya erişimi henüz açılmadı" ekranı).

### 9.3 Geçici parolalı SFTP kullanıcısı

`sftp kullanici@host` → keyboard-interactive: geçici parola + yeni parola ×2 → politika denetimi → parola güncellenir, geçici kimlik kullanıldı olarak işaretlenir, `MustChangePassword = false` → `OnAuthenticated(channel="sftp")` → kapı: cutover tamamlanınca dosya erişimi açılır.

### 9.4 SSH anahtarlı servis hesabı

`publickey` (ön sorgu + imza doğrulama) → anahtar `Active` + hesap `Active` → `OnAuthenticated(channel="sftp-key")` → kapı.

## 10. Kapsam dışı (ilk sürüm) ve sonraki sürüm

- AD/LDAP ve MFA (arayüz `IIdentityProvider` hazır)
- ed25519 anahtarları (seçilen SSH kitaplığı desteklemiyor; bkz. architecture §4)
- FTP/FTPS
- Zamanlanmış tetikleyiciler
- Approval (insan onaylı) akışları
- CDR ve DLP
- Kümelenmiş depolama: ilk sürüm tek düğüm, yerel veya NFS dosya sistemi. Cutover ve workflow işçileri DB kiralama ile çok düğüme hazırdır.

## 11. Varsayımlar

| ID | Varsayım | Gerekçe |
|---|---|---|
| V-01 | Düğüm başına 500 eşzamanlı SSH oturumu | 5000+ değeri lisanslı kullanıcı adedidir (teklif). Eşzamanlılık bankadan teyit edilmeli. |
| V-02 | Düğüm başına 100 eşzamanlı aktif transfer, tek dosya 2 GB+ | Akış halinde işleme nedeniyle bellek sınırlayıcı değildir. Sınırlayıcı disk ve ağdır. |
| V-03 | Eski sistemde her eski kimlik tek yeni kullanıcıya eşlenir. Bir kurum birden çok eski kimliğe sahip olabilir. | Kurum bazlı kapsam için gerekli |
| V-04 | Bankanın kapatma servisi §7 sözleşmesini sağlayacak | Hazır FileOrbis API'si yok (T2) |
| V-05 | Saat senkronizasyonu (NTP) ±60 sn | HMAC zaman damgası |
| V-06 | Partner sayısı yüzler, kullanıcı sayısı binler, workflow kuralı yüzler | Migration aracının hedef ölçeği |

## 12. API özeti (yönetim)

| Uç nokta | Açıklama |
|---|---|
| `POST /api/auth/login`, `POST /api/auth/logout` | Yönetici oturumu (cookie) |
| `GET/POST /api/organizations`, `PUT /api/organizations/{id}` | Kurumlar ve `CutoverMode` |
| `GET/POST /api/users`, `POST /api/users/{id}/temporary-password`, `POST /api/users/{id}/keys`, `POST /api/users/{id}/approve-activation`, `POST /api/users/{id}/unlock` | Kullanıcılar |
| `GET/POST/DELETE /api/permissions` | Klasör izinleri |
| `GET /api/transfers?org=&user=&file=&direction=&result=&from=&to=` | Transfer arama |
| `GET/POST/PUT /api/workflows`, `GET /api/workflow-runs`, `GET /api/workflow-runs/{id}`, `POST /api/workflow-runs/{id}/retry` | Workflow |
| `GET /api/cutovers`, `POST /api/cutovers/{id}/retry` | Geçiş durumu |
| `GET/PUT /api/password-policy` | Politika |
| `GET/POST /api/endpoints`, `POST /api/endpoints/{id}/scan-hostkey`, `PUT /api/endpoints/{id}/pin`, `POST /api/endpoints/{id}/push`, `POST /api/endpoints/{id}/pull` | Partner uç noktaları |
| `POST /api/users/{id}/legacy-identities`, `GET /api/system/host-key`, `GET /api/workflow-actions` | Eski kimlik eşleme, host key yayını, aksiyon kataloğu |
| `GET /api/audit` | Audit olayları |
| `GET /api/reports/first-logins?date=` | İlk girişler (FileOrbis'teki Excel raporunun API karşılığı, CSV) |
| `GET /health` | Sağlık |
