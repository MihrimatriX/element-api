# Kimlik servisi (identity-service)

> Kullanıcı hesaplarını, web oturumlarını (httpOnly çerezlerdeki erişim ve yenileme token'ları), API anahtarlarını, webhook kayıtlarını ve öğrenme ilerlemesini tutan servis.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10, ASP.NET Core, ASP.NET Identity, EF Core (Npgsql), JWT, MassTransit + RabbitMQ, StackExchange.Redis |
| Port | `5001` (Docker host) → konteyner içinde `8080`; `dotnet run` ile `5268` |
| Klasör | `identity-service/` |
| Veri | PostgreSQL `element_identity_db` (Identity tabloları + `ApiKeys` + `WebhookSubscriptions` + `AccountErasures`; öğrenme ilerlemesi ve e-posta gönderim zamanları `AspNetUserTokens` içinde; MassTransit `InboxState` / `OutboxMessage` / `OutboxState` tabloları) · Data Protection anahtar klasörü · gateway'in Redis'ine yalnız yazar: iptal edilen API anahtarının işareti |
| Mesajlaşma | yayınlar: UserDeletedEvent · dinlemez |

## Ne işe yarar?

Kullanıcının kim olduğunu bilen tek servis budur. Kayıt, giriş, profil, şifre değiştirme ve sıfırlama, e-posta doğrulama, veri indirme ve hesap silme burada yapılır. Giriş başarılı olunca servis bir web oturumu açar (ADR 0009): `UserSessions` tablosuna bir satır yazar ve yanıta iki httpOnly çerez koyar. `element_session` 15 dakikalık imzalı erişim token'ıdır (JWT, `session_id` iddiasıyla) ve `/api/v1` altındaki her isteğe gider; `element_refresh` opak yenileme token'ıdır, yalnız `/api/v1/auth/session` altına gider ve veritabanında yalnızca SHA-256 özeti durur. Hiçbir betik bu çerezleri okuyamaz; web uygulaması tarayıcı deposunda kimlik bilgisi tutmaz. Erişim token'ı dolmadan web uygulaması `POST /api/v1/auth/session/refresh` ile yeni bir çift alır; her yenilemede yenileme token'ı değişir. Yerine yenisi verilmiş token 10 saniye içinde yeniden gelirse (iki sekme aynı anda yeniledi ya da yanıt yolda kayboldu) yalnız yeni bir erişim çerezi verilir; daha sonra gelirse çalınmış sayılır ve oturum kapanır. Oturum 14 gün kullanılmazsa, her durumda da girişten 90 gün sonra biter; bir hesabın en çok 20 açık oturumu olur, 21. giriş en uzun süredir yenilenmemiş olanı kapatır. Girişin gövdesi betikler için aynı erişim token'ını `token` alanında da döner.

Tarayıcıdan gelen istek önce gateway'e (`http://localhost:5000`) gelir. Gateway `/api/v1/auth/**`, `/api/v1/api-keys/**` ve `/api/v1/webhooks/**` yollarını bu servise yönlendirir. Gateway web oturumunun çerezini bu servise `Authorization: Bearer` olarak iletir. Servis JWT'yi kendisi doğrular. Ayrıca jetondaki `security_stamp` değerini veritabanındakiyle karşılaştırır ve `session_id` ile oturumun hâlâ açık olduğuna bakar; `session_id` taşımayan jeton reddedilir. Çıkış, şifre değişimi ya da sıfırlaması ve hesap silme oturum satırlarını siler ve gateway'in Redis'ine `session:<kimlik>` altında `ended` işareti yazar (erişim token'ının ömrü artı bir buçuk dakika); böylece gateway de kapanan oturumun token'ını süresi dolmadan reddeder. Silinmiş bir hesabın jetonu da bu kontrolde reddedilir.

Market API'sini kullanacak geliştirici burada `ele_live_…` biçiminde bir API anahtarı üretir. Veritabanında anahtarın kendisi tutulmaz, yalnızca SHA-256 özeti tutulur. Gateway anahtarı `POST /api/v1/internal/api-keys/validate` iç ucuyla bu servise sorar ve olumlu cevabı Redis'te 30 saniye hatırlar; o sürede yeniden sormaz. Bu servis de bir anahtar geçersiz olduğu anda (tek anahtar iptali, şifre değişikliği ya da sıfırlaması, hesap silme) gateway'in Redis'indeki aynı kaydın üzerine `revoked` yazar, bu yüzden bir iptal yine bir sonraki istekte geçerli olur (ADR 0007). İşaret veritabanı onayından sonra yazılır ve yazılamazsa iptal yine başarılıdır: Redis'e ulaşılamadıysa uyarı loglanır ve anahtar gateway'de en çok 30 saniye daha çalışır. Yeni anahtar üretilirken kullanıcının iptal edilmiş anahtarlarından yalnızca en yeni 20'si kalır, eskileri silinir (eskiden her web girişi bir `Web Dashboard Key` üretiyordu; artık web oturumu çerezle çalışır).

Webhook kayıtları da burada durur. Bir olay olduğunda notification servisi kime haber vereceğini `GET /api/v1/internal/webhooks` ile buradan öğrenir. Liste sayfalıdır: `order.updated` tek müşterinin en çok 10 kaydını döner, ama `price.updated` herkese gider ve abone sayısının üst sınırı yoktur. Sayfalar birincil anahtara göre sıralıdır ve sonraki sayfa "şu kimlikten sonrası" diye istenir (`after`); böylece sayfa nereden başlarsa başlasın aynı maliyetle okunur ve notification sayfaları gezerken eklenen ya da silinen bir kayıt başka bir kaydı iki sayfaya düşürmez. Bir hesap en fazla 10 webhook kaydedebilir. Adres, DNS adı olan ve herkese açık bir HTTPS adresi olmalıdır (IP, `localhost`, tek etiketli Docker servis adı veya `kullanıcı:şifre` içeren adres reddedilir).

Kurallar tek yerde durur. API anahtarının kuralları (biçim, özet, maskeleme, 1-10 hız sınırı, hesap başına en fazla 20 etkin anahtar, iptal edilen anahtarın bir daha açılamaması) `ApiKey` varlığındadır. Webhook kuralları (geçerli adres, desteklenen olaylar, hesap başına en fazla 10 kayıt) `WebhookSubscription` varlığındadır. Bu iki varlığın alanları dışarıdan değiştirilemez; yeni kayıt yalnızca `ApiKey.Issue` ve `WebhookSubscription.Create` ile oluşur. Denetleyiciler isteği okur, kuralı varlığa sorar ve cevabı yazar. Anahtar üretme tek bir veritabanı işlemidir (`ApiKeyService.IssueKeyAsync`): hesap satırı kilitlenir, sınır sayılır, eski iptal kayıtları silinir ve yeni anahtar eklenir; biri başarısız olursa hiçbiri kalmaz. Şifre değişince veya sıfırlanınca anahtarların kapanması da şifre değişikliğiyle aynı işlemin içindedir.

E-postanın benzersizliğini yalnızca uygulama değil veritabanı da korur: kayıtta kullanıcı adı e-postayla aynı yazılır ve `AspNetUsers` tablosundaki `UserNameIndex` benzersiz bir indekstir. Anahtar özeti (`KeyHash`) de benzersiz indekslidir. Servisin yayınladığı tek olay hesap silme duyurusudur ve outbox ile gider (aşağıda).

Hesap silme diğer servislere de ulaşır. Cüzdan, siparişler ve kargo kayıtları başka veritabanlarındadır ve bu servis onlara dokunamaz; bunun yerine silmeyi `UserDeletedEvent` (hesabın kimliği ve silinme zamanı) ile duyurur, her servis kendi satırlarını siler. Olay MassTransit outbox'ı ile gider: `OutboxMessage` satırı, hesabı silen `SaveChanges` ile aynı yazımdadır. Hesap silindiyse duyuru da kaydedilmiştir ve RabbitMQ o an kapalı olsa bile broker dönünce gönderilir; silme reddedilirse hiçbir şey duyurulmaz. Her silme için `AccountErasures` tablosuna bir satır yazılır ve arka plandaki `AccountErasureFollowUp` işi aynı olayı `AccountErasure:FollowUpAfter` (30 dakika) sonra bir kez daha yayınlar. Sebep şudur: gateway her istekte anahtarı bu servise sorduğu için silinmiş hesap yeni bir iş başlatamaz, ama silme anında süren bir siparişin mesajları yoldadır: order-service siparişi duyuruyla birlikte durdurur ([ADR 0008](../adr/0008-order-cancellation-is-a-failed-order.md)), yine de iade, geç gelen ödeme ve kargo yanıtları ilk duyurudan sonra cüzdana, kargoya ve sipariş tablosuna yazar. İkinci duyuru bunları temizler. Dinleyenler yalnızca sildiği için tekrar zararsızdır. Bitmiş `AccountErasures` satırı 30 gün sonra silinir; silinen hesaptan bu serviste kalan tek iz bu kimliktir. Gerekçe ve elenen seçenekler: [ADR 0006](../adr/0006-account-deletion-reaches-every-service.md).

Giriş broker'a bağlı değildir. MassTransit'in sağlık kontrolü bu serviste en fazla `Degraded` bildirir: RabbitMQ yokken `/health` yine `200` döner, kayıt, giriş ve silme çalışır, duyurular outbox'ta bekler.

Öğrenme ilerlemesi (keşfedilen bileşikler ve tamamlanan dersler) için ayrı tablo yoktur. Identity'nin `AspNetUserTokens` tablosunda her başarı ayrı bir satır olarak saklanır.

Şifre isteyen hesap işlemleri (hesap silme, şifre değiştirme) girişle aynı kilit sayacını kullanır: toplam 5 hatalı şifreden sonra hesap yaklaşık 15 dakika kilitlenir ve bu uçlar da `429` döner. Böylece çalınmış bir JWT ile sınırsız şifre denenemez. Şifre yenileme ve e-posta doğrulama mailleri hesap ve amaç başına 2 dakikada en fazla bir kez gider; bu durumda da cevap aynıdır. Gönderim zamanı `AspNetUserTokens` tablosunda `ElementMail.v1` sağlayıcısıyla tutulur ve veri indirmede yer almaz.

Bu servisin yapmadıkları: cüzdan, sipariş ve sevkiyat başka servislerdedir (wallet, order, shipment); hesap silinince onları kendisi silmez, yalnızca duyurur. RabbitMQ'dan olay dinlemez. Veri indirme yalnız bu servisteki verileri kapsar. Webhook'ları kendisi göndermez, yalnızca listeyi verir. E-posta ayarı (`Mail:*`) yoksa şifre kurtarma ve e-posta doğrulama `503` döner, "gönderildi" cevabı vermez. Captcha anahtarı yoksa captcha kontrolü kapalıdır.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| POST | `/api/v1/auth/register` | Herkese açık (captcha açıksa token gerekir) | Yeni hesap açar; captcha yanlışsa veya Identity kuralları sağlanmazsa `400` (Identity'nin hata kodları `errors` alanında). |
| POST | `/api/v1/auth/login` | Herkese açık (captcha açıksa token gerekir) | E-posta ve şifreyi kontrol eder, oturum açar ve iki httpOnly çerezi kurar; gövdede 15 dakikalık JWT (`token`), `userId`, `expiresInSeconds` ve `sessionExpiresAt` döner. Yanlışsa `401`; 5. hatalı denemede hesap 15 dk kilitlenir ve o andan itibaren `429` döner. |
| POST | `/api/v1/auth/session/refresh` | Yenileme çerezi | Oturumu yeniler: iki çerezi de yeniler ve `userId`, `expiresInSeconds`, `sessionExpiresAt` döner. Token bilinmiyorsa, oturum bittiyse ya da değiştirilmiş bir token geç geldiyse (oturumu da kapatır) `401` döner ve çerezleri siler. |
| POST | `/api/v1/auth/session/logout` | Yenileme çerezi ya da JWT (ikisi de gerekmez) | Çerezdeki ya da JWT'deki oturumu kapatır, gateway'e işaretler ve çerezleri siler; her zaman `204`. |
| GET | `/api/v1/auth/profile` | JWT | Oturumdaki kullanıcının e-posta, ad, soyad, doğrulama durumu ve kayıt tarihini döner. |
| GET | `/api/v1/auth/export` | JWT | Hesabın bu servisteki tüm verisini (profil, öğrenme kayıtları, maskeli anahtarlar, webhook adresleri) JSON olarak verir; şifre özeti ve ham anahtar içermez. |
| POST | `/api/v1/auth/delete` | JWT | Şifre ve `HESABIMI SİL` onayı doğruysa hesabı siler; anahtarlar, oturumlar, webhook'lar ve ilerleme de silinir, çerezler temizlenir, silme `UserDeletedEvent` ile duyurulur (cüzdan, sipariş ve kargo kayıtları kendi servislerinde silinir). Yanlışsa `400`; hatalı şifre giriş kilidine sayılır, kilitliyse `429`. |
| GET | `/api/v1/auth/capabilities` | Herkese açık | Bu kurulumda e-posta ile kurtarma, e-posta doğrulama ve captcha açık mı, onu söyler. |
| POST | `/api/v1/auth/password/forgot` | Herkese açık | Hesap varsa (ve son 2 dakikada mail gitmediyse) şifre yenileme bağlantısı e-postalar; maili beklemez, her durumda aynı `202` cevabı verir, e-posta kapalıysa `503`. |
| POST | `/api/v1/auth/password/reset` | Herkese açık (e-postadaki token) | Bağlantıdaki token ile yeni şifre koyar, kilidi kaldırır, tüm oturumları ve API anahtarlarını kapatır. |
| POST | `/api/v1/auth/password/change` | JWT | Mevcut şifreyi doğrulayıp yenisini koyar; tüm oturumlar (bu tarayıcınınki dahil, çerezler silinir) ve tüm API anahtarları kapanır. Yanlışsa `400`; hatalı şifre giriş kilidine sayılır, kilitliyse `429`. |
| POST | `/api/v1/auth/email/send-verification` | JWT | Adres doğrulanmamışsa (ve son 2 dakikada mail gitmediyse) doğrulama bağlantısı e-postalar; cevap her zaman `202`, e-posta kapalıysa `503`. |
| POST | `/api/v1/auth/email/verify` | Herkese açık (e-postadaki token) | Bağlantıdaki token ile e-posta adresini doğrulanmış işaretler. |
| GET | `/api/v1/auth/learning` | JWT | Kullanıcının keşfettiği bileşikleri ve tamamladığı dersleri döner. |
| PUT | `/api/v1/auth/learning` | JWT | Gönderilen keşif ve dersleri mevcut ilerlemeye ekler (hiçbir şeyi silmez); katalogda olmayan değer gelirse `400`. |
| POST | `/api/v1/api-keys/generate` | JWT | Yeni API anahtarı üretir; ham anahtar yalnızca bu cevapta görünür, en fazla 20 etkin anahtar (`409`). İptal edilmiş anahtarlardan en yeni 20'si dışındakileri siler. |
| GET | `/api/v1/api-keys` | JWT | Kullanıcının tüm anahtarlarını (maskeli, iptal edilenler dahil) yeniden eskiye listeler. |
| DELETE | `/api/v1/api-keys/{id}` | JWT | Kullanıcının bir anahtarını iptal eder; başkasının anahtarıysa `404`. |
| POST | `/api/v1/webhooks` | JWT | Herkese açık HTTPS adresi (DNS adı; IP, `localhost`, tek etiketli ad ve `kullanıcı:şifre` yasak), olay listesi (`price.updated`, `order.updated`) ve imza sırrı ile webhook kaydeder. Adres veya olay geçersizse `400`, hesapta zaten 10 etkin webhook varsa `409`. |
| GET | `/api/v1/webhooks` | JWT | Kullanıcının etkin webhook'larını listeler; sır hiç dönmez. |
| DELETE | `/api/v1/webhooks/{id}` | JWT | Webhook'u kalıcı olarak siler (sırrı da gider); bulunamazsa veya başkasınınsa `404`. |
| POST | `/api/v1/internal/api-keys/validate` | İç servis anahtarı (`INTERNAL_API_KEY` başlığı) | Gateway'in sorduğu ham anahtarın sahibini ve hız sınırını döner; iç anahtar yanlışsa veya ham anahtar geçersizse `401`. |
| GET | `/api/v1/internal/webhooks?event=&customerId=&after=&limit=` | İç servis anahtarı (`INTERNAL_API_KEY` başlığı) | Bir olay için etkin webhook'ların bir sayfasını (`id`, adres, sır, olaylar) kimliğe göre sıralı döner; `order.updated` için yalnızca o müşterinin kayıtları. `limit` verilmezse 100, en az 1, en çok 200; `after` bir önceki sayfanın son `id`'sidir. `limit`'ten kısa gelen sayfa sonuncudur. İç anahtar yanlışsa `401`. |
| GET | `/api/v1` | Herkese açık | Servisin ana uç noktalarının tam adreslerini listeler (yalnızca doğrudan 5001 portundan; gateway bu yolu başka servise yönlendirir). |
| GET | `/health` | Herkese açık | Hazır olma durumu (`/health/ready` ile aynı). |
| GET | `/health/live` | Herkese açık | Süreç ayakta mı; bağımlılıkları kontrol etmez. |
| GET | `/health/ready` | Herkese açık | PostgreSQL erişilebilir mi (değilse `503`). RabbitMQ'ya ulaşılamıyorsa durum `Degraded` olur ama yanıt yine `200`'dür. |
| GET | `/info` | Herkese açık | Servis adı, sürüm, ortam ve bağlantılar. |
| GET | `/swagger` | Herkese açık (yalnızca Development) | Etkileşimli API belgesi. |

Not: Hata yanıtları `application/problem+json` biçimindedir (`title`, `status`, `detail`). Eskiden `{ "message": ... }` dönen hatalarda cümle `message` alanında da durur.

## Kod haritası

### `identity-service/Element.Services.Identity.API/Program.cs`
Servisin başlangıç noktası: veritabanı, Identity kuralları, JWT doğrulama, hesap silme duyurusu için MassTransit (outbox + RabbitMQ), gateway'in anahtar kaydını işaretleyen `IGatewayKeyCache`, sağlık kontrolleri (PostgreSQL; RabbitMQ kontrolü en fazla `Degraded` bildirir) ve ara katmanları kurar, sonra migrasyonları uygulayıp sunucuyu başlatır.

| Fonksiyon | Ne yapar |
|---|---|
| (üst düzey kod) | Servisleri kaydeder, şifre/kilit kurallarını (en az 10 karakter, 5 hatada 15 dk kilit) ve JWT doğrulamasını ayarlar, `element_identity_db` migrasyonlarını `try` bloğu içinde uygular ve uygulamayı çalıştırır; veritabanı hiç açılmazsa `Fatal` loglayıp çıkış kodu `1` ile kapanır (yeniden başlatma politikası devreye girer). |
| `RejectTokenOfStaleOrEndedSessionAsync(context)` | Geçerli imzalı bir JWT'nin kullanıcısı silinmişse, jetondaki güvenlik damgası güncel değilse ya da `session_id` yoksa veya o oturum kapanmışsa (`SessionService.IsOpenAsync`) oturumu "Session expired" ile reddeder. JWT doğrulaması yalnız HS256 kabul eder ve 30 saniye saat payı bırakır. |

### `identity-service/Element.Services.Identity.API/AccountMailer.cs`
Hesap e-postalarını (şifre yenileme, adres doğrulama) SMTP ile gönderen sözleşme ve uygulaması.

| Fonksiyon | Ne yapar |
|---|---|
| `IAccountMailer.Enabled` | E-posta gönderimi yapılandırılmış mı, onu söyler. |
| `IAccountMailer.SendAsync(email, subject, message, ct)` | Tek bir düz metin e-posta gönderir. |
| `AccountMailer.Enabled` | `Mail:Host` ve `Mail:From` doluysa `true` döner. |
| `AccountMailer.SendAsync(email, subject, message, ct)` | `Mail:*` ayarlarıyla (varsayılan port 587, SSL açık) SMTP üzerinden e-posta gönderir; asenkron gönderimi bağlı bir iptal jetonuyla 10 sn'de keser (`SmtpClient.Timeout` yalnızca senkron gönderimde işler). Ayar yoksa hata fırlatır. |

### `identity-service/Element.Services.Identity.API/ClaimsPrincipalExtensions.cs`
Tüm denetleyicilerin oturumdaki kullanıcı kimliğini JWT'den aynı yolla okumasını sağlayan yardımcı.

| Fonksiyon | Ne yapar |
|---|---|
| `GetUserIdValue(user)` | Kullanıcı kimliğini önce `NameIdentifier`, yoksa `sub` talebinden metin olarak okur. |
| `GetUserId(user)` | Aynı kimliği `Guid` olarak döner; eksik veya bozuksa `null`. |
| `GetSessionId(user)` | JWT'deki `session_id` iddiasını `Guid` olarak döner; yoksa `null`. |

### `identity-service/Element.Services.Identity.API/SessionCookies.cs`
Oturum çerezlerini yazan ve silen tek yer; çerez adları ve yolları `shared-lib`'deki `WebSession` sabitlerinden gelir.

| Fonksiyon | Ne yapar |
|---|---|
| `SessionCookies(configuration)` | `PUBLIC_WEB_ORIGIN` https ise çerezleri `Secure` yapmaya karar verir. |
| `Write(response, tokens, now)` | Erişim çerezini (`/api/v1`, token ömrü kadar) ve yeni bir yenileme token'ı varsa yenileme çerezini (`/api/v1/auth/session`, oturumun bitişine kadar) `HttpOnly` ve `SameSite=Strict` olarak yazar. |
| `Clear(response)` | İki çerezi de kendi yollarıyla siler. |

### `identity-service/Element.Services.Identity.API/InternalApiKey.cs`
İç uçları koruyan ortak anahtar kontrolü; bu uçları yalnızca diğer servisler çağırabilir.

| Fonksiyon | Ne yapar |
|---|---|
| `IsAuthorized(request, configuration)` | `INTERNAL_API_KEY` ayarı doluysa ve istek başlığındaki değer onunla birebir aynıysa `true` döner; karşılaştırma sabit sürelidir (`CryptographicOperations.FixedTimeEquals`), boş ayar hiçbir isteği geçirmez. |

### `identity-service/Element.Services.Identity.API/ProblemResults.cs`
Hata yanıtlarını bütün servislerin kullandığı tek biçimde (`application/problem+json`) üreten yardımcı.

| Fonksiyon | Ne yapar |
|---|---|
| `ProblemWithMessage(controller, statusCode, message)` | Cümlesi `detail` alanında duran bir problem yanıtı kurar; aynı cümleyi, bu uçların eskiden döndürdüğü tek alan olan `message` içine de koyar, böylece eski istemciler çalışmaya devam eder. |

### `identity-service/Element.Services.Identity.API/Controllers/AccountSecurityController.cs`
Kullanıcının kendi hesabını yönettiği uçlar: profil, veri indirme, silme, şifre işlemleri ve e-posta doğrulama. İstek gövdeleri bu dosyadaki `DeleteRequest`, `EmailRequest`, `VerifyRequest`, `ResetRequest`, `ChangeRequest` kayıtlarıdır; uzunluk sınırları kayıt/giriş ile aynıdır (e-posta 254, şifre 1024, token 2048, onay 64 karakter).

| Fonksiyon | Ne yapar |
|---|---|
| `Export()` | Kullanıcının profilini, öğrenme kayıtlarını, maskeli anahtarlarını ve webhook adreslerini tek JSON'da döner. |
| `Delete(request)` | Onay cümlesi yanlışsa `400`; sonra şifreyi kilit sayacıyla kontrol eder (yanlışsa `400`, kilitliyse `429`), doğruysa `AccountErasureService.DeleteAsync` ile hesabı siler, silmeyi duyurur, hesabın API anahtarlarını ve oturumlarını gateway'in kaydında işaretler ve çerezleri siler; silme başarısızsa `409`. |
| `Capabilities()` | E-posta kurtarma, e-posta doğrulama ve captcha özelliklerinin açık olup olmadığını döner. |
| `Forgot(request)` | Hesap varsa ve 2 dakikalık gönderim hakkı alınabildiyse şifre yenileme bağlantısını gönderir; maili beklemez (SMTP gecikmesi veya hatası hesabın varlığını ele vermesin diye), hata yalnızca uyarı olarak loglanır. Hesabın var olup olmadığını belli etmez. |
| `Reset(request)` | Token ile yeni şifreyi koyar, hatalı giriş sayacını ve kilidi sıfırlar, `ApiKeyService.RevokeAllAsync` ile API anahtarlarını ve `SessionService.EndAllAsync` ile oturumları kapatır (tek işlem içinde); işlem onaylanınca anahtarları ve oturumları gateway'in kaydında işaretler. |
| `Change(request)` | Mevcut şifreyi işlem dışında kilit sayacıyla doğrular (yanlışsa `400`, kilitliyse `429`), sonra yeni şifreyi koyar, `ApiKeyService.RevokeAllAsync` ile API anahtarlarını ve `SessionService.EndAllAsync` ile oturumları kapatır (tek işlem içinde); işlem onaylanınca anahtarları ve oturumları gateway'in kaydında işaretler ve bu tarayıcının çerezlerini siler. |
| `Profile()` | Oturumdaki kullanıcının profilini döner. |
| `SendVerification(ct)` | Adres henüz doğrulanmamışsa ve 2 dakikalık gönderim hakkı alınabildiyse doğrulama bağlantısını e-postalar. |
| `Verify(request)` | Token geçerliyse e-posta adresini doğrulanmış yapar. |
| `PublicWebOrigin` | E-posta bağlantılarının işaret ettiği web adresini (`PUBLIC_WEB_ORIGIN`) sondaki `/` olmadan verir. |
| `FindCurrentUserAsync()` | JWT'deki kimlikle kullanıcıyı veritabanından bulur; yoksa `null`. |
| `ConfirmPasswordAsync(user, password, wrongPasswordMessage)` | Şifreyi girişle aynı 5 denemelik kilitle (`CheckPasswordSignInAsync`, `lockoutOnFailure: true`) kontrol eder; doğruysa `null`, kilitliyse `429`, yanlışsa verilen mesajla `400` döner. Geri alınan bir işlemin içinde çağrılmamalıdır, yoksa hata sayacı da geri alınır. |
| `TryClaimMailSlotAsync(user, purpose)` | `AspNetUserTokens` tablosunda `ElementMail.v1` satırına tek bir atomik upsert yapar; son gönderim 2 dakikadan eskiyse zamanı günceller ve `true`, değilse `false` döner (posta kutusu bombalamasına ve SMTP kotası israfına karşı). |
| `BuildEmailLink(pagePath, email, token)` | Token'ı sunucu loglarına düşmesin diye URL'nin `#` kısmına koyarak e-posta bağlantısını kurar. |
| `ToProfile(user)` | Profil cevabındaki alanları (e-posta, ad, soyad, doğrulama, kayıt tarihi) hazırlar. |

### `identity-service/Element.Services.Identity.API/Controllers/ApiInfoController.cs`
Servisin ana uç noktalarının tam adreslerini listeleyen keşif belgesi.

| Fonksiyon | Ne yapar |
|---|---|
| `Get()` | Kayıt, giriş, anahtar, webhook, swagger, sağlık ve bilgi adreslerini ad → URL sözlüğü olarak döner. |
| `GetPublicBaseUrl()` | Ters vekil arkasında `X-Forwarded-Proto` ve `X-Forwarded-Host` başlıklarını kullanarak dışarıdan görünen temel adresi bulur. |

### `identity-service/Element.Services.Identity.API/Controllers/ApiKeyController.cs`
Giriş yapmış kullanıcının API anahtarı üretme, listeleme ve iptal etme uçları. Veritabanına doğrudan dokunmaz; her iş `ApiKeyService` üzerinden yapılır.

| Fonksiyon | Ne yapar |
|---|---|
| `GenerateKey(request)` | JWT'deki kullanıcı kimliği ve güvenlik damgasıyla `ApiKeyService.IssueKeyAsync` çağırır; sonucu HTTP cevabına çevirir: oturum eskiyse `401`, 20 etkin anahtar sınırındaysa `409`, başarılıysa ham anahtar ve ayrıntılar. |
| `GetUserKeys()` | Kullanıcının bütün anahtarlarını maskeli hâlde, yeniden eskiye döner (`ApiKeyService.ListAsync`). |
| `RevokeKey(id)` | Kullanıcının kendi anahtarını iptal eder; bulunamazsa `404`. |

### `identity-service/Element.Services.Identity.API/Controllers/AuthController.cs`
Herkese açık kayıt ve giriş uçları ile web oturumunun yenileme ve çıkış uçları. Cevaplar önbelleğe alınmaz (`no-store`).

| Fonksiyon | Ne yapar |
|---|---|
| `Register(request, ct)` | Captcha'yı kontrol eder, hesabı oluşturur; Identity hatalarını `400` doğrulama problemi olarak döner: hata kodları (`DuplicateEmail`, `PasswordTooShort` gibi) gövdenin `errors` alanındadır. |
| `Login(request, ct)` | Captcha ve şifreyi (kilit sayacıyla) kontrol eder; başarılıysa `SessionService.StartAsync` ile oturum açar, çerezleri yazar ve JWT, e-posta, tam ad, kullanıcı kimliği, token ömrü ve oturumun bitişini döner. |
| `RefreshSession()` | Yenileme çerezini `SessionService.RenewAsync`'e verir; oturum sürüyorsa çerezleri yeniler ve `SessionResponse` döner, değilse çerezleri silip `401` problem döner. |
| `EndSession()` | Yenileme çerezindeki ve JWT'deki oturumu `SessionService.EndAsync` ile kapatır, çerezleri siler ve `204` döner. |

### `identity-service/Element.Services.Identity.API/Controllers/InternalKeysController.cs`
Gateway'in API anahtarını doğrulatmak için çağırdığı iç uç.

| Fonksiyon | Ne yapar |
|---|---|
| `ValidateKey(request)` | İç servis anahtarını kontrol eder, ham anahtarı doğrular ve sahibini, durumunu, hız sınırını döner. |

### `identity-service/Element.Services.Identity.API/Controllers/InternalWebhooksController.cs`
Notification servisinin bir olay için hangi webhook'lara gönderim yapacağını sorduğu iç uç.

| Fonksiyon | Ne yapar |
|---|---|
| `DefaultPageSize` / `MaxPageSize` | `limit` verilmediğinde sayfa boyu (100) ve istenebilecek en büyük sayfa (200). |
| `List(event, customerId, after, limit)` | Etkin abonelikleri olaya göre süzer; `order.updated` için yalnızca ilgili müşterinin kayıtlarını, müşteri yoksa boş liste döner. Kimliğe göre sıralar, `after` verilmişse o kimlikten sonrasını alır ve bir sayfa (`id`, adres, sır, olaylar) döner. |
| `PageSize(limit)` | İstenen `limit` için sayfa boyu: verilmemişse 100, verilmişse 1 ile 200 arasına çekilir. |

### `identity-service/Element.Services.Identity.API/Controllers/LearningController.cs`
Kullanıcının öğrenme ilerlemesini cihazlar arasında saklayan uçlar; yalnızca web uygulamasının kataloğundaki keşif ve dersleri kabul eder. Gövde biçimi bu dosyadaki `Progress(Discoveries, Lessons)` kaydıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `Get(ct)` | Kullanıcının kayıtlı ilerlemesini döner. |
| `Merge(progress, ct)` | Gelen keşiflerden yalnızca kayıtlı olmayanları ekler, gereken bütün keşifleri tamamlanmış yeni dersleri ekler ve birleşmiş ilerlemeyi döner (tek işlem içinde; web istemcisi her değişiklikte tüm kümeyi yeniden gönderir). |
| `CurrentUserId` | JWT'deki kullanıcı kimliğini `Guid` olarak verir. |
| `IsKnownProgress(progress)` | Listeler boş değil mi, katalogdan uzun değil mi ve her değer katalogda var mı, onu kontrol eder. |
| `LoadKnownDiscoverySlugs()` | `known-compounds.json` dosyasındaki bileşik kısa adlarını (slug) bir kümeye yükler. |
| `LoadLessonRequirements()` | `lessons.json` dosyasından her dersin gerektirdiği keşif listesini yükler. |
| `ReadBundledJson(fileName)` | Uygulamanın yanındaki `Data` klasöründen bir JSON dosyasını okur. |
| `InsertAchievementAsync(userId, achievementName, ct)` | Bir başarıyı `AspNetUserTokens` tablosuna ekler; zaten varsa hiçbir şey yapmaz. |
| `ReadProgressAsync(userId, ct)` | Kullanıcının başarı satırlarını okuyup keşif ve ders listelerine ayırır. |
| `NamesWithoutPrefix(names, prefix)` | Verilen ön ekle başlayan adları seçer, ön eki atar ve sıralar. |

### `identity-service/Element.Services.Identity.API/Controllers/WebhooksController.cs`
Giriş yapmış kullanıcının webhook ekleme, listeleme ve silme uçları.

| Fonksiyon | Ne yapar |
|---|---|
| `Create(request)` | Adresin `WebhookSubscription.IsAcceptableUrl` kuralına uyduğunu ve `WebhookSubscription.SupportedEventsIn` ile en az bir desteklenen olay kaldığını kontrol eder (değilse `400` ve açıklayıcı mesaj); işlem açıp hesap satırını kilitler, `WebhookSubscription.CanAddAnother` ile 10 etkin abonelik sınırını denetler (`409`) ve `WebhookSubscription.Create` ile oluşan kaydı ekler. |
| `List()` | Kullanıcının etkin aboneliklerini yeniden eskiye döner. |
| `Delete(id)` | Kullanıcının aboneliğini veritabanından kalıcı olarak siler; bulunamazsa `404`. |
| `ToDto(subscription)` | Kaydı sırrı içermeyen cevap biçimine çevirir ve olay metnini listeye böler. |

### `identity-service/Element.Services.Identity.API/Element.Services.Identity.API.csproj`
Web projesinin tanımı (MassTransit RabbitMQ taşıyıcısı dahil); ayrıca `web-app/src/data/known-compounds.json` ve `lessons.json` dosyalarını derleme çıktısının `Data` klasörüne kopyalar.

### `identity-service/Element.Services.Identity.API/Dockerfile`
Önce yalnızca proje dosyalarını kopyalayıp paketleri geri yükler, sonra `shared-lib`, `identity-service` ve öğrenme izin listesi JSON'larını (`web-app/src/data/known-compounds.json`, `lessons.json`) kopyalayıp .NET 10 SDK ile yayımlar; sonucu `curl` eklenmiş ASP.NET çalışma imajında `8080` portunda başlatır. Mevcut `identity_keys` birimi root'a ait olduğu için bilerek root ile çalışır.

### `identity-service/Element.Services.Identity.API/appsettings.json`
Yerel geliştirme için varsayılan veritabanı bağlantısı ve JWT yayıncı/hedef/süre ayarları; JWT sırrı ve iç anahtar burada yoktur, ortam değişkeniyle verilmelidir.

### `identity-service/Element.Services.Identity.API/appsettings.Development.json`
Development ortamında log seviyelerini ve geliştirme amaçlı `JwtSettings:Secret` ile `INTERNAL_API_KEY` değerlerini verir (üretimde bu değerler reddedilir).

### `identity-service/Element.Services.Identity.API/Properties/launchSettings.json`
`dotnet run` için yerel adresler (`http://localhost:5268`) ve Development ortamı.

### `identity-service/Element.Services.Identity.Core/DTOs/AuthDtos.cs`
İstek ve cevap kayıtları: `RegisterRequest`, `LoginRequest`, `AuthResponse` (token, e-posta, tam ad, kullanıcı kimliği, `ExpiresInSeconds`, `SessionExpiresAt`), `SessionResponse` (yenilemenin cevabı: kullanıcı kimliği, token ömrü, oturumun bitişi), `GenerateKeyRequest`, `ApiKeyResponseDto`, `ValidateKeyRequest`, `CreateWebhookRequest`, `WebhookResponseDto`. `CreateWebhookRequest` alanları tablo sütunlarıyla aynı sınırları taşır (adres 2048, en fazla 10 olay, sır 256 karakter); fazlası Postgres'ten `500` yerine `400` döner.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiKeyResponseDto.FromEntity(apiKey)` | Veritabanındaki anahtar kaydını, özet içermeyen herkese açık cevap biçimine çevirir. |

### `identity-service/Element.Services.Identity.Core/Entities/ApiKey.cs`
Bir API anahtarı kaydı ve kuralları: sahibi, SHA-256 özeti, maskeli görünümü, açıklaması, durumu ve saniyelik istek sınırı (1-10). Alanların yazıcısı gizlidir; anahtar yalnızca `Issue` ile doğar ve yalnızca `Revoke` ile kapanır, tekrar açılamaz. Sınırlar sabit olarak buradadır: `MaxActivePerAccount` (20), `MaxRevokedKept` (20), `MinRateLimitTps`/`MaxRateLimitTps` (1/10).

| Fonksiyon | Ne yapar |
|---|---|
| `CanIssueAnother(activeKeyCount)` | Hesapta 20'den az etkin anahtar varsa `true` döner. |
| `Issue(userId, description, rateLimitTps, createdAt)` | `ele_live_` + 32 rastgele küçük harfli onaltılık karakterli ham anahtar üretir; hız sınırını 1-10 arasına sıkıştırır; özetini ve `ele_live_abcd...1234` biçimindeki maskesini taşıyan etkin kaydı ve ham anahtarı (yalnızca bir kez gösterilir) döner. |
| `Hash(rawKey)` | Ham anahtarın küçük harfli SHA-256 onaltılık özetini hesaplar; veritabanında aranan ve saklanan tek biçim budur. |
| `Revoke()` | Anahtarı kalıcı olarak pasif yapar; iki kez çağrılması zararsızdır. |

### `identity-service/Element.Services.Identity.Core/Entities/UserSession.cs`
Bir web oturumu ve yenileme token'ının kuralları. Satır oturum açık olduğu sürece vardır; kapanan oturum silinir. Ham token hiç saklanmaz, yalnız şu anki ve bir önceki token'ın SHA-256 özeti durur. Sabitler: `RawTokenPrefix` (`ele_rt_`), `RawTokenLength` (50), `MaxOpenPerAccount` (20), `ReplacedTokenGrace` (10 sn). `RefreshTokenStanding` sayımı gelen token'ın durumunu söyler: `Current`, `JustReplaced`, `Reused`.

| Fonksiyon | Ne yapar |
|---|---|
| `Start(userId, now, idleLifetime, longestLifetime)` | `ele_rt_` + 43 rastgele base64url karakterli ham token üretir ve oturumu döner; bitişi boşta kalma süresiyle en uzun ömürden erken olanıdır. |
| `Hash(rawToken)` | Ham token'ın küçük harfli SHA-256 onaltılık özetini hesaplar. |
| `LooksLikeRawToken(value)` | Değer önek ve uzunluk olarak bir yenileme token'ına benziyorsa `true`; benzemeyeni veritabanına sormadan elemek için. |
| `IsOpen(now)` | Bitiş zamanı geçmediyse `true` döner. |
| `StandingOf(tokenHash, now)` | Şu anki token `Current`; bir önceki token son yenilemeden 10 saniye içinde `JustReplaced`, sonra `Reused` döner (sabit süreli karşılaştırma). |
| `Renew(now, idleLifetime)` | Yeni ham token üretir, eskisinin özetini `PreviousTokenHash`'e taşır ve bitişi ileri alır (en uzun ömrü aşmadan). |

### `identity-service/Element.Services.Identity.Core/Entities/AccountErasure.cs`
Silinmiş bir hesabın duyuru kaydı: hesabın kimliği, silinme zamanı ve ikinci duyurunun ne zaman kuyruğa yazıldığı. Kişiye ait başka hiçbir şey taşımaz. `KeptFor` (30 gün) bitmiş kaydın ne kadar tutulacağını söyler.

| Fonksiyon | Ne yapar |
|---|---|
| `For(userId, deletedAt)` | Kaydı oluşturur; zamanı mikrosaniyeye keser, çünkü PostgreSQL mikrosaniye saklar ve iki duyuru da bu satırdan aynı değeri taşımalıdır. |
| `IsFollowUpDue(now, after)` | İkinci duyuru henüz yazılmadıysa ve silmenin üzerinden `after` kadar süre geçtiyse `true` döner. |
| `MarkFollowUpSent(now)` | İkinci duyurunun kuyruğa yazıldığı zamanı kaydeder; kayıt bundan sonra bir daha duyurulmaz. |

### `identity-service/Element.Services.Identity.Core/Entities/ApplicationUser.cs`
Standart Identity kullanıcısına ad, soyad ve oluşturulma zamanı ekleyen hesap kaydı.

### `identity-service/Element.Services.Identity.Core/Entities/WebhookSubscription.cs`
Bir webhook aboneliği ve kuralları: sahibi, HTTPS adresi, imza sırrı, virgülle ayrılmış olay adları ve etkin olup olmadığı. Silme satırı kalıcı olarak kaldırır. Alanların yazıcısı gizlidir; kayıt yalnızca `Create` ile doğar, bu yüzden saklanan her abonelikte geçerli adres, sır ve en az bir desteklenen olay vardır. Hesap başına sınır `MaxActivePerUser` (10) sabitidir.

| Fonksiyon | Ne yapar |
|---|---|
| `CanAddAnother(activeCount)` | Hesapta 10'dan az etkin abonelik varsa `true` döner. |
| `SupportedEventsIn(requested)` | İstenen olay adlarını kırpar, küçük harfe çevirir, tekrarları atar ve yalnızca desteklenenleri (`price.updated`, `order.updated`) döner; liste yoksa boş dizi. |
| `Create(userId, url, secret, events, createdAt)` | Adresi kırpar; adres kabul edilmezse, sır boşsa veya desteklenen olay kalmazsa `ArgumentException` fırlatır; aksi hâlde etkin aboneliği oluşturur. |
| `IsAcceptableUrl(url)` | Adres mutlak `https`, kullanıcı bilgisi içermeyen, en az bir nokta içeren DNS adlı (IP değil, `localhost`/`.localhost` değil) bir hostsa `true` döner. Bariz iç hedefleri baştan reddeder; çözülen IP'leri bağlantı anında notification servisi ayrıca denetler. |

### `identity-service/Element.Services.Identity.Core/Element.Services.Identity.Core.csproj`
Varlık ve DTO'ları içeren, yalnızca `Microsoft.Extensions.Identity.Stores` paketine bağlı çekirdek proje.

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/IdentityAppDbContext.cs`
Identity tablolarına ek olarak `ApiKeys`, `WebhookSubscriptions`, `AccountErasures`, `UserSessions` ve MassTransit inbox/outbox tablolarını tanımlayan EF Core bağlamı.

| Fonksiyon | Ne yapar |
|---|---|
| `IdentityAppDbContext(options)` | Program.cs'te ayarlanan PostgreSQL seçenekleriyle bağlamı oluşturur. |
| `OnModelCreating(builder)` | Özel tablolara alan uzunluklarını, benzersiz anahtar özeti indeksini, kullanıcı indeksini ve kullanıcıyla birlikte silinme kuralını ekler; `AccountErasures` için birincil anahtarı (`UserId`) ve ikinci duyurusu bekleyen satırların kısmi indeksini tanımlar; MassTransit `InboxState`, `OutboxMessage` ve `OutboxState` tablolarını modele ekler; `UserSessions` için benzersiz `TokenHash`, `PreviousTokenHash` ve `UserId` indekslerini ve kullanıcıyla birlikte silinme kuralını tanımlar. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/Migrations/`
EF Core'un ürettiği şema geçmişi (`InitialCreate`, `AddWebhookSubscriptions`, `AddAccountErasureAndOutbox`, `AddUserSessions`) ve model anlık görüntüsü. Son iki migrasyon yalnız tablo ekler (`AccountErasures`, `InboxState`, `OutboxMessage`, `OutboxState`; sonra `UserSessions`), var olan satırlara dokunmaz. Dosyalar elle düzenlenmez, servis açılışta otomatik uygular.

### `identity-service/Element.Services.Identity.Infrastructure/Services/AccountErasureService.cs`
Hesap silmenin diğer servislere duyurulması: silme ile ilk duyuru tek yazımdır, ikinci duyuru sonradan kuyruğa yazılır.

| Fonksiyon | Ne yapar |
|---|---|
| `AccountErasureService(context, users, publish, clock, gatewayKeys)` | Kimlik veritabanı bağlamını, kullanıcı yöneticisini, outbox'a yazan yayın ucunu, saati ve gateway'in anahtar kaydını alır. |
| `DeleteAsync(user)` | Önce hesabın etkin anahtar özetlerini ve açık oturumlarını okur (hesapla birlikte satırlar da gider). `AccountErasures` satırını ve `UserDeletedEvent`'i bağlama ekler, sonra hesabı siler; üçü aynı `SaveChanges` ile yazılır. Silme başarısızsa bekleyen değişiklikleri temizler ki duyuru sonraki bir kayıtla gitmesin. Silme başarılıysa okuduğu anahtarları ve oturumları gateway'in kaydında işaretler. Identity sonucunu döner. |
| `SendDueFollowUpsAsync(after, ct)` | Silinmesinin üzerinden `after` geçmiş ve ikinci duyurusu yazılmamış en eski 50 kaydı bulur, her biri için olayı yeniden yayınlar ve kaydı işaretler (tek yazım); ikinci duyurusu 30 günden eski kayıtları siler. Kuyruğa yazılan duyuru sayısını döner. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/AccountErasureFollowUp.cs`
İkinci duyuruyu zamanı gelince yazan arka plan işi ve ayarları (`AccountErasureOptions`: `FollowUpAfter` 30 dk, `CheckEvery` 1 dk; bölüm `AccountErasure`).

| Fonksiyon | Ne yapar |
|---|---|
| `AccountErasureFollowUp(scopes, options, logger)` | Kapsam fabrikasını (servis kapsamlıdır), ayarları ve logger'ı alır. |
| `ExecuteAsync(stoppingToken)` | Servis durana kadar `CheckEvery` aralığıyla `RunOnceAsync`'i çalıştırır. |
| `RunOnceAsync(stoppingToken)` | Yeni bir kapsamda `SendDueFollowUpsAsync`'i çağırır ve yazılan duyuru sayısını loglar; hata olursa uyarı loglar ve bir sonraki turda yeniden dener. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/ApiKeyService.cs`
API anahtarı kullanım senaryoları (üret, listele, iptal et, hepsini iptal et, doğrula). `ApiKeys` tablosuna yazan tek sınıftır (hesap silinince satırlar ayrıca kendiliğinden silinir); kuralların kendisi `ApiKey` varlığındadır. Ham anahtarı asla saklamaz. Aynı dosyadaki `IssueKeyOutcome` sayımı üretme sonucunu söyler: `Issued`, `StaleSession` (hesap yok veya şifre JWT'den sonra değişmiş), `LimitReached`.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiKeyService(context, gatewayKeys)` | Veritabanı bağlamını ve gateway'in anahtar kaydını alır. |
| `IssueKeyAsync(userId, sessionSecurityStamp, description, rateLimitTps)` | Tek bir işlem içinde hesap satırını `FOR UPDATE` ile kilitler, güvenlik damgasını yeniden karşılaştırır, etkin anahtarları sayıp `ApiKey.CanIssueAnother` kuralını uygular, iptal edilmiş anahtarlardan en yeni 20'si dışındakileri siler, `ApiKey.Issue` ile yeni anahtarı ekler ve işlemi onaylar. Başarısız durumda işlem geri alınır ve ham anahtar dönmez. |
| `ListAsync(userId)` | Kullanıcının bütün anahtarlarını maskeli cevap biçiminde, yeniden eskiye döner. |
| `RevokeKeyAsync(userId, keyId)` | Kullanıcıya ait anahtarı `ApiKey.Revoke` ile pasif yapar, kaydettikten sonra gateway'in kaydında işaretler; anahtar yoksa `false` döner ve hiçbir şey işaretlenmez. |
| `RevokeAllAsync(userId)` | Kullanıcının etkin tüm anahtarlarını tek SQL güncellemesiyle pasif yapar; çağıranın açık işlemine katılır, böylece şifre değişikliğiyle birlikte onaylanır veya geri alınır. |
| `MarkRevokedKeysAsync(userId)` | Kullanıcının pasif bütün anahtarlarını gateway'in kaydında işaretler. Şifre değişikliği işlemi onaylandıktan sonra çağrılır; anahtarları o anda veritabanından okuduğu için işlemin kapattığı her anahtarı kapsar, daha önce iptal edilmiş bir anahtarı yeniden işaretlemek zararsızdır. |
| `ValidateKeyAsync(rawKey)` | Ham anahtarın `ApiKey.Hash` özetiyle etkin kaydı her seferinde veritabanından arar; boşsa veya yoksa `null`. Gateway bunu yalnız son 30 saniyede doğrulamadığı anahtar için çağırır. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/GatewayKeyCache.cs`
Gateway'in Redis'te tuttuğu anahtar kaydına "bu anahtar artık geçersiz" işaretini yazan sözleşme (`IGatewayKeyCache`) ve Redis uygulaması (`RedisGatewayKeyCache`).

| Fonksiyon | Ne yapar |
|---|---|
| `IGatewayKeyCache.MarkRevokedAsync(keyHashes)` | Verilen özetlerin anahtarlarını iptal edilmiş olarak işaretler. Değişiklik veritabanında onaylandıktan sonra çağrılmalıdır: hâlâ geçerli bir anahtarın işareti sahibini 5 dakika dışarıda bırakır. Asla hata fırlatmaz. |
| `RedisGatewayKeyCache(configuration, logger)` | `RedisConnection` ayarını okur; bağlantıyı ilk iptalde açar. Redis yokken servis açılır, Redis'e bağlanma ve yazma en çok 2 saniye bekler, bağlantı kopukken yazma hemen başarısız olur (`BacklogPolicy.FailFast`). |
| `MarkRevokedAsync(keyHashes)` | Her özet için `apikey:<özet>` anahtarına `revoked` değerini 5 dakikalığına yazar (gateway'in kaydının üzerine). Liste boşsa bağlantı bile açmaz. Yazamazsa anahtar sayısıyla bir uyarı loglar (özetler loglanmaz) ve döner. |
| `IGatewayKeyCache.MarkSessionsEndedAsync(sessionIds)` | Kapanan web oturumlarını gateway için işaretler; asla hata fırlatmaz. |
| `MarkSessionsEndedAsync(sessionIds)` | Her oturum için `session:<kimlik>` anahtarına `ended` değerini erişim token'ının ömrü artı bir buçuk dakika boyunca yazar. Yazamazsa oturum sayısıyla ve gateway'in o token'ları kaç dakika daha kabul edebileceğiyle bir uyarı loglar. |
| `DisposeAsync()` | Açıldıysa Redis bağlantısını kapatır. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/SessionService.cs`
Web oturumunun kullanım senaryoları: aç, yenile, kapat, hepsini kapat, açık mı. `UserSessions` tablosuna yazan tek sınıftır. Ayarlar `WebSessionOptions` (`Session:IdleDays` 14, `Session:LongestDays` 90); sonuç `SessionTokens` kaydıdır (kullanıcı, oturum, erişim token'ı ve ömrü, varsa yeni yenileme token'ı, oturumun bitişi).

| Fonksiyon | Ne yapar |
|---|---|
| `SessionService(context, tokens, gateway, clock, options, logger)` | Veritabanı bağlamını, `TokenService`'i, gateway kaydını, saati, ayarları ve logger'ı alır. |
| `StartAsync(user)` | Hesabın süresi geçmiş oturumlarını siler, 20 sınırını aşacaksa en uzun süredir yenilenmemiş oturumları kapatıp gateway'e işaretler, yeni oturumu ekler ve token'larını döner. |
| `RenewAsync(rawRefreshToken)` | Token'ın özetiyle oturum satırını bir işlem içinde `FOR UPDATE` ile kilitleyerek bulur. `Current` ise token'ı değiştirip yeni çifti, `JustReplaced` ise yalnız yeni erişim token'ını döner; `Reused` ise oturumu siler, gateway'e işaretler ve uyarı loglar. Bilinmeyen, biçimsiz ya da süresi geçmiş token'da `null` döner. |
| `EndAsync(rawRefreshToken, sessionId)` | Yenileme token'ının ve (varsa) JWT'deki oturum kimliğinin oturumlarını siler ve gateway'e işaretler; hiçbiri yoksa bir şey yapmaz. |
| `EndAllAsync(userId)` | Hesabın bütün oturumlarını tek SQL ile siler ve kimliklerini döner; çağıranın işlemine katılır. İşaretleme işlem onaylandıktan sonra `MarkEndedAsync` ile yapılır. |
| `MarkEndedAsync(sessionIds)` | Verilen oturumları gateway için işaretler. |
| `IsOpenAsync(sessionId, userId)` | Bu kullanıcının bu oturumu hâlâ açık mı, onu söyler; JWT doğrulamasında her istekte çağrılır. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/CaptchaVerifier.cs`
Kayıt ve girişte gönderilen captcha jetonunu Cloudflare Turnstile ile doğrulayan sözleşme ve uygulaması.

| Fonksiyon | Ne yapar |
|---|---|
| `ICaptchaVerifier.Enabled` | Captcha kontrolü açık mı, onu söyler. |
| `ICaptchaVerifier.VerifyAsync(token, ct)` | Jeton kabul edilirse `true` döner. |
| `TurnstileCaptchaVerifier.Enabled` | `CAPTCHA_SECRET_KEY` doluysa `true` döner. |
| `TurnstileCaptchaVerifier.VerifyAsync(token, ct)` | Kontrol kapalıysa hep `true`; açıksa boş jetonu reddeder, Cloudflare'e sorar ve yalnızca `success: true` cevabını kabul eder. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/TokenService.cs`
Oturumun erişim token'ını (imzalı JWT) üreten servis; güvenlik damgası talep adını da tanımlar. Varsayılan ömür `DefaultExpiryMinutes` (15).

| Fonksiyon | Ne yapar |
|---|---|
| `TokenService(configuration)` | JWT ayarlarını okuyacağı yapılandırmayı alır. |
| `AccessTokenLifetime` | `JwtSettings:ExpiryMinutes` ayarından okunan token ömrü. |
| `ReadAccessTokenLifetime(configuration)` | Ayarı kültürden bağımsız okur; yoksa ya da geçersizse 15 dakika döner. Gateway işaretinin süresi de buna göre hesaplanır. |
| `GenerateJwtToken(user, sessionId)` | Kullanıcı kimliği, e-posta, ad, soyad, güvenlik damgası ve `session_id` ile HMAC-SHA256 imzalı, `AccessTokenLifetime` kadar geçerli bir JWT üretir. |

### `identity-service/Element.Services.Identity.Infrastructure/Element.Services.Identity.Infrastructure.csproj`
ASP.NET Identity EF Core, Npgsql, JWT, MassTransit (EF Core outbox) ve StackExchange.Redis paketlerini ve `shared-lib` referansını içeren altyapı projesi.

Veri dosyaları: öğrenme izin listesi olarak `web-app/src/data/known-compounds.json` ve `web-app/src/data/lessons.json` kullanılır (derlemede kopyalanır); identity içinde başka büyük veri dosyası yoktur.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | `appsettings.json`'daki yerel PostgreSQL (`element_identity_db`) | Veritabanı bağlantısı; sağlık kontrolünde de kullanılır. |
| `JwtSettings__Secret` | yok (yalnızca Development'ta `appsettings.Development.json`'daki geliştirme değeri); hiç yoksa servis açılmaz | JWT imzalama ve doğrulama anahtarı. Gateway de aynı değerle doğrular; ikisine aynı `JWT_SECRET` verilmelidir. |
| `JwtSettings__Issuer` | `ElementGateway` | JWT yayıncısı. |
| `JwtSettings__Audience` | `ElementMicroservices` | JWT hedef kitlesi. |
| `JwtSettings__ExpiryMinutes` | `15` | Erişim token'ının ve çerezinin ömrü (dakika). |
| `Session__IdleDays` | `14` | Yenilenmeyen web oturumunun kapanacağı gün sayısı. |
| `Session__LongestDays` | `90` | Bir web oturumunun girişten sonra en çok kaç gün sürebileceği. |
| `INTERNAL_API_KEY` | boş (yalnızca Development'ta `appsettings.Development.json`'daki geliştirme değeri) | İç uçlara (`/api/v1/internal/...`) erişim için beklenen ortak anahtar; boşsa iç uçlar herkesi reddeder. |
| `PUBLIC_WEB_ORIGIN` | `http://localhost:5173` (Docker'da `http://localhost:3000`) | Şifre yenileme ve doğrulama e-postalarındaki bağlantıların web adresi; https ise oturum çerezleri `Secure` olur. |
| `DataProtection__KeyPath` | boş (Docker'da `/app/keys`) | Doluysa e-posta token'larını imzalayan anahtarlar bu klasörde kalıcı tutulur. |
| `Mail__Host` | boş | SMTP sunucusu; boşsa e-posta özellikleri kapalıdır. |
| `Mail__Port` | `587` | SMTP portu. |
| `Mail__From` | boş | Gönderen adresi; boşsa e-posta özellikleri kapalıdır. |
| `Mail__Username` | boş | SMTP kullanıcı adı. |
| `Mail__Password` | boş | SMTP şifresi. |
| `Mail__EnableSsl` | `true` | SMTP bağlantısında SSL kullanılsın mı. |
| `CAPTCHA_SECRET_KEY` | boş | Cloudflare Turnstile gizli anahtarı; boşsa captcha kontrolü kapalıdır. |
| `RabbitMQ__Host` | `localhost` (Docker'da `rabbitmq`) | Hesap silme duyurusunun gönderildiği RabbitMQ sunucusu. Ulaşılamazsa servis yine çalışır; duyurular outbox'ta bekler. |
| `RabbitMQ__Port` | `5672` | RabbitMQ portu. |
| `RabbitMQ__Username` | `guest` | RabbitMQ kullanıcı adı. |
| `RabbitMQ__Password` | `<yerel-varsayılan>` | RabbitMQ parolası. |
| `RedisConnection` | `localhost:6379` (Docker'da `redis:6379`) | Gateway'in kullandığı Redis. İptal edilen API anahtarının ve kapanan oturumun işareti buraya yazılır. Ulaşılamazsa servis yine çalışır ve iptal başarılı olur; anahtar gateway'de en çok 30 saniye daha kabul edilir. |
| `AccountErasure__FollowUpAfter` | `00:30:00` | Silmeden ne kadar sonra ikinci duyurunun yapılacağı. En uzun saga süresinden (7 dk) ve sipariş servisinin beklediği 10 dakikadan uzun olmalıdır. |
| `AccountErasure__CheckEvery` | `00:01:00` | İkinci duyurusu gelen silmelere ne sıklıkla bakılacağı. |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Development` Swagger'ı açar; `Production` geliştirme sırlarıyla açılışı reddeden kontrolü çalıştırır. |

## Testler

Birim testleri (`deploy/tests/Element.Services.UnitTests/Identity/`):

- `ApiKeyTests.cs`: veritabanı olmadan `ApiKey` kuralları; anahtar biçimi (`ele_live_` + 32 küçük harfli onaltılık karakter), maskeleme, özetin ham anahtarı içermemesi, iki anahtarın aynı çıkmaması, hız sınırının 1-10 arasına sıkıştırılması, özetin deterministik olması, iptalin kalıcı ve tekrarlanabilir olması, 20 etkin anahtar sınırı. Bu kurallar önce test yazılarak eklendi.
- `WebhookSubscriptionTests.cs`: veritabanı olmadan `WebhookSubscription` kuralları; olay adlarının normalleştirilmesi ve bilinmeyenlerin atılması, 10 abonelik sınırı, `Create` ile adresin kırpılması ve olayların saklanması, geçersiz adres, boş sır veya desteklenmeyen olayla oluşturmanın reddi.
- `ApiKeyServiceTests.cs`: bellek içi EF Core veritabanıyla doğrulama (etkin anahtar bulunur; boş, bilinmeyen ve iptal edilmiş anahtar bulunmaz), başkasının anahtarının iptal edilememesi, sahibinin iptal edebilmesi, listenin yalnızca kullanıcının anahtarlarını yeniden eskiye dönmesi; iptalin anahtarı gateway'in kaydında (gateway'in baktığı özetle) işaretlemesi, başkasının anahtarı için hiçbir şey işaretlenmemesi ve `MarkRevokedKeysAsync`'in kullanıcının yalnız pasif anahtarlarını işaretlemesi. `IssueKeyAsync` satır kilidi (`FOR UPDATE`) kullandığı için bellek içinde değil, aşağıdaki entegrasyon testlerinde gerçek PostgreSQL ile sınanır.
- `RedisGatewayKeyCacheTests.cs`: Redis'e ulaşılamazken (kimsenin dinlemediği port) işaretlemenin hata vermeden ve beklemeden dönmesi, her seferinde anahtar sayısını söyleyen ama özeti içermeyen bir uyarı loglaması; boş listede bağlantı açılmaması.
- `CaptchaVerifierTests.cs`: kapalıyken jetonsuz geçiş, açıkken boş jetonun reddi, Cloudflare'in başarılı ve başarısız cevapları (sahte HTTP işleyicisiyle).
- `AccountErasureTests.cs`: veritabanı olmadan `AccountErasure` kuralları; ikinci duyurunun süre dolunca bir kez vadesinin gelmesi ve silinme zamanının mikrosaniyeye kesilmesi.
- `TokenServiceTests.cs`: JWT'nin yayıncı, hedef kitle, `sub`, `email`, `firstName`, `security_stamp` ve `session_id` taleplerini taşıması; ömrün varsayılan 15 dakika olması ve ayardan kültürden bağımsız okunması.
- `UserSessionTests.cs`: veritabanı olmadan `UserSession` kuralları; ham token'ın biçimi ve yalnız özetinin saklanması, biçime uymayan değerlerin reddi, boşta kalma süresi, yenilemenin token'ı değiştirip bitişi ileri alması ama en uzun ömrü aşmaması, şu anki token'ın `Current`, bir önceki token'ın 10 saniye `JustReplaced` sonra `Reused`, iki yenileme önceki token'ın hemen `Reused` sayılması.
- `RedisGatewayKeyCacheTests.cs` oturum işaretlerini de kapsar; `deploy/tests/Element.Services.UnitTests/Shared/WebSessionTests.cs` çerez adlarını ve yollarını, işaret anahtarını ve işaretin her erişim token'ından uzun yaşadığını sabitler.
- `WebhookUrlTests.cs`: `WebhookSubscription.IsAcceptableUrl` için herkese açık HTTPS DNS adlarının (port, sorgu ve IDN dahil) kabulü; boş, göreli, `http`/`ftp`, `kullanıcı:şifre`, `localhost` türevleri, Docker servis adı, IPv4 (ondalık ve onaltılık yazımlar dahil), özel ağ, bulut meta veri adresi ve IPv6 hedeflerinin reddi.

Entegrasyon testleri (Docker gerekir; gerçek PostgreSQL, RabbitMQ ve Redis konteynerleri açılır. Redis'i yalnız gateway testi kullanır; diğer testlerde kimlik servisi Redis'e ulaşamaz ve iptaller yine başarılıdır):

- `deploy/tests/Element.Services.IntegrationTests/IdentityServiceIntegrationTests.cs`: kayıt → giriş → anahtar üretme → iç uçla doğrulama ve webhook ekleme/listeleme/silme akışı; ikinci silmede `404`, iç adrese webhook'ta `400`, eşzamanlı 11 kayıtta 10 başarı ve bir `409`, yanlış iç anahtarla `401`, iç listenin 10 kayıt dönmesi. İkinci test (`InternalWebhookList_PagesThroughEveryCustomersSubscriptions_EachOnce`) iki müşterinin `price.updated` kayıtlarını `limit=3` ile sayfa sayfa gezer: her kayıt tam bir kez gelir, yalnız `order.updated` isteyen kayıt gelmez, `limit=0` bir satır döner ve çok büyük `limit` 200'de kesilir. Aynı adresle ikinci kaydın `errors` alanlı doğrulama problemi, `409` ve `401` yanıtlarının da `application/problem+json` olduğu denetlenir.
- `deploy/tests/Element.Services.IntegrationTests/LearningIntegrationTests.cs`: iki cihazdan eşzamanlı ilerleme birleştirme ve başka hesabın görememesi, 5. hatalı girişte kilit ve `429`, silme ve şifre değiştirmenin giriş kilidini paylaşması, şifre değişince oturum ve anahtarların kapanması, e-posta bağlantılarının tek kullanımlık olması ve 2 dakika içinde ikinci yenileme mailinin gitmemesi, veri indirmenin sır içermemesi ve hesap silme, eşzamanlı anahtar üretiminde 20 sınırı, iptal edilmiş anahtar geçmişinin 20 kayıtla sınırlanması. Katalogda olmayan keşif ve yanlış mevcut şifre için dönen `400` yanıtlarının problem+json olduğu ve cümlenin `message` alanında da durduğu denetlenir.

- `deploy/tests/Element.Services.IntegrationTests/IdentityAccountErasureIntegrationTests.cs`: hesap silinince `UserDeletedEvent`'in broker'a ulaştığı, bekleme süresi (testte 4 sn) dolunca aynı kimlik ve aynı silinme zamanıyla ama yeni mesaj kimliğiyle bir kez daha geldiği, başka hesap için hiçbir şey duyurulmadığı; gerçek sipariş (Node) ve kargo servisleri aynı broker'a bağlıyken hesap silinince o müşterinin sipariş ve kargo satırlarının silindiği, başka müşterininkilerin kaldığı; yanlış şifreyle reddedilen silmenin hesabı bıraktığı ve hiçbir şey duyurmadığı; RabbitMQ'ya ulaşılamazken `/health`'in `200` döndüğü, kayıt, giriş ve silmenin çalıştığı ve duyurunun broker'a ulaşan bir servis açılınca gönderildiği.

- `deploy/tests/Element.Services.IntegrationTests/WebSessionIntegrationTests.cs`: gerçek PostgreSQL ve Redis ile (saat ileri alınabilir); girişin iki `HttpOnly`, `SameSite=Strict` çerez kurduğu ve yenileme çerezinin yalnız oturum uçlarına gittiği, https kökende `Secure` olduğu; yenilemenin iki token'ı da değiştirdiği, eski token'ın 10 saniye içinde yalnız erişim çerezi aldığı, sonra gelirse oturumu herkes için kapattığı, aynı token'la iki eşzamanlı yenilemenin ikisinin de başarılı olduğu; bilinmeyen token'da `401` ve çerez silme; 14 ve 90 günlük sınırlar; çıkışın tekrarlanabilir olduğu ve yalnız Bearer ile de çalıştığı; yeni şifrenin yalnız o hesabın bütün oturumlarını kapattığı; 21. girişin en eski oturumu kapattığı. Gateway önünde: erişim çereziyle korumalı ve hesap rotalarının anahtarsız açıldığı; çıkış, yeni şifre ve hesap silmenin korumalı rotaları bir sonraki istekte kapattığı; başka siteden gelen değişiklik isteğinin `403` alıp hiçbir şeyi değiştirmediği; tarayıcısız bir betiğin gövdedeki token'la çalışabildiği.
- `deploy/tests/Element.Services.IntegrationTests/GatewayApiKeyIntegrationTests.cs`: gerçek gateway ve Redis ile; tek anahtar iptalinden, şifre değişikliğinden ve hesap silmeden sonra gateway'in hatırladığı anahtarın ilk istekte `401` aldığı, başka hesabın ve aynı hesabın iptal edilmemiş anahtarının çalışmaya devam ettiği.

Komutlar (depo kökünden):

```powershell
# Birim testleri (kimlik testleri dahil tümü)
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "Category!=Integration"

# Yalnızca kimlik birim testleri
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Element.Services.UnitTests.Identity"

# Kimlik entegrasyon testleri (Docker açık olmalı)
dotnet test deploy/tests/Element.Services.IntegrationTests --filter "FullyQualifiedName~IdentityServiceIntegrationTests|FullyQualifiedName~LearningIntegrationTests|FullyQualifiedName~IdentityAccountErasureIntegrationTests|FullyQualifiedName~WebSessionIntegrationTests"
```
