# Hesap (`identity-service`)

identity-service kullanıcı hesaplarını, web oturumlarını (httpOnly çerezlerde erişim ve yenileme token'ı), API anahtarlarını ve öğrenme ilerlemesini yönetir.

Misafir kullanıcıda laboratuvar tamamen tarayıcıda çalışır. Kullanıcı koleksiyonunun başka cihazlarda da görünmesini isteyince bu servis devreye girer.

| | |
|--|--|
| **Port** | `5001` |
| **Teknoloji** | .NET 10, ASP.NET Identity, JWT |
| **Veritabanı** | PostgreSQL `element_identity_db` |
| **Komşular** | gateway (auth + anahtar, ortak JWT sırrı, Redis işaretleri) · notification (webhook listesi) · web-app (çerezli oturum / öğrenme) |

## Bu kutu ne yapar?

- Kayıt ve giriş. Giriş bir oturum açar (`UserSessions`) ve iki httpOnly, `SameSite=Strict` çerez kurar: `element_session` (15 dk'lık JWT) ve `element_refresh` (yalnız `/api/v1/auth/session` yoluna gider). Tarayıcı hiçbir token'ı okuyamaz ve saklamaz. `POST /api/v1/auth/session/refresh` çerezleri yeniler (yenileme token'ı her seferinde değişir; eski token 10 sn içinde yeniden gelirse aynı yeni token bir kez daha verilir, daha geç gelirse, oturum o arada kaç kez yenilenmiş olursa olsun, oturumu kapatır), `POST /api/v1/auth/session/logout` kapatır. Oturum 14 gün kullanılmazsa, en geç 90 günde biter. Karar: `docs/adr/0009-web-session-in-httponly-cookies.md`.
- API anahtarı üretir (`ele_live_` + rastgele). Gateway alışverişte ve cüzdan isteklerinde bu anahtarı sorar.
- Webhook kaydı: sipariş (`order.updated`) ya da fiyatlar (`price.updated`) değişince bildirim gidecek HTTPS adresini saklar. Hesap başına en fazla 10 kayıt olur. URL, DNS adı olan herkese açık bir HTTPS adresi olmalı; IP, localhost, tek etiketli ad ve kullanıcı:şifre içeren URL reddedilir. Silme kalıcıdır, secret da silinir. Şifre değişince ya da sıfırlanınca hesabın bütün webhook'ları silinir.
- Öğrenme: `GET/PUT /api/v1/auth/learning` keşif slug’larını ve tamamlanan rotaları tutar. Listede olmayan slug yazılmaz; izin listesi `known-compounds.json` + `lessons.json`.
- Profil, veri indirme, şifre değiştirme ve hesap silme (`HESABIMI SİL` onayıyla).
- Hesap silmeyi `UserDeletedEvent` ile duyurur; wallet, order ve shipment kendi kayıtlarını siler. Olay hesapla aynı yazımda outbox'a girer ve yaklaşık yarım saat sonra bir kez daha yayınlanır (silme anında süren siparişin sonradan açtığı kargo kaydı için). Karar: `docs/adr/0006-account-deletion-reaches-every-service.md`.
- Gateway için iç uç: `POST /api/v1/internal/api-keys/validate`.

Şifre değişince veya sıfırlanınca ya da hesap silinince anahtarlar ve bütün oturumlar kapanır (gateway'e Redis'te işaretlenir), webhook'lar silinir ve yeniden giriş gerekir. Redis o an kapalıysa kapanan oturum `EndedSessions` tablosunda borç olarak kalır ve Redis dönünce işaretlenir. Redis işareti aldıktan sonra çökerse son yaklaşık bir saniyenin işaretleri kaybolabilir; öyle bir oturumun erişim token'ını gateway süresi dolana kadar (en çok 15 dk) kabul eder, bu servis hemen reddeder. Şifre isteyen hesap işlemleri (silme, şifre değiştirme) girişle aynı kilidi paylaşır: 5 hatalı denemeden sonra ~15 dk kilit (429); denemeler aynı anda gelse de tek tek sayılır. Bilinmeyen adresle giriş, yanlış şifreyle aynı cevabı alır. Sıfırlama ve doğrulama e-postası hesap başına 2 dakikada en fazla bir kez gider; yanıt her durumda aynıdır.

## Ne yapmaz?

Cüzdan burada değil, wallet-service’te; hesap silinince onu bu servis silmez, yalnız duyurur. RabbitMQ'dan olay dinlemez ve giriş broker'a bağlı değildir: RabbitMQ yokken `/health` `Degraded` ama `200` döner, duyurular outbox'ta bekler. Platform şu an e-postasız beta olarak çalışıyor: e-posta çoğu kurulumda kapalı ve `GET /api/v1/auth/capabilities` e-postanın açık olup olmadığını bildirir. E-posta kapalıyken şifremi unuttum isteği 503 döner; sahte bir "gönderildi" yanıtı verilmez. Resend entegrasyonu sonraya kaldı (SMTP env).

Captcha olarak Cloudflare Turnstile kullanılır. `CAPTCHA_SECRET_KEY` boşsa (yerelde) captcha kapalıdır. Doluysa kayıt ve giriş token ister; web tarafında `VITE_CAPTCHA_SITE_KEY` gerekir ve imaj yeniden derlenir. `capabilities.captcha` gerçek durumu bildirir.

Mağaza SKU’sunu ve bilimsel JSON’u barındırmaz; yalnız öğrenme izin listesini gömülü JSON’dan okur. Identity imajı eskiyse rota tavanı da eski kalır; imajı yeniden derle.

Ayrı bir Learning Progress servisi yok; ilerleme bu servisin token’ında ve kaydında tutulur.

## Kod nasıl düzenli?

| Proje | İçinde ne var |
|--|--|
| `Element.Services.Identity.Core` | `Entities/`: kurallar (oturum, anahtar, webhook, öğrenme, silme). `Application/`: her iş için bir kullanım durumu ve dışarıdan istediği kapılar (`Ports/`). Hiçbir pakete bağlı değildir. |
| `Element.Services.Identity.Infrastructure` | Kapıların adaptörleri: PostgreSQL ve ASP.NET Identity (`Persistence/`), Redis, SMTP, captcha, JWT ve arka plan işleri (`Services/`). |
| `Element.Services.Identity.API` | HTTP: denetleyiciler, çerezler ve kurulum (`IdentityServices.cs`). |

Yeni bir kural önce `Entities/` içinde testle, yeni bir iş `Application/` içinde yazılır. İlkeler, kilitler ve bilinen sınırlar: [kod kılavuzu](../docs/kilavuz/identity.md), "Tasarım ilkeleri".

## Kimle konuşur?

```
web-app → gateway → identity (kayıt/giriş/öğrenme/anahtar)
gateway → POST /internal/api-keys/validate (gateway olumlu cevabı Redis'te 30 sn hatırlar)
identity → Redis (gateway'inki): iptal edilen anahtarın kaydına `revoked` (ADR 0007), kapanan oturuma `session:<id> = ended` yazar (ADR 0009)
notification → GET /internal/webhooks (order.updated: müşterinin kayıtları; price.updated: herkes, after + limit ile sayfa sayfa)
```

## Nasıl açılır?

Tam platform: `./deploy/scripts/present-platform.ps1`.

Yalnız bu servis: `docker compose --env-file docker/.env up -d --build identity-service`

Host’ta (Postgres ayakta olmalı):

```powershell
dotnet run --project identity-service/Element.Services.Identity.API/Element.Services.Identity.API.csproj
```

## Sık uçlar

Tüm uçlar kapı üzerinden çağrılır: `http://localhost:5000/...`

| Ne yapmak istiyorsun | İstek |
|----------------------|--------|
| Kayıt | `POST /api/v1/auth/register` |
| Giriş | `POST /api/v1/auth/login` → iki httpOnly çerez; betikler için gövdede 15 dk'lık JWT |
| Oturumu yenile / kapat | `POST /api/v1/auth/session/refresh` / `POST /api/v1/auth/session/logout` |
| Ben kimim | `GET /api/v1/auth/profile` (oturum çereziyle ya da `Authorization: Bearer …`) |
| Öğrenme oku / birleştir | `GET` / `PUT /api/v1/auth/learning` |
| Anahtar üret | `POST /api/v1/api-keys/generate` |
| Verimi indir | `GET /api/v1/auth/export` |
| Hesabı sil | `POST /api/v1/auth/delete` |
| Mail / captcha açık mı | `GET /api/v1/auth/capabilities` → `passwordRecovery`, `captcha` |

İç uçlar (`/internal/...`) tarayıcıdan çağrılmaz ve `INTERNAL_API_KEY` ister; anahtar eksik ya da yanlışsa `403` döner.

Swagger (Development): http://localhost:5001/swagger

## Ortam

| Değişken | Ne işe yarar |
|----------|----------------|
| `ConnectionStrings__DefaultConnection` | Postgres |
| `JwtSettings__Secret` | token imzası ve yenileme token'larının türetildiği anahtar (zorunlu; geliştirme değeri yalnız `appsettings.Development.json`’da); gateway'e de aynı değer verilir |
| `JwtSettings__ExpiryMinutes` | erişim token'ının ömrü (varsayılan 15) |
| `Session__IdleDays` / `Session__LongestDays` | oturumun kullanılmadan ve en çok kaç gün süreceği (14 / 90) |
| `Session__EndedMarkRetryEvery` | Redis'e yazılamamış oturum işaretlerinin ne sıklıkla yeniden deneneceği (varsayılan `00:00:10`) |
| `RedisConnection` | gateway'in Redis'i: anahtar iptal ve oturum kapandı işaretleri |
| `PUBLIC_WEB_ORIGIN` | sıfırlama e-postasındaki site adresi; https ise çerezler `Secure` olur |
| SMTP / mailer | yoksa şifre kurtarma kapalı |
| `CAPTCHA_SECRET_KEY` | Turnstile secret; boşsa captcha kapalı |
| `RabbitMQ__Host` / `__Port` / `__Username` / `__Password` | hesap silme duyurusunun gittiği broker |
| `AccountErasure__FollowUpAfter` | ikinci duyurunun gecikmesi (varsayılan `00:30:00`) |

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| Öğrenme 400 | İstemci katalogda olmayan slug gönderiyor |
| Eski keşif tavanı | Identity imajı güncel `known-compounds.json` taşımıyor |
| Giriş 401 | yanlış şifre |
| İç uç 403, gateway müşteriye 503 | `INTERNAL_API_KEY` iki serviste aynı değil ya da burada boş |
| Şifre değişince webhook'a bildirim gelmiyor | Beklenen davranış: yeni şifre webhook'ları siler, yeniden kaydet |
| Giriş çalışıyor ama sonraki istekler 401 | gateway'in `JwtSettings__Secret`'i identity'ninkiyle aynı değil, ya da sayfa ile API farklı sitelerde (çerez `SameSite=Strict`) |
| Silinen hesabın cüzdanı ya da siparişi duruyor | Siparişler yaklaşık 10 dakika sonra silinir; geç yazılan bir kayıt yarım saat sonra (ikinci duyuru). Hâlâ duruyorsa `OutboxMessage` tablosunda bekleyen satır var mı ve RabbitMQ'ya ulaşılıyor mu bak; wallet/order/shipment kuyrukları `UserDeletedEvent` exchange'ine bağlı olmalı |
| Çıkış yapan oturum gateway'de hâlâ geçiyor | Redis'e ulaşılamıyor: `EndedSessions` tablosunda bekleyen satır var mı ve loglarda "ended web sessions" uyarısı var mı bak. Redis çöküp son işaretleri kaybettiyse kendiliğinden, en çok 15 dk içinde kapanır |
| Servis açılırken `Session:` ile başlayan hata | `Session__IdleDays`, `Session__LongestDays` ya da `Session__EndedMarkRetryEvery` pozitif değil |
| Giriş 429 | kilit (5 hatalı deneme, ~15 dk) veya gateway auth hız sınırı |

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md) · [Kod kılavuzu (her fonksiyon)](../docs/kilavuz/identity.md)
