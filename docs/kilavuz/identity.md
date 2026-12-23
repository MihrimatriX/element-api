# Kimlik servisi (identity-service)

> Kullanıcı hesaplarını, web oturumlarını (httpOnly çerezlerdeki erişim ve yenileme token'ları), API anahtarlarını, webhook kayıtlarını ve öğrenme ilerlemesini tutan servis.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10, ASP.NET Core, ASP.NET Identity, EF Core (Npgsql), JWT, MassTransit + RabbitMQ, StackExchange.Redis |
| Port | `5001` (Docker host) → konteyner içinde `8080`; `dotnet run` ile `5268` |
| Klasör | `identity-service/` |
| Veri | PostgreSQL `element_identity_db` (Identity tabloları + `ApiKeys` + `UserSessions` + `EndedSessions` + `WebhookSubscriptions` + `AccountErasures`; öğrenme ilerlemesi ve e-posta gönderim zamanları `AspNetUserTokens` içinde; MassTransit `InboxState` / `OutboxMessage` / `OutboxState` tabloları) · Data Protection anahtar klasörü · gateway'in Redis'ine yalnız yazar: iptal edilen API anahtarının ve kapanan oturumun işareti |
| Mesajlaşma | yayınlar: UserDeletedEvent · dinlemez |

## Ne işe yarar?

Kullanıcının kim olduğunu bilen tek servis budur. Kayıt, giriş, profil, şifre değiştirme ve sıfırlama, e-posta doğrulama, veri indirme ve hesap silme burada yapılır. Giriş başarılı olunca servis bir web oturumu açar (ADR 0009): `UserSessions` tablosuna bir satır yazar ve yanıta iki httpOnly çerez koyar. `element_session` 15 dakikalık imzalı erişim token'ıdır (JWT, `session_id` iddiasıyla) ve `/api/v1` altındaki her isteğe gider; `element_refresh` opak yenileme token'ıdır, yalnız `/api/v1/auth/session` altına gider ve veritabanında yalnızca SHA-256 özeti durur. Hiçbir betik bu çerezleri okuyamaz; web uygulaması tarayıcı deposunda kimlik bilgisi tutmaz. Erişim token'ı dolmadan web uygulaması `POST /api/v1/auth/session/refresh` ile yeni bir çift alır; her yenilemede yenileme token'ı değişir. Oturum 14 gün kullanılmazsa, her durumda da girişten 90 gün sonra biter; bir hesabın en çok 20 açık oturumu olur, 21. giriş en uzun süredir yenilenmemiş olanı kapatır. Girişin gövdesi betikler için aynı erişim token'ını `token` alanında da döner.

Çalınan yenileme token'ı fark edilir. Yerine yenisi verilmiş token 10 saniye içinde yeniden gelirse (iki sekme aynı anda yeniledi ya da yanıt yolda kayboldu) aynı cevap bir kez daha verilir: yeni bir erişim çerezi ve ilk cevaptaki yeni yenileme token'ının aynısı. Servis bunun için okunabilir bir token saklamaz; sıradaki token'ı, gelen token'dan yalnız sunucuların bildiği bir anahtarla hesaplar. Token daha sonra gelirse iki kişide aynı token var demektir ve oturum herkes için kapanır. Bir oturumun bütün yenileme token'ları ilk yarılarını paylaşır (aile). Bu yüzden eski token, o arada oturum kaç kez yenilenmiş olursa olsun tanınır.

Tarayıcıdan gelen istek önce gateway'e (`http://localhost:5000`) gelir. Gateway `/api/v1/auth/**`, `/api/v1/api-keys/**` ve `/api/v1/webhooks/**` yollarını bu servise yönlendirir ve web oturumunun çerezini `Authorization: Bearer` olarak iletir. Servis JWT'yi kendisi doğrular. Ayrıca jetondaki `security_stamp` değerini veritabanındakiyle karşılaştırır ve `session_id` ile oturumun hâlâ açık olduğuna bakar; `session_id` taşımayan jeton ve silinmiş bir hesabın jetonu reddedilir.

Gateway erişim token'ına süresi dolana kadar güvenir, bu yüzden erken kapanan oturumu ona ayrıca söylemek gerekir. Çıkış, şifre değişimi ya da sıfırlaması, hesap silme, çalınmış token ve 21. giriş oturum satırını siler; aynı işlemde `EndedSessions` tablosuna bir borç kaydı düşer. Onaydan hemen sonra gateway'in Redis'ine `session:<kimlik>` altında `ended` işareti yazılır (erişim token'ının ömrü artı bir buçuk dakika yaşar). Redis o an kapalıysa ya da servis tam o sırada durursa borç kaydı kalır; `EndedSessionMarkJob` 10 saniyede bir borçlara bakar, işareti yazar ve kaydı siler. Kayıt, Redis işareti bir kez alana kadar durur; sonrasını Redis saklar. Redis her yazmayı bir dosyaya ekler (`appendonly`, `docker-compose.yml`); çökerse son yaklaşık bir saniyenin işaretleri kaybolabilir. Öyle bir oturumun erişim token'ını gateway süresi dolana kadar (en çok 15 dakika) kabul eder; bu servis oturuma kendisi baktığı için hemen reddeder.

Market API'sini kullanacak geliştirici burada `ele_live_…` biçiminde bir API anahtarı üretir. Veritabanında anahtarın kendisi tutulmaz, yalnızca SHA-256 özeti tutulur. Gateway anahtarı `POST /api/v1/internal/api-keys/validate` iç ucuyla bu servise sorar ve olumlu cevabı Redis'te 30 saniye hatırlar; o sürede yeniden sormaz. Bu servis de bir anahtar geçersiz olduğu anda (tek anahtar iptali, şifre değişikliği ya da sıfırlaması, hesap silme) gateway'in Redis'indeki aynı kaydın üzerine `revoked` yazar, bu yüzden bir iptal yine bir sonraki istekte geçerli olur (ADR 0007). İşaret veritabanı onayından sonra yazılır ve yazılamazsa iptal yine başarılıdır: uyarı loglanır ve anahtar gateway'de en çok 30 saniye daha çalışır. Yeni anahtar üretilirken kullanıcının iptal edilmiş anahtarlarından yalnızca en yeni 20'si kalır, eskileri silinir.

Webhook kayıtları da burada durur. Bir olay olduğunda notification servisi kime haber vereceğini `GET /api/v1/internal/webhooks` ile buradan öğrenir. Liste sayfalıdır: `order.updated` tek müşterinin en çok 10 kaydını döner, ama `price.updated` herkese gider ve abone sayısının üst sınırı yoktur. Sayfalar birincil anahtara göre sıralıdır ve sonraki sayfa "şu kimlikten sonrası" diye istenir (`after`); böylece sayfa nereden başlarsa başlasın aynı maliyetle okunur ve notification sayfaları gezerken eklenen ya da silinen bir kayıt başka bir kaydı iki sayfaya düşürmez. Sipariş olayı müşteri verilmeden sorulursa ya da olay adı bilinmiyorsa liste boştur; imza sırları başka müşterinin isteğine karışamaz. Bir hesap en fazla 10 webhook kaydedebilir. Adres, DNS adı olan ve herkese açık bir HTTPS adresi olmalıdır (IP, `localhost`, tek etiketli Docker servis adı veya `kullanıcı:şifre` içeren adres reddedilir). Şifre değişince ya da sıfırlanınca hesabın bütün webhook'ları silinir (nedeni: "Bilinen sınırlar ve bilinçli tercihler").

Kurallar tek yerde durur. Her kuralın sahibi `Core/Entities` içindeki bir sınıftır: oturumunki `UserSession`, anahtarınki `ApiKey`, webhook'unki `WebhookSubscription`, `WebhookUrl` ve `WebhookEvents`, öğrenmeninki `LearningProgress`, silmeninki `AccountErasure`. Adımların sırasını `Core/Application` içindeki kullanım durumları bilir (`SignInService`, `PasswordService`, `AccountErasureService` …): neyin tek işlemde olduğu ve neyin onaydan sonra yapıldığı orada okunur. Denetleyici isteği okur, bir kullanım durumu çağırır ve sonucunu HTTP cevabına çevirir. Ayrıntısı aşağıda, "Tasarım ilkeleri" bölümündedir.

E-postanın benzersizliğini yalnızca uygulama değil veritabanı da korur: kayıtta kullanıcı adı e-postayla aynı yazılır ve `AspNetUsers` tablosundaki `UserNameIndex` benzersiz bir indekstir. Aynı adresle aynı anda gelen kayıtlardan biri hesabı açar, diğerleri `DuplicateEmail` alır. Anahtar özeti (`KeyHash`), yenileme token'ı özeti (`TokenHash`) ve aile özeti (`FamilyHash`) de benzersiz indekslidir.

Şifre isteyen her işlem (giriş, hesap silme, şifre değiştirme) aynı kilit sayacını kullanır: toplam 5 hatalı şifreden sonra hesap yaklaşık 15 dakika kilitlenir ve bu uçlar `429` döner. Böylece çalınmış bir JWT ile sınırsız şifre denenemez. Denemeler hesap satırının kilidi altında tek tek sayılır; hepsi aynı anda gönderilse de beşinci yanlışta hesap kilitlenir. Bilinmeyen bir e-posta ile giriş, yanlış şifreyle aynı cevabı alır ve arkada aynı şifre karşılaştırması yapılır; şifre sıfırlamada da bilinmeyen adres ile bozuk bağlantının cevabı aynıdır.

Şifre yenileme ve e-posta doğrulama mailleri hesap ve amaç başına 2 dakikada en fazla bir kez gider; bu durumda da cevap aynıdır. Gönderim zamanı `AspNetUserTokens` tablosunda `ElementMail.v1` sağlayıcısıyla tutulur ve veri indirmede yer almaz. Öğrenme ilerlemesi (keşfedilen bileşikler ve tamamlanan dersler) için de ayrı tablo yoktur: aynı tabloda her başarı ayrı bir satırdır.

Hesap silme diğer servislere de ulaşır. Cüzdan, siparişler ve kargo kayıtları başka veritabanlarındadır ve bu servis onlara dokunamaz; bunun yerine silmeyi `UserDeletedEvent` (hesabın kimliği ve silinme zamanı) ile duyurur, her servis kendi satırlarını siler. Olay MassTransit outbox'ı ile gider: `OutboxMessage` satırı, hesabı silen işlemin içindedir. Hesap silindiyse duyuru da kaydedilmiştir ve RabbitMQ o an kapalı olsa bile broker dönünce gönderilir; silme reddedilirse hiçbir şey duyurulmaz. Her silme için `AccountErasures` tablosuna bir satır yazılır ve arka plandaki `AccountErasureFollowUp` işi aynı olayı `AccountErasure:FollowUpAfter` (30 dakika) sonra bir kez daha yayınlar. Sebep şudur: silinmiş hesap yeni bir iş başlatamaz, ama silme anında süren bir siparişin mesajları yoldadır: order-service siparişi duyuruyla birlikte durdurur ([ADR 0008](../adr/0008-order-cancellation-is-a-failed-order.md)), yine de yoldaki bir istek ilk duyurudan sonra kargo kaydı açabilir. İkinci duyuru bunu temizler. Siparişler ona bağlı değildir: order-service silinen hesabı not eder ve siparişlerini, geç yanıtlar yerini bulsun diye, yaklaşık 10 dakika sonra siler. Servisin birden çok kopyası çalışıyorsa her kaydı yalnız biri duyurur. Duyurunun tekrarı dinleyenler için zararsızdır. Bitmiş `AccountErasures` satırı 30 gün sonra silinir; silinen hesaptan bu serviste kalan tek iz bu kimliktir. Gerekçe ve elenen seçenekler: [ADR 0006](../adr/0006-account-deletion-reaches-every-service.md).

Giriş broker'a bağlı değildir. MassTransit'in sağlık kontrolü bu serviste en fazla `Degraded` bildirir: RabbitMQ yokken `/health` yine `200` döner, kayıt, giriş ve silme çalışır, duyurular outbox'ta bekler.

Bu servisin yapmadıkları: cüzdan, sipariş ve sevkiyat başka servislerdedir (wallet, order, shipment); hesap silinince onları kendisi silmez, yalnızca duyurur. RabbitMQ'dan olay dinlemez. Veri indirme yalnız bu servisteki verileri kapsar. Webhook'ları kendisi göndermez, yalnızca listeyi verir. E-posta ayarı (`Mail:*`) yoksa şifre kurtarma ve e-posta doğrulama `503` döner, "gönderildi" cevabı vermez. Captcha anahtarı yoksa captcha kontrolü kapalıdır.

## Tasarım ilkeleri

**Sınırlı bağlam.** Bu servis "bu istek kimden geliyor ve o kişi hâlâ içeri girebilir mi?" sorusunun sahibidir: hesap, şifre, oturum, API anahtarı. Yanında iki küçük konu daha taşır, çünkü ikisi de yalnızca hesaba bağlıdır ve onunla silinir: webhook kaydı ve öğrenme ilerlemesi. Cüzdan, sipariş, kargo, webhook gönderimi ve bileşik kataloğu buraya ait değildir.

| Terim | Anlamı | Koddaki karşılığı |
|---|---|---|
| Hesap | Bir e-posta adresi ve bir şifre; ASP.NET Identity'nin satırı | `Account` (kullanım durumlarının gördüğü), `ApplicationUser` (saklanan) |
| Oturum | Tarayıcıda yapılmış bir giriş | `UserSession` |
| Yenileme token'ı | Oturumu uzatan, her kullanımda değişen sır | `RefreshToken` |
| Aile | Bir oturumun bütün yenileme token'larının ortak yarısı | `RefreshToken.FamilyHash` |
| Yenileme anahtarı | Eski token'dan sıradakini hesaplatan sunucu anahtarı | `RenewalKey` |
| Erişim token'ı | Kısa ömürlü imzalı jeton (JWT) | `IAccessTokens`, `TokenService` |
| Güvenlik damgası | Şifreyle birlikte değişen değer; eski jetonu geçersiz yapar | `Account.SecurityStamp` |
| Özet | Verilen bir sırrın saklanan tek biçimi (SHA-256) | `SecretHash` |
| İşaret | Gateway'e "bu oturum ya da anahtar artık geçersiz" diyen Redis kaydı | `IGatewayKeyCache`, borç kaydı `EndedSession` |
| Başarı | Keşfedilen bir bileşik ya da tamamlanan bir ders | `LearningProgress` içindeki adlar |
| Silme kaydı | Silinmiş hesabın duyurulduğunun kaydı | `AccountErasure` |

| Komşu | Yön | İlişki |
|---|---|---|
| gateway | çağırır (HTTP) ve okur (Redis) | Anahtarı iç uçtan sorar, işaretleri Redis'ten okur. İşaretlerin adı ve ömrü `shared-lib`'deki `WebSession` ve `ApiKeyCacheEntry` içindedir; iki servis aynı tanımı kullanır. |
| notification | çağırır (HTTP) | Webhook adreslerini ve imza sırlarını iç uçtan okur. |
| wallet, order, shipment | dinler (olay) | `UserDeletedEvent` gelince kendi satırlarını siler (cüzdan ve kargo hemen, siparişler yaklaşık 10 dakika sonra). |
| ASP.NET Identity | kütüphane | Şifre özeti, kilit sayacı ve token üretimi onun işidir; `IdentityAccounts` onu üç küçük kapının arkasında tutar. |
| Cloudflare Turnstile, SMTP | bu servis çağırır | İkisi de isteğe bağlıdır; birer kapının arkasındadır. |

**DDD.** Kuralı olan her şeyin bir sınıfı vardır ve o sınıf hiçbir çerçeveyi tanımaz. Hesabın kendisi bilerek aggregate değildir: kuralları (şifre uzunluğu, 5 hatada kilit, damga) ASP.NET Identity'nindir, onları yeniden yazmak güvenlik kodunu ikinci kez yazmak olurdu. Hesap burada tutarlılık sınırıdır: hesaba bağlı her karar hesap satırının kilidi altında verilir.

- **Aggregate'ler:** `UserSession` (aç, yenile, süresi doldu mu), `ApiKey` (üret, iptal et), `WebhookSubscription` (oluştur), `AccountErasure` (onay cümlesi, iki duyurunun zamanı), `LearningProgress` (birleştir). Beşi de küçüktür, birbirine yalnız hesap kimliğiyle bağlanır, alanları dışarıdan yazılamaz ve kurucuları gizlidir.
- **Değer nesneleri:** `SecretHash`, `RefreshToken`, `RenewalKey`, `SessionLifetimes`, `WebhookUrl`, `WebhookEvents`, `LearningCatalogue`, `AccountMail`. Kuralı olanın geçersizi oluşturulamaz: `WebhookUrl.From` ya geçerli adres ya `null` döner.
- **Sonuçlar:** bir kullanım durumunun bütün sonuçları kapalı bir listedir (`SignInOutcome`, `RenewalOutcome`, `NewPasswordOutcome` …). Denetleyici her birini bir HTTP koduna çevirir; istisna yalnız beklenmeyen durum içindir.
- **Olaylar:** servis içi olay yolu yoktur, çünkü her olayın tek bir ilgilisi vardır. Yine de iki geçmiş zaman kaydı saklanır: `EndedSession` (oturum kapandı, gateway'e söylenecek) ve `AccountErasure` (hesap silindi, iki kez duyurulacak). Dışarı çıkan tek olay `UserDeletedEvent`'tir ve biçimi `shared-lib`'dedir.

| Değişmez kural | Kodda | Veritabanında | Koruyan test |
|---|---|---|---|
| Bir adresin tek hesabı olur | `IAccounts.CreateAsync` | `UserNameIndex` (benzersiz) | `SameAddressRegisteredSeveralTimesAtOnce_…` |
| Beş yanlış şifre hesabı kilitler, istekler aynı anda gelse de | `SignInService`, `PasswordService`, `AccountErasureService`: hepsi kilit altında ve yanlış deneme de onaylanır | hesap satırının kilidi | `WrongPasswordsSentAtOnce_…`, `SignInServiceTests` |
| En çok 20 açık oturum | `SessionService.OpenAsync`, `UserSession.MaxOpenPerAccount` | hesap satırının kilidi (sayı kısıtı yok) | `SignInsAtOnce_…` |
| Değiştirilmiş token yeniden gelirse oturum kapanır | `UserSession.Refresh` | `TokenHash` ve `FamilyHash` benzersiz | `UserSessionTests`, `ReplacedRefreshToken_…` |
| Cevabı kaybolan yenileme yeniden istenebilir | `RefreshToken.Next` (aynı token'dan hep aynı sonraki), `UserSession.Refresh` | yok | `RenewalWhoseAnswerIsLost_…`, `RenewalsAtOnce_…` |
| Oturum en uzun ömrünü aşamaz | `UserSession.Refresh` | `CK_UserSessions_ExpiresAt` | `ARenewal_NeverMovesTheEndPastTheLongestLifetime` |
| Sırrın kendisi saklanmaz | `SecretHash` tipi | `CK_ApiKeys_KeyHash`, `CK_UserSessions_TokenHash` (64 onaltılık karakter) | `ARowTheDomainWouldNeverWrite_…` |
| En çok 20 etkin anahtar | `ApiKeyService.IssueAsync`, `ApiKey.CanIssueAnother` | hesap satırının kilidi | `Concurrent_key_issuance_…` |
| Anahtarın hızı saniyede 1-10 | `ApiKey.Issue` | `CK_ApiKeys_RateLimitTps` | `ApiKeyTests` |
| Şifresi değişen oturum anahtar alamaz, webhook ekleyemez | `ApiKeyService.IssueAsync` ve `WebhookService.RegisterAsync` damgaya kilit altında yeniden bakar | hesap satırının kilidi | `KeyRequestedWithTheOldSession_…`, `WebhookRequestedWithTheOldSession_…` |
| Yeni şifre, eskisiyle açılmış her erişimi kapatır (oturum, anahtar, webhook) | `AccountAccess.CutOffAsync` | aynı işlem | `PasswordServiceTests`, `NewPassword_RemovesTheWebhooks…` |
| Başkasının anahtarı iptal edilemez, webhook'u silinemez, oturumu kullanılamaz | sorgular hesap kimliğini de ister | yok | `SomeoneElsesKey_…`, `SomeoneElsesWebhook_…`, `AccessTokenThatNamesTheSessionOfAnotherAccount_…` |
| Webhook adresi https'tir; sırrı ve olayı vardır | `WebhookUrl`, `WebhookEvents`, `WebhookSubscription.Create` | `CK_WebhookSubscriptions_Url`, `_Secret`, `_Events` | `WebhookUrlTests`, `WebhookSubscriptionTests` |
| En çok 10 webhook | `WebhookService.RegisterAsync` | hesap satırının kilidi | `Register_Login_GenerateKey_ValidateKey_Succeeds` |
| Sipariş olayı yalnız o müşteriye listelenir | `WebhookService.PageForEventAsync` | yok | `OrderHooks_AreNeverListedForAnotherCustomer_…` |
| İlerleme yalnız artar; ders, keşifleri tamamsa sayılır | `LearningProgress.Merge` | her başarı ayrı satır (birincil anahtar) | `LearningProgressTests`, `ProgressSentFromManyDevicesAtOnce_…` |
| Silinen hesap ya duyurulur ya silinmemiştir | `AccountErasureService.DeleteAsync` | aynı işlemde `OutboxMessage` | `IdentityAccountErasureIntegrationTests` |

**SOLID ve OOP.** Bağımlılık içe doğrudur: `API` ve `Infrastructure` → `Core/Application` → `Core/Entities`. `Core` projesinin tek bir paket ya da proje referansı yoktur; `IdentityArchitectureTests` bunu derlenmiş kütüphaneden ve `using` satırlarından denetler.

- **Tek sorumluluk:** denetleyici isteği okur, tek bir kullanım durumu çağırır, sonucu çevirir (en uzunu `AuthController.cs`). Karar `Application` ve `Entities` içindedir.
- **Açık/kapalı:** yeni bir arka plan işi `PeriodicJob`'dan türer ve yalnızca neyi çağıracağını söyler. Yeni bir webhook olayı `WebhookEvents` içinde bir satırdır.
- **Yerine geçme:** çerçevenin istediği yerler (denetleyiciler, `ApplicationUser`, `IdentityAppDbContext`) dışında kalıtım yalnız `PeriodicJob` ile iki alt sınıfı ve sonuç kayıtları arasındadır. Kapıların bellek içi sürümleri (`IdentityWorld.cs`) aynı kullanım durumlarını çalıştırır.
- **Arayüz ayrımı:** ASP.NET Identity tek sınıfın arkasındadır, ama kullanım durumları onu üç ayrı kapıdan görür: `IAccounts`, `IAccountPasswords`, `IEmailConfirmation`. `ApiKeyService` şifreye dokunamaz, çünkü o kapıyı almaz.
- **Bağımlılığın tersine çevrilmesi:** kapılar `Core/Application/Ports` içindedir; hangisinin takılacağını yalnız `IdentityServices.cs` bilir. Saat de dışarıdan gelir (`TimeProvider`).
- **Kapsülleme:** `UserSession.Refresh` hem kararı verir hem durumu değiştirir. Eskiden önce durum sorulup sonra yenileme çağrılıyordu ve araya yanlış bir sıra girebilirdi.

| Kapı (port) | Adaptör |
|---|---|
| `ITransactions` | `EfTransactions` |
| `IAccounts`, `IAccountPasswords`, `IEmailConfirmation` | `IdentityAccounts` (ASP.NET Identity) |
| `ISessionRepository`, `IApiKeyRepository`, `IWebhookRepository`, `ILearningRepository`, `IErasureRepository` | aynı adlı `…Repository` sınıfları (`Persistence/`) |
| `IMailSlots` | `MailSlots` |
| `IGatewayKeyCache` | `RedisGatewayKeyCache` |
| `IDeletionAnnouncer` | `OutboxDeletionAnnouncer` (MassTransit outbox) |
| `IAccessTokens` | `TokenService` |
| `IAccountMailer` | `AccountMailer` (SMTP) |
| `ICaptchaVerifier` | `TurnstileCaptchaVerifier` |

**ACID.** Yalıtım düzeyi PostgreSQL'in varsayılanıdır (READ COMMITTED). Bu yeter, çünkü okuduğuna göre karar veren her kullanım durumu önce bir satırı kilitler: hesabı ilgilendiren kararlar `AspNetUsers` satırını, yenileme yalnız kendi oturum satırını. Sıra hep hesap → oturum ya da anahtardır; çıkış her oturumu ayrı işlemde kapatır, bu yüzden iki işlem birbirini karşılıklı bekleyemez (deadlock). Redis, SMTP ve captcha çağrılarının hiçbiri işlemin içinde değildir; mevcut şifrenin karşılaştırılması da işlemden önce yapılır, içeride yalnız sonucu kullanılır.

| Kullanım durumu | İşlemin içindekiler | Kilit | Tekrarı ya da çakışması |
|---|---|---|---|
| Kayıt | hesap satırı (tek `INSERT`) | benzersiz indeks | aynı adrese ikinci kayıt: `400 DuplicateEmail` |
| Giriş | hata sayacı; süresi geçmiş ve fazla oturumların silinmesi; yeni oturum | hesap | yanlış denemede de onaylanır, yoksa sayılmazdı |
| Yenileme | yeni token özeti ve bitiş, ya da oturumun silinmesi + borç kaydı | oturum | 10 sn içinde aynı token: aynı yeni token bir kez daha, satır değişmez |
| Çıkış | oturumun silinmesi + borç kaydı | oturum (`DELETE … RETURNING`) | ikinci çıkış bir şey bulmaz, `204` |
| Şifre değişimi ve sıfırlama | yeni şifre ve damga, anahtarların iptali, webhook'ların ve bütün oturumların silinmesi + borç kayıtları | hesap | ikinci değişiklik eski şifreyle gelir, reddedilir |
| Hesap silme | yukarıdakiler + silme kaydı + outbox mesajı + hesabın silinmesi | hesap | ikincisi hesabı bulamaz: `401` |
| İkinci duyuru | outbox mesajı + `FollowUpSentAt` | silme kaydı (`SKIP LOCKED`) | iki kopya aynı kaydı almaz |
| Anahtar üretme, webhook ekleme | damga karşılaştırması, sayım + yeni satır | hesap | sınır eşzamanlı isteklerde de tutar |
| Öğrenme birleştirme | eksik başarılar (tek `INSERT … ON CONFLICT DO NOTHING`) | hesap | aynı küme yeniden gelirse hiçbir şey yazılmaz |
| E-posta hakkı | tek atomik upsert | satırın kendisi | iki istekten biri alır |

En kritik akış hesap silmedir. Servis hangi adımda çökerse çöksün:

| Çökme anı | Kalan durum | Nasıl toparlanır |
|---|---|---|
| `COMMIT`'ten önce | Hiçbir şey değişmemiştir; duyuru da yoktur | Kullanıcı yeniden dener |
| `COMMIT`'ten sonra, Redis işaretlerinden önce | Hesap yoktur, duyuru `OutboxMessage` içindedir, oturumlar `EndedSessions` içindedir | `EndedSessionMarkJob` açılıştan yaklaşık 10 sn sonra işaretler. O arada gateway eski erişim token'ını, en çok 30 sn de eski anahtarı kabul edebilir |
| İşaretlerden sonra, yanıttan önce | Her şey tamamdır, kullanıcı hata görür | Yeniden denerse `401` alır |
| İşaretlerden sonra Redis çökerse | Son yaklaşık bir saniyenin işaretleri Redis'in dosyasına yazılmamış olabilir; borç kayıtları silinmiştir | Kendiliğinden toparlanmaz: gateway o oturumun erişim token'ını en çok 15 dk, anahtarı en çok 30 sn daha kabul edebilir. Bu servis ikisini de hemen reddeder |
| Broker kapalıyken | Duyuru `OutboxMessage` içinde bekler | Broker dönünce gönderilir |
| İki duyurunun arasında | `AccountErasures` satırında `FollowUpSentAt` boştur | `AccountErasureFollowUp` açılışta kaldığı yerden sürdürür |

**TDD.** Testler üç katmandır; alttaki ne kadar çok kuralı tutarsa üstteki o kadar az test ister.

| Katman | Neyi kanıtlar | Sayı | Süre |
|---|---|---|---|
| Birim (`UnitTests/Identity/`) | Alan kuralları, kullanım durumlarının adım sırası (kapılar bellek içinde), mimari | 196 | saniyeler |
| Entegrasyon (`IntegrationTests/Identity*`, `Learning*`, `WebSession*`) | SQL, kilitler, migrasyon, HTTP sözleşmesi, outbox; gerçek PostgreSQL, RabbitMQ, Redis | 98 | 5-10 dakika |
| Gateway ile birlikte (`GatewayApiKey*`, `WebSession*` içindeki `ThroughTheGateway_*`) | İki servisin aynı işaretleri aynı biçimde anladığı | entegrasyon sayısının içinde | |

Kısa bir örnek: çalınan token. `ReplacedRefreshToken_IsRecognised_HoweverOftenTheThiefRenewedInTheMeantime` önce yazıldı ve kırmızı oldu: hırsız iki kez yenileyince eski token artık hiçbir satırda yoktu, kurban `401` alıyor ama hırsızın oturumu açık kalıyordu. Çözüm token'ın yarısını oturum boyunca sabit tutmak oldu (aile); alan testi `ATokenFromTwoRenewalsAgo_IsReused_…` kuralı, entegrasyon testi SQL'i tutar. `FamilyHash` koşulu SQL'den silinirse bu test yeniden kırılır.

Kuralların testlerce gerçekten tutulduğu, kural bilerek bozularak denendi: 63 denemede (32'si birim, 31'i entegrasyon testleriyle) depo kopyasında her seferinde bir satır bozuldu ve sonunda hepsi en az bir testi kırdı. İlk turda üçü fark edilmedi (onay cümlesinin büyük/küçük harfi, geçersiz DNS adı, kilitlenen hesabın eski kopyası); bu testler keskinleştirildi. Sonraki bağımsız gözden geçirme, bozulunca hiçbir testi kırmayan beş kural daha buldu: başkasının anahtarı, başkasının webhook'u, oturumun sahibi, kabul edilen imza algoritmaları ve `SKIP LOCKED`. Onların testleri o zaman yazıldı. Outbox'ı kaldırmak da testi kırmak yerine dakikalarca bekletiyordu; süre sınırı bu yüzden var.

**Bilinen sınırlar ve bilinçli tercihler.**

- **Kayıt ucu bir adresin dolu olduğunu söyler** (`DuplicateEmail`), kilitli hesap da girişte `429` döner. İkisi de yayımlanmış davranıştır; toplu denemeyi gateway'in IP başına sınırı ve captcha yavaşlatır.
- **Yanıt süreleri birbirine yakındır, eşit değildir.** Girişte bilinmeyen adres için de bir şifre karşılaştırması yapılır, ama bilinen hesap birkaç SQL fazladan çalıştırır. Şifre sıfırlama isteğinde bilinen adres için token üretilir.
- **Yeni şifre webhook'ları da siler.** Webhook şifre sormadan çalışır: eski şifreyi ya da çalınmış bir oturumu kullanan biri kendi adresini ekleyip hesabın siparişlerini izlemeyi sürdürebilirdi. Bu yüzden API anahtarı gibi kapanır. Kayıt pasif bırakılmaz, silinir: pasif webhook listelenmez ve yeniden açılamaz, sırrı boşuna saklanırdı. Kullanıcı kendi webhook'unu yeniden ekler; cevabın `message` alanı ve hesap sayfası bunu söyler.
- **Damgaya kilit altında yalnız geride erişim bırakan iki işlem bakar:** anahtar üretme ve webhook ekleme. Anahtar iptali, webhook silme, ilerleme ekleme, çıkış ve doğrulama maili isteme, şifre değişirken yarım kalmış bir istekle bir an geç çalışsa da kimseye erişim bırakmaz. Şifre değiştirme ve hesap silme zaten mevcut şifreyi ister ve onu kilit altındaki hesaba göre değerlendirir.
- **10 saniye içinde kopya token da cevap alır.** İkinci sekmeden ayırt edilemez. Kopyanın sahibi ile tarayıcı bir sonraki yenilemelerini 10 saniyeden fazla arayla yapınca fark edilir ve oturum kapanır.
- **Sıradaki token `JwtSettings:Secret`'tan türetilen ayrı bir anahtarla hesaplanır** (HKDF, kendi etiketiyle). Eski bir token'ı ele geçiren biri bu sır olmadan sonrakini hesaplayamaz. Sır sızarsa gateway'in kabul ettiği jetonlar da imzalanabilir, yani değiştirilmesi gerekir. Değişince oturumlar kapanmaz; yalnız o an cevabı kaybolmuş bir yenileme tekrarlanırsa yenileme çerezi verilmez. Token'ları rastgele üreten eski sürümle yan yana çalışırken de öyledir.
- **Şifre kilitten önce karşılaştırılır, karar kilit altında verilir.** Karşılaştırma onlarca milisaniye sürer; o sürede ne hesap satırı ne veritabanı bağlantısı tutulur. Denemeler yine tek tek sayılır; şifre arada değiştiyse kilit altında yeniden karşılaştırılır. Bedeli: aynı hesaba aynı anda gelen denemelerin hepsi, hesap kilitlenmeden önce işlemciyi kullanabilir (kilitli hesapta karşılaştırma yapılmaz). Yeni şifrenin özeti (değiştirme, sıfırlama) kilit altında hesaplanır, çünkü bu iş seyrektir.
- **Bağlantı havuzu 20'dir** (`docker-compose.yml`). Bir istek aynı anda en çok bir bağlantı kullanır, bu yüzden dolu havuz istekleri bekletir ama kilitlemez. Ölçüm (24 çekirdek, yerel PostgreSQL): aynı anda 400 farklı hesaptan giriş hatasız ve 2,7 saniyede biter; işlem içinde bekleyen bağlantı ortalama 5'tir (karşılaştırma işlemin içindeyken 18'di). Aynı hesaba 60 giriş 3,4 saniye yerine 0,8 saniye sürer.
- **`AccountService.FindAsync` ve `Capabilities` yalnız kapılara sorar.** Kural taşımazlar; denetleyiciler kapıları tanımasın ve her uç tek bir kullanım durumu çağırsın diye vardırlar (mimari testi). Kaldırılırsa aynı satır denetleyiciye taşınır ve bu sınır delinir.
- **Sayı sınırları (20 oturum, 20 anahtar, 10 webhook) veritabanı kısıtı değildir.** PostgreSQL'de "en çok N satır" kısıtı yoktur; sınırı hesap kilidi tutar. Veritabanına elle yazan biri sınırı aşabilir.
- **İptal edilen anahtarın işareti için borç kaydı yoktur.** Redis'e yazılamazsa gateway anahtarı en çok 30 saniye daha kabul eder (ADR 0007'nin kabul ettiği süre). Oturumda bu süre 15 dakika olurdu, bu yüzden borç kaydı yalnız oturum için vardır. Borç kaydı da işareti yalnız Redis alana kadar korur.
- **Doğrulama maili gönderilemezse 2 dakikalık hak geri verilmez.** Kullanıcı hatayı görür ve iki dakika sonra yeniden dener.
- **CHECK kısıtları `NOT VALID` eklenir:** yeni ve değişen satırları denetler, eski satırları taramaz. Kurallardan önce yazılmış bir satır servisin açılışını engellemez, etkin eski bir anahtar da iptal edilebilir.
- **HTTP gövdeleri (`Core/DTOs`) çekirdek projede durur.** Alan ve kullanım durumları onları içe aktarmaz (mimari testi), ama başka testler bu ad alanını kullandığı için taşınmadı.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| POST | `/api/v1/auth/register` | Herkese açık (captcha açıksa token gerekir) | Yeni hesap açar; captcha yanlışsa veya Identity kuralları sağlanmazsa `400` (Identity'nin hata kodları `errors` alanında). |
| POST | `/api/v1/auth/login` | Herkese açık (captcha açıksa token gerekir) | E-posta ve şifreyi kontrol eder, oturum açar ve iki httpOnly çerezi kurar; gövdede 15 dakikalık JWT (`token`), `userId`, `expiresInSeconds` ve `sessionExpiresAt` döner. Şifre yanlışsa ya da adres bilinmiyorsa aynı `401`; 5. hatalı denemede hesap 15 dk kilitlenir ve o andan itibaren `429` döner. |
| POST | `/api/v1/auth/session/refresh` | Yenileme çerezi | Oturumu yeniler: iki çerezi de yeniler ve `userId`, `expiresInSeconds`, `sessionExpiresAt` döner. Değiştirilmiş bir token 10 saniye içinde yeniden gelirse aynı yeni token'ı bir kez daha kurar. Token bilinmiyorsa, oturum bittiyse ya da değiştirilmiş bir token 10 saniyeden geç geldiyse (oturumu da kapatır) `401` döner ve çerezleri siler. |
| POST | `/api/v1/auth/session/logout` | Yenileme çerezi ya da JWT (ikisi de gerekmez) | Çerezdeki ya da JWT'deki oturumu kapatır, gateway'e işaretler ve çerezleri siler; her zaman `204`. |
| GET | `/api/v1/auth/profile` | JWT | Oturumdaki kullanıcının e-posta, ad, soyad, doğrulama durumu ve kayıt tarihini döner. |
| GET | `/api/v1/auth/export` | JWT | Hesabın bu servisteki tüm verisini (profil, öğrenme kayıtları, maskeli anahtarlar, webhook adresleri) JSON olarak verir; şifre özeti ve ham anahtar içermez. |
| POST | `/api/v1/auth/delete` | JWT | Şifre ve `HESABIMI SİL` onayı doğruysa hesabı siler; anahtarlar, oturumlar, webhook'lar ve ilerleme de silinir, çerezler temizlenir, silme `UserDeletedEvent` ile duyurulur (cüzdan, sipariş ve kargo kayıtları kendi servislerinde silinir). Yanlışsa `400`; hatalı şifre giriş kilidine sayılır, kilitliyse `429`. |
| GET | `/api/v1/auth/capabilities` | Herkese açık | Bu kurulumda e-posta ile kurtarma, e-posta doğrulama ve captcha açık mı, onu söyler. |
| POST | `/api/v1/auth/password/forgot` | Herkese açık | Hesap varsa (ve son 2 dakikada mail gitmediyse) şifre yenileme bağlantısı e-postalar; maili beklemez, her durumda aynı `202` cevabı verir, e-posta kapalıysa `503`. |
| POST | `/api/v1/auth/password/reset` | Herkese açık (e-postadaki token) | Bağlantıdaki token ile yeni şifre koyar, kilidi kaldırır, tüm oturumları ve API anahtarlarını kapatır, webhook'ları siler. Bozuk ya da süresi dolmuş bağlantı ile bilinmeyen adres aynı `400` cevabını alır. |
| POST | `/api/v1/auth/password/change` | JWT | Mevcut şifreyi doğrulayıp yenisini koyar; tüm oturumlar (bu tarayıcınınki dahil, çerezler silinir) ve tüm API anahtarları kapanır, webhook'lar silinir. Yanlışsa `400`; hatalı şifre giriş kilidine sayılır, kilitliyse `429`. |
| POST | `/api/v1/auth/email/send-verification` | JWT | Adres doğrulanmamışsa (ve son 2 dakikada mail gitmediyse) doğrulama bağlantısı e-postalar ve posta sunucusunu en çok 10 sn bekler; cevap `202`. Posta kapalıysa ya da sunucu maili almazsa `503`; almadığında 2 dakika beklemeden yeniden denenebilir. |
| POST | `/api/v1/auth/email/verify` | Herkese açık (e-postadaki token) | Bağlantıdaki token ile e-posta adresini doğrulanmış işaretler. |
| GET | `/api/v1/auth/learning` | JWT | Kullanıcının keşfettiği bileşikleri ve tamamladığı dersleri döner. |
| PUT | `/api/v1/auth/learning` | JWT | Gönderilen keşif ve dersleri mevcut ilerlemeye ekler (hiçbir şeyi silmez); katalogda olmayan değer gelirse `400`. |
| POST | `/api/v1/api-keys/generate` | JWT | Yeni API anahtarı üretir; ham anahtar yalnızca bu cevapta görünür (`no-store`), en fazla 20 etkin anahtar (`409`). İptal edilmiş anahtarlardan en yeni 20'si dışındakileri siler. |
| GET | `/api/v1/api-keys` | JWT | Kullanıcının tüm anahtarlarını (maskeli, iptal edilenler dahil) yeniden eskiye listeler. |
| DELETE | `/api/v1/api-keys/{id}` | JWT | Kullanıcının bir anahtarını iptal eder; başkasının anahtarıysa `404`. |
| POST | `/api/v1/webhooks` | JWT | Herkese açık HTTPS adresi (DNS adı; IP, `localhost`, tek etiketli ad ve `kullanıcı:şifre` yasak), olay listesi (`price.updated`, `order.updated`) ve imza sırrı ile webhook kaydeder. Adres veya olay geçersizse `400`, hesapta zaten 10 etkin webhook varsa `409`, şifre bu sırada değiştiyse `401`. |
| GET | `/api/v1/webhooks` | JWT | Kullanıcının etkin webhook'larını listeler; sır hiç dönmez. |
| DELETE | `/api/v1/webhooks/{id}` | JWT | Webhook'u kalıcı olarak siler (sırrı da gider); bulunamazsa veya başkasınınsa `404`. |
| POST | `/api/v1/internal/api-keys/validate` | İç servis anahtarı (`INTERNAL_API_KEY` başlığı) | Gateway'in sorduğu ham anahtarın sahibini ve hız sınırını döner; ham anahtar kimsenin değilse ya da kapatılmışsa `401`, iç anahtar eksik ya da yanlışsa `403`. |
| GET | `/api/v1/internal/webhooks?event=&customerId=&after=&limit=` | İç servis anahtarı (`INTERNAL_API_KEY` başlığı) | Bir olay için etkin webhook'ların bir sayfasını (`id`, adres, sır, olaylar) kimliğe göre sıralı döner; `order.updated` için yalnızca o müşterinin kayıtları (müşteri verilmezse liste boş). Olay adının büyük harfi ve boşluğu fark etmez; bilinmeyen ad boş liste döner. `limit` verilmezse 100, en az 1, en çok 200; `after` bir önceki sayfanın son `id`'sidir. `limit`'ten kısa gelen sayfa sonuncudur. İç anahtar eksik ya da yanlışsa `403`. |
| GET | `/api/v1` | Herkese açık | Servisin ana uç noktalarının tam adreslerini listeler (yalnızca doğrudan 5001 portundan; gateway bu yolu başka servise yönlendirir). |
| GET | `/health` | Herkese açık | Hazır olma durumu (`/health/ready` ile aynı). |
| GET | `/health/live` | Herkese açık | Süreç ayakta mı; bağımlılıkları kontrol etmez. |
| GET | `/health/ready` | Herkese açık | PostgreSQL erişilebilir mi (değilse `503`). RabbitMQ'ya ulaşılamıyorsa durum `Degraded` olur ama yanıt yine `200`'dür. |
| GET | `/info` | Herkese açık | Servis adı, sürüm, ortam ve bağlantılar. |
| GET | `/swagger` | Herkese açık (yalnızca Development) | Etkileşimli API belgesi. |

Not: Hata yanıtları `application/problem+json` biçimindedir (`title`, `status`, `detail`). Eskiden `{ "message": ... }` dönen hatalarda cümle `message` alanında da durur.

## Kod haritası

Üç proje vardır. `Core` alan kurallarını ve kullanım durumlarını taşır ve hiçbir pakete bağlı değildir; `Infrastructure` kapıların (port) adaptörlerini, `API` ise HTTP'yi ve servisin kurulumunu taşır.

### `identity-service/Element.Services.Identity.API/Program.cs`
Servisin başlangıç noktası: `IdentityServices` içindeki dört kayıt grubunu çağırır, sağlık kontrolünü ve ara katmanları kurar, `element_identity_db` migrasyonlarını `try` bloğu içinde uygular ve sunucuyu başlatır. Veritabanı hiç açılmazsa `Fatal` loglayıp çıkış kodu `1` ile kapanır (yeniden başlatma politikası devreye girer).

### `identity-service/Element.Services.Identity.API/IdentityServices.cs`
Bütün bağımlılık kayıtları: hangi kapının arkasında hangi adaptörün durduğu yalnız burada yazar.

| Fonksiyon | Ne yapar |
|---|---|
| `AddIdentityUseCases(services, configuration)` | Kullanım durumlarını, saati, oturum sürelerini (`Session:*`; pozitif değilse servis açılmaz), öğrenme kataloğunu ve mail metinlerini kaydeder. |
| `AddIdentityStorage(services, configuration)` | PostgreSQL bağlamını, Data Protection anahtarlarını, ASP.NET Identity kurallarını (en az 10 karakter, 5 hatada 15 dk kilit, 1 saatlik e-posta token'ı) ve depo adaptörlerini kaydeder. |
| `AddIdentityIntegrations(services, configuration)` | Gateway'in Redis'ini, SMTP'yi, captcha'yı, MassTransit outbox'ını (RabbitMQ yokken sağlık en fazla `Degraded`) ve iki arka plan işini kaydeder. |
| `AddAccessTokens(services, configuration)` | JWT üretimini, çerezleri ve JWT doğrulamasını kaydeder: yalnız HS256, 30 saniye saat payı. Aynı sırdan yenileme anahtarını (`RenewalKey`) türetir. `JwtSettings:Secret` yoksa servis açılmaz. |

### `identity-service/Element.Services.Identity.API/AccessTokenGuard.cs`
İmzası doğru bir JWT'nin hâlâ geçerli olup olmadığına bakan ek kontrol.

| Fonksiyon | Ne yapar |
|---|---|
| `RejectTokenOfStaleOrEndedSessionAsync(context)` | Jetondaki hesap, güvenlik damgası ve `session_id` için `SessionService.AcceptsAsync` çağırır; biri eksikse ya da geçersizse isteği "Session expired" ile reddeder. |

### `identity-service/Element.Services.Identity.API/ClaimsPrincipalExtensions.cs`
Tüm denetleyicilerin oturumdaki kullanıcıyı JWT'den aynı yolla okumasını sağlayan yardımcı.

| Fonksiyon | Ne yapar |
|---|---|
| `GetUserId(user)` | Kullanıcı kimliğini önce `NameIdentifier`, yoksa `sub` talebinden okur; eksik veya bozuksa `null`. |
| `RequireUserId(user)` | Aynı kimliği döner; yoksa hata fırlatır. Yalnız `[Authorize]` uçlarında kullanılır, orada kimlik hep vardır. |
| `GetSessionId(user)` | JWT'deki `session_id` iddiasını döner; yoksa `null`. |
| `GetSecurityStamp(user)` | JWT'nin üretildiği andaki güvenlik damgasını döner. |

### `identity-service/Element.Services.Identity.API/SessionCookies.cs`
Oturum çerezlerini yazan ve silen tek yer; çerez adları ve yolları `shared-lib`'deki `WebSession` sabitlerinden gelir.

| Fonksiyon | Ne yapar |
|---|---|
| `SessionCookies(configuration)` | `PUBLIC_WEB_ORIGIN` https ise çerezleri `Secure` yapmaya karar verir. |
| `Write(response, tokens, now)` | Erişim çerezini (`/api/v1`, token ömrü kadar) ve yeni bir yenileme token'ı varsa yenileme çerezini (`/api/v1/auth/session`, oturumun bitişine kadar) `HttpOnly` ve `SameSite=Strict` olarak yazar. |
| `Clear(response)` | İki çerezi de kendi yollarıyla siler. |

### `identity-service/Element.Services.Identity.API/RequireInternalApiKeyAttribute.cs`
Bir denetleyiciyi yalnız diğer servislere açan `[RequireInternalApiKey]` işareti. Cevap `401` değil `403`'tür: gateway burada müşterinin anahtarını sorar ve `401` "bu anahtar geçersiz" demektir; iç anahtarın yanlış olması ise servislerin kendi ayar hatasıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `OnAuthorization(context)` | `INTERNAL_API_KEY` başlığı ayardaki değerle birebir aynı değilse, isteğin geri kalanına bakmadan `403` döner. |
| `IsExactly(expected, presented)` | Sabit süreli karşılaştırma (`CryptographicOperations.FixedTimeEquals`); ayar boşsa hiçbir değer eşleşmez. |

### `identity-service/Element.Services.Identity.API/ProblemResults.cs`
Hata yanıtlarını bütün servislerin kullandığı tek biçimde (`application/problem+json`) üreten yardımcı.

| Fonksiyon | Ne yapar |
|---|---|
| `ProblemWithMessage(controller, statusCode, message)` | Cümlesi `detail` alanında duran bir problem yanıtı kurar; aynı cümleyi, bu uçların eskiden döndürdüğü tek alan olan `message` içine de koyar, böylece eski istemciler çalışmaya devam eder. |
| `TooManyPasswordAttempts(controller)` | Kilitli hesapta şifre isteyen uçların ortak `429` yanıtı. |

### `identity-service/Element.Services.Identity.API/Controllers/AuthController.cs`
Herkese açık kayıt ve giriş uçları ile web oturumunun yenileme ve çıkış uçları. Cevaplar önbelleğe alınmaz (`no-store`).

| Fonksiyon | Ne yapar |
|---|---|
| `Register(request, accounts, ct)` | `AccountService.RegisterAsync` çağırır; Identity hatalarını `400` doğrulama problemi olarak döner: hata kodları (`DuplicateEmail`, `PasswordTooShort` gibi) gövdenin `errors` alanındadır. |
| `Login(request, signIn, ct)` | `SignInService.SignInAsync` çağırır; başarılıysa çerezleri yazar ve JWT, e-posta, tam ad, kullanıcı kimliği, token ömrü ve oturumun bitişini döner. |
| `RefreshSession(sessions)` | Yenileme çerezini `SessionService.RenewAsync`'e verir; oturum sürüyorsa çerezleri yeniler, değilse siler ve `401` döner. Çalınmış token'da oturum ve hesap kimliğiyle bir uyarı loglar. |
| `EndSession(sessions)` | Yenileme çerezindeki ve JWT'deki oturumu `SessionService.SignOutAsync` ile kapatır, çerezleri siler ve `204` döner. |

### `identity-service/Element.Services.Identity.API/Controllers/AccountController.cs`
Kullanıcının kendi hesabıyla ilgili uçları: profil, veri indirme, silme ve kurulumun özellikleri. Silme gövdesi `DeleteRequest` kaydıdır (şifre 1024, onay 64 karakter).

| Fonksiyon | Ne yapar |
|---|---|
| `Profile(accounts)` | Oturumdaki kullanıcının profilini döner. |
| `Export(exports)` | `AccountExportService`'in topladığı profil, öğrenme kayıtları, maskeli anahtarlar ve webhook adreslerini tek JSON'da döner. |
| `Delete(request, erasure, sessionCookies)` | `AccountErasureService.DeleteAsync` sonucunu çevirir: onay ya da şifre yanlışsa `400`, kilitliyse `429`, silinemediyse `409`, hesap artık yoksa `401`; silindiyse çerezleri siler. |
| `Capabilities(accounts)` | E-posta kurtarma, e-posta doğrulama ve captcha açık mı, onu döner. |
| `ToProfile(account)` | Profil cevabındaki alanları (e-posta, ad, soyad, doğrulama, kayıt tarihi) hazırlar. |

### `identity-service/Element.Services.Identity.API/Controllers/PasswordController.cs`
Yeni şifre uçları. Gövdeler `EmailRequest`, `ResetRequest`, `ChangeRequest` kayıtlarıdır; uzunluk sınırları kayıt ve giriş ile aynıdır (e-posta 254, şifre 1024, token 2048).

| Fonksiyon | Ne yapar |
|---|---|
| `Forgot(request)` | Yenileme bağlantısını ister; hesabın olup olmadığını söylemeden `202`, e-posta kapalıysa `503` döner. |
| `Reset(request)` | Bağlantıdaki token ile yeni şifreyi koydurur; bilinmeyen adres ile bozuk bağlantı aynı `400` yanıtını alır. |
| `Change(request, sessionCookies)` | Mevcut şifreyle yenisini koydurur; yanlışsa `400`, kilitliyse `429`, başarılıysa bu tarayıcının çerezlerini siler. |

### `identity-service/Element.Services.Identity.API/Controllers/EmailVerificationController.cs`
E-posta adresini doğrulama uçları. Doğrulama gövdesi `VerifyRequest` kaydıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `SendVerification(ct)` | Doğrulama bağlantısını gönderttirir: `202`, e-posta kapalıysa `503`. |
| `Verify(request)` | Token geçerliyse adresi doğrulanmış yaptırır; değilse ya da adres bilinmiyorsa `400`. |

### `identity-service/Element.Services.Identity.API/Controllers/ApiKeyController.cs`
Giriş yapmış kullanıcının API anahtarı üretme, listeleme ve iptal etme uçları. Ham anahtar yanıtın içinde olduğu için yanıtlar önbelleğe alınmaz (`no-store`).

| Fonksiyon | Ne yapar |
|---|---|
| `GenerateKey(request)` | JWT'deki kullanıcı ve damgayla `ApiKeyService.IssueAsync` çağırır: oturum eskiyse `401`, 20 etkin anahtar sınırındaysa `409`, başarılıysa ham anahtar ve ayrıntılar. |
| `GetUserKeys()` | Kullanıcının bütün anahtarlarını maskeli hâlde, yeniden eskiye döner. |
| `RevokeKey(id)` | Kullanıcının kendi anahtarını iptal eder; bulunamazsa `404`. |

### `identity-service/Element.Services.Identity.API/Controllers/WebhooksController.cs`
Giriş yapmış kullanıcının webhook ekleme, listeleme ve silme uçları.

| Fonksiyon | Ne yapar |
|---|---|
| `Create(request)` | `WebhookService.RegisterAsync` sonucunu çevirir: eksik alan, uygunsuz adres ya da desteklenmeyen olay `400` (her birinin kendi açıklamasıyla), 10 kayıt sınırı `409`, bu sırada şifresi değişen oturum `401`. |
| `List()` | Kullanıcının etkin aboneliklerini yeniden eskiye döner. |
| `Delete(id)` | Kullanıcının aboneliğini kalıcı olarak siler; bulunamazsa `404`. |
| `ToDto(subscription)` | Kaydı sırrı içermeyen cevap biçimine çevirir. |

### `identity-service/Element.Services.Identity.API/Controllers/LearningController.cs`
Kullanıcının öğrenme ilerlemesini cihazlar arasında saklayan uçlar. Gövde biçimi bu dosyadaki `Progress(Discoveries, Lessons)` kaydıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `Get(ct)` | Kullanıcının kayıtlı ilerlemesini döner. |
| `Merge(progress, ct)` | Gelenleri `LearningService.MergeAsync` ile ekletir ve birleşmiş ilerlemeyi döner; katalogda olmayan değer `400`. |

### `identity-service/Element.Services.Identity.API/Controllers/InternalKeysController.cs`
Gateway'in API anahtarını doğrulatmak için çağırdığı iç uç.

| Fonksiyon | Ne yapar |
|---|---|
| `ValidateKey(request)` | Ham anahtarı `ApiKeyService.ValidateAsync`'e doğrulatır; sahibini, durumunu ve hız sınırını, anahtar geçersizse `401` döner. |

### `identity-service/Element.Services.Identity.API/Controllers/InternalWebhooksController.cs`
Notification servisinin bir olay için hangi webhook'lara gönderim yapacağını sorduğu iç uç.

| Fonksiyon | Ne yapar |
|---|---|
| `List(event, customerId, after, limit)` | `WebhookService.PageForEventAsync`'in verdiği sayfayı (`id`, adres, sır, olaylar) döner. |

### `identity-service/Element.Services.Identity.API/Controllers/ApiInfoController.cs`
Servisin ana uç noktalarının tam adreslerini listeleyen keşif belgesi.

| Fonksiyon | Ne yapar |
|---|---|
| `Get()` | Kayıt, giriş, anahtar, webhook, swagger, sağlık ve bilgi adreslerini ad → URL sözlüğü olarak döner. |

### `identity-service/Element.Services.Identity.API/Element.Services.Identity.API.csproj`
Web projesinin tanımı (MassTransit RabbitMQ taşıyıcısı dahil); ayrıca `web-app/src/data/known-compounds.json` ve `lessons.json` dosyalarını derleme çıktısının `Data` klasörüne kopyalar.

### `identity-service/Element.Services.Identity.API/Dockerfile`
Önce yalnızca proje dosyalarını kopyalayıp paketleri geri yükler, sonra `shared-lib`, `identity-service` ve öğrenme izin listesi JSON'larını (`web-app/src/data/known-compounds.json`, `lessons.json`) kopyalayıp .NET 10 SDK ile yayımlar; sonucu `curl` eklenmiş ASP.NET çalışma imajında `8080` portunda başlatır. Konteyner yalnız açılışta root'tur: `docker-entrypoint.sh` eski kurulumlarda root'a ait olan `identity_keys` birimini uygulama kullanıcısına verir, sonra root yetkisini bırakıp servisi o kullanıcıyla başlatır.

### `identity-service/Element.Services.Identity.API/docker-entrypoint.sh`
Konteynerin ilk komutu: root ise `/app/keys` klasörünü uygulama kullanıcısına verir, root yetkisini `setpriv` ile geri dönülmez biçimde bırakır ve servisi başlatır.

### `identity-service/Element.Services.Identity.API/appsettings.json`
Yerel geliştirme için varsayılan veritabanı bağlantısı ve JWT yayıncı/hedef/süre ayarları; JWT sırrı ve iç anahtar burada yoktur, ortam değişkeniyle verilmelidir.

### `identity-service/Element.Services.Identity.API/appsettings.Development.json`
Development ortamında log seviyelerini ve geliştirme amaçlı `JwtSettings:Secret` ile `INTERNAL_API_KEY` değerlerini verir (üretimde bu değerler reddedilir).

### `identity-service/Element.Services.Identity.API/Properties/launchSettings.json`
`dotnet run` için yerel adresler (`http://localhost:5268`) ve Development ortamı.

### `identity-service/Element.Services.Identity.Core/Application/SignInService.cs`
Giriş: e-posta ve şifreyi açık bir oturuma çevirir. Sonuçlar `SignInOutcome` listesidir: `SignedIn`, `CaptchaRefused`, `InvalidCredentials`, `LockedOut`.

| Fonksiyon | Ne yapar |
|---|---|
| `SignInAsync(email, password, captchaToken, ct)` | Captcha'dan sonra hesabı bulur; adres bilinmiyorsa yine bir şifre karşılaştırması yapar ki süre hesabın varlığını ele vermesin. Şifreyi işlemden önce karşılaştırır, sonra hesabı kilitleyip denemeyi değerlendirir (yanlış deneme de onaylanır ve sayılır), doğruysa aynı işlemde oturumu açar. Şifre değişimini bekleyen bir giriş yeni şifreyle karşılaştırılır. |

### `identity-service/Element.Services.Identity.Core/Application/SessionService.cs`
Web oturumunun ömrü: aç, yenile, kapat, jetonu kabul et, borç kalan işaretleri yaz. Yenilemenin sonuçları `RenewalOutcome` listesidir: `Renewed`, `Refused`, `ReuseDetected`.

| Fonksiyon | Ne yapar |
|---|---|
| `OpenAsync(account)` | Çağıranın kilitlediği hesap için oturum açar: süresi geçmişleri siler, 20 sınırını aşacaksa en uzun süredir yenilenmeyenleri kapatır ve kimliklerini döner. |
| `RenewAsync(rawRefreshToken)` | Oturum satırını kilitleyip kararı `UserSession.Refresh`'e bırakır: token'ı değiştirir, az önce değiştirilmişse aynı yeni token'ı bir kez daha verir, ya da çalınmışsa oturumu kapatır ve gateway'e işaretler. |
| `SignOutAsync(rawRefreshToken, sessionId)` | Yenileme token'ının ve JWT'nin oturumlarını, her birini kendi işleminde kapatır ve işaretler. |
| `AcceptsAsync(userId, securityStamp, sessionId)` | İmzası doğru bir jeton hâlâ geçerli mi: hesap var mı, damga güncel mi, oturum açık mı. Jetonlu her istekte çağrılır. |
| `TellGatewayAsync(endedSessions)` | Kapanan oturumları gateway için işaretler; onaydan sonra çağrılır. |
| `MarkOwedAsync()` | Borç kalan işaretleri (en çok 200) yazar; Redis'in aldıklarının ve artık gerekmeyenlerin kaydını siler. |

### `identity-service/Element.Services.Identity.Core/Application/SessionTokens.cs`
Girişin ve yenilemenin verdiği şeyler: hesap, oturum, erişim token'ı ve ömrü, varsa yeni yenileme token'ı, oturumun bitişi. `ToString` token'ları yazmaz.

### `identity-service/Element.Services.Identity.Core/Application/PasswordService.cs`
Yeni şifre: mevcut şifreyle ya da e-postadaki bağlantıyla. Sonuçlar `NewPasswordOutcome` ve `MailRequestOutcome` sayımlarıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `ChangeAsync(userId, currentPassword, newPassword)` | Mevcut şifreyi işlemden önce karşılaştırır, hesabı kilitler, sonucu giriş kilidiyle aynı sayaca yazar, yenisini koyar; anahtarlar, webhook'lar ve oturumlar aynı işlemde kapanır, gateway'e onaydan sonra söylenir. |
| `SendResetLinkAsync(email)` | Hesap varsa ve 2 dakikalık hak alınabildiyse bağlantıyı yollar; maili beklemez, sonuç her durumda aynıdır. |
| `ResetAsync(email, resetToken, newPassword)` | Token doğruysa yeni şifreyi koyar, kilidi kaldırır ve her şeyi `ChangeAsync` gibi kapatır. |

### `identity-service/Element.Services.Identity.Core/Application/EmailVerificationService.cs`
E-posta adresinin sahibini doğrular.

| Fonksiyon | Ne yapar |
|---|---|
| `SendLinkAsync(userId, ct)` | Adres doğrulanmamışsa ve 2 dakikalık hak alınabildiyse bağlantıyı yollar ve SMTP sunucusunu bekler. Sunucu almazsa hakkı geri verir ve `MailNotTaken` döner; yoksa ikinci istek gitmemiş bir maile "gönderildi" derdi. |
| `VerifyAsync(email, token)` | Hesabı kilitler ve token doğruysa adresi doğrulanmış yapar; bilinmeyen adres de bozuk bağlantı da `false` döner. |

### `identity-service/Element.Services.Identity.Core/Application/AccountMails.cs`
Hesap maillerinin metinleri ve bağlantıları.

| Fonksiyon | Ne yapar |
|---|---|
| `PasswordReset(to, token)` / `EmailVerification(to, token)` | Konusu ve bağlantısıyla maili kurar. |
| `Link(page, email, token)` | Bağlantıyı `PUBLIC_WEB_ORIGIN` üzerine kurar; token'ı sunucu loglarına düşmesin diye URL'nin `#` kısmına koyar. |

### `identity-service/Element.Services.Identity.Core/Application/AccountService.cs`
Hesap açma ve gösterme. Kaydın sonuçları `RegistrationOutcome` listesidir: `Registered`, `CaptchaRefused`, `Invalid`.

| Fonksiyon | Ne yapar |
|---|---|
| `RegisterAsync(email, password, firstName, lastName, captchaToken, ct)` | Captcha'dan sonra hesabı açtırır; adres doluysa ya da şifre kısaysa nedenlerini döner. |
| `FindAsync(userId)` | Hesabı, yoksa `null` döner; denetleyici kapıyı tanımasın diye buradadır. |
| `Capabilities()` | E-posta ve captcha bu kurulumda açık mı. |

### `identity-service/Element.Services.Identity.Core/Application/AccountExportService.cs`
Bir hesabın bu servisteki bütün verisini toplar.

| Fonksiyon | Ne yapar |
|---|---|
| `ExportAsync(userId)` | Hesap, başarılar, anahtarlar (yalnız maskeli gösterilir) ve webhook'ları `AccountExport` olarak döner; hesap yoksa `null`. |

### `identity-service/Element.Services.Identity.Core/Application/AccountAccess.cs`
Şifre olmadan hesap adına iş yapabilen her şey: açık oturumlar, API anahtarları ve siparişleri bir adrese göndermeyi sürdüren webhook'lar. Yeni şifre ve hesap silme üçünü de buradan kapatır.

| Fonksiyon | Ne yapar |
|---|---|
| `CutOffAsync(userId, now)` | Çağıranın işleminde bütün etkin anahtarları iptal eder, webhook'ları siler, bütün oturumları kapatır; gateway'in duyması gereken anahtar ve oturumları `ClosedAccess` olarak döner. |
| `TellGatewayAsync(closed)` | Onaydan sonra anahtarları ve oturumları gateway için işaretler. |

### `identity-service/Element.Services.Identity.Core/Application/AccountErasureService.cs`
Hesap silme ve diğer servislere duyurma. Sonuçlar `DeleteAccountOutcome` sayımıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `DeleteAsync(userId, password, typedConfirmation)` | Şifreyi işlemden önce karşılaştırır. Onay cümlesi ve şifre doğruysa tek işlemde her şeyi kapatır, silme kaydını ve duyuruyu ekler, hesabı siler; onaydan sonra gateway'e işaretler. Silinemezse işlem geri alınır, duyuru da gitmez. |
| `SendDueFollowUpsAsync(after, ct)` | Silinmesinin üzerinden `after` geçmiş en çok 50 kaydı ikinci kez duyurur, ikinci duyurusu 30 günden eski kayıtları siler; tek işlem. |

### `identity-service/Element.Services.Identity.Core/Application/ApiKeyService.cs`
API anahtarı üretme, listeleme, iptal ve doğrulama. Üretmenin sonuçları `IssueKeyOutcome` listesidir: `Issued`, `StaleSession`, `LimitReached`.

| Fonksiyon | Ne yapar |
|---|---|
| `IssueAsync(userId, sessionSecurityStamp, description, rateLimitTps)` | Hesabı kilitler, damgayı yeniden karşılaştırır, etkin anahtarları sayar, iptal edilmişlerden en yeni 20'si dışındakileri siler ve yeni anahtarı ekler. |
| `ListAsync(userId)` | Kullanıcının bütün anahtarlarını yeniden eskiye döner. |
| `RevokeAsync(userId, keyId)` | Kullanıcının anahtarını iptal eder ve onaydan sonra gateway'e işaretler; anahtar yoksa `false`. |
| `ValidateAsync(rawKey)` | Ham anahtarın özetiyle etkin kaydı her seferinde veritabanından arar; yoksa `null`. |

### `identity-service/Element.Services.Identity.Core/Application/WebhookService.cs`
Kullanıcının webhook kayıtları ve notification'ın gönderim listeleri. Eklemenin sonuçları `RegisterWebhookOutcome` listesidir.

| Fonksiyon | Ne yapar |
|---|---|
| `RegisterAsync(userId, sessionSecurityStamp, url, secret, events)` | Adres, sır ve olayları veritabanına sormadan denetler; hesabı kilitler, oturumun damgası hâlâ günceliyse 10 sınırını sayar ve aboneliği ekler. Değilse `StaleSession` döner. |
| `ListAsync(userId)` | Etkin abonelikleri yeniden eskiye döner. |
| `RemoveAsync(userId, subscriptionId)` | Aboneliği sırrıyla birlikte siler; yoksa `false`. |
| `PageForEventAsync(eventText, customerId, after, limit)` | Bir olayın abonelerinden bir sayfa. Olay adının yazımı (büyük harf, boşluk) fark etmez; `order.updated` müşteri verilmeden ve bilinmeyen bir ad her zaman boş liste döner; olay adı hiç verilmezse bütün etkin kayıtlar gelir. Sayfa boyu verilmezse 100, verilirse 1 ile 200 arasıdır. |

### `identity-service/Element.Services.Identity.Core/Application/LearningService.cs`
Cihazlar arası öğrenme ilerlemesi. Sonuçlar `MergeProgressOutcome` listesidir.

| Fonksiyon | Ne yapar |
|---|---|
| `ReadAsync(userId, ct)` | Kayıtlı ilerlemeyi döner. |
| `MergeAsync(userId, discoveries, lessons, ct)` | Değerler katalogdaysa hesabı kilitler, yeni başarıları ekler ve birleşmiş ilerlemeyi döner. |

### `identity-service/Element.Services.Identity.Core/Application/Ports/`
Kullanım durumlarının dışarıdan istediği her şey, küçük arayüzler olarak. Adaptörleri `Infrastructure` projesindedir (tablo: Tasarım ilkeleri).

| Kapı | Ne ister |
|---|---|
| `ITransactions` | Kullanım durumunun tek işlemi; onaylanmadan kapatılırsa geri alınır. |
| `IAccounts` | Hesabı bul, kilitle (`LockAsync`), aç, sil. |
| `IAccountPasswords` | Şifreyi işlemden önce karşılaştır (`CompareAheadAsync`), kilit altında değerlendir ve say, değiştir, sıfırla; bilinmeyen adres için boşa karşılaştır. |
| `IEmailConfirmation` | Doğrulama token'ı üret ve sına. |
| `ISessionRepository` | Oturumlar ve borç kalan işaretler. |
| `IApiKeyRepository`, `IWebhookRepository`, `ILearningRepository`, `IErasureRepository` | Kendi satırları. |
| `IDeletionAnnouncer` | Silmeyi çağıranın işlemi içinde duyur. |
| `IGatewayKeyCache` | Anahtarı ve oturumu gateway'in Redis'inde işaretle; hata fırlatma, yazılıp yazılmadığını söyle. |
| `IAccessTokens` | Oturum için imzalı erişim token'ı üret. |
| `IAccountMailer`, `IMailSlots` | Mail yolla ve gidip gitmediğini söyle; 2 dakikada bir hakkını al, mail gitmediyse geri ver. |
| `ICaptchaVerifier` | Captcha token'ını doğrula. |

### `identity-service/Element.Services.Identity.Core/DTOs/AuthDtos.cs`
İstek ve cevap kayıtları: `RegisterRequest`, `LoginRequest`, `AuthResponse` (token, e-posta, tam ad, kullanıcı kimliği, `ExpiresInSeconds`, `SessionExpiresAt`), `SessionResponse` (yenilemenin cevabı: kullanıcı kimliği, token ömrü, oturumun bitişi), `GenerateKeyRequest`, `ApiKeyResponseDto`, `ValidateKeyRequest`, `CreateWebhookRequest`, `WebhookResponseDto`. `CreateWebhookRequest` alanları tablo sütunlarıyla aynı sınırları taşır (adres 2048, en fazla 10 olay, sır 256 karakter); fazlası Postgres'ten `500` yerine `400` döner.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiKeyResponseDto.FromEntity(apiKey)` | Anahtar kaydını, özet içermeyen herkese açık cevap biçimine çevirir. |

### `identity-service/Element.Services.Identity.Core/Entities/SecretHash.cs`
Bu servisin verdiği bir sırrın (API anahtarı, yenileme token'ı) saklanan ve aranan tek biçimi: küçük harfli SHA-256. Özet bekleyen bir metoda sırrın kendisi yanlışlıkla verilemez.

| Fonksiyon | Ne yapar |
|---|---|
| `Of(secret)` | Ham sırrın özetini hesaplar. |
| `FromStored(value)` | Veritabanından okunan özeti sarar. |
| `Matches(other)` | İki özeti sabit sürede karşılaştırır. |

### `identity-service/Element.Services.Identity.Core/Entities/RefreshToken.cs`
Yenileme token'ı: `ele_rt_` + 32 baytın base64url hâli (50 karakter). İlk 16 bayt ailedir: rastgeledir ve oturum boyunca aynı kalır. Son 16 bayt her yenilemede değişir: girişte rastgeledir, sonra bir önceki token'dan hesaplanır. Böylece çok önce değiştirilmiş bir token bile hangi oturuma ait olduğunu söyler ve kaybolan bir cevaptaki token yeniden üretilebilir.

| Fonksiyon | Ne yapar |
|---|---|
| `NewFamily()` | Yeni bir oturumun ilk token'ını üretir. |
| `Next(key)` | Aynı aileden sıradaki token'ı üretir; aynı token ve aynı anahtarla sonuç hep aynıdır. |
| `Parse(value)` | Tarayıcının gönderdiği metni okur; biçimi uymuyorsa `null`, veritabanına hiç sorulmaz. |
| `ToString()` | Yalnız öneki yazar; token loga düşemez. |

### `identity-service/Element.Services.Identity.Core/Entities/RenewalKey.cs`
Sıradaki yenileme token'ını hesaplatan sunucu anahtarı. Yalnız bu iş için, kendi etiketiyle türetilir; başka hiçbir yerde kullanılmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `DerivedFrom(serverSecret)` | Bütün kopyaların paylaştığı sırdan 32 baytlık anahtarı türetir (HKDF-SHA256). |
| `Sign(rawToken)` | Token'ın HMAC-SHA256'sını döner; ilk 16 baytı sıradaki token'ın sırrı olur. |

### `identity-service/Element.Services.Identity.Core/Entities/UserSession.cs`
Bir web oturumu ve kuralları. Satır oturum açık olduğu sürece vardır; kapanan oturum silinir ve yerine `EndedSession` kalır. Yalnız özetler saklanır: şu anki token, bir önceki ve aile. Sabitler: `MaxOpenPerAccount` (20), `ReplacedTokenGrace` (10 sn).

| Fonksiyon | Ne yapar |
|---|---|
| `Start(userId, now, lifetimes)` | İlk token'ı ve oturumu döner; bitiş, boşta kalma süresiyle en uzun ömürden erken olanıdır. |
| `IsOpen(now)` | Bitiş zamanı geçmediyse `true` döner. |
| `Refresh(presented, now, lifetimes, key)` | Gelen token'ın ne ettiğine karar verir ve `RefreshOutcome` döner. Şu anki token'sa yenisiyle değiştirir ve bitişi ileri alır (en uzun ömrü aşmadan); son 10 saniyede değiştirilmişse oturuma dokunmadan aynı yeni token'ı söyler; daha eskiyse çalınmış sayar. |

### `identity-service/Element.Services.Identity.Core/Entities/RefreshOutcome.cs`
`UserSession.Refresh`'in dört sonucu: `Renewed(Next)`, `JustReplaced(Next)`, `Reused`, `Expired`. `JustReplaced`'ın token'ı yalnız bu kopya onu yeniden hesaplayamıyorsa (eski sürüm ya da başka sır) `null` olur.

### `identity-service/Element.Services.Identity.Core/Entities/SessionLifetimes.cs`
Oturumun iki süresi (`Idle`, `Longest`); pozitif olmayan süreyle oluşturulamaz.

### `identity-service/Element.Services.Identity.Core/Entities/EndedSession.cs`
Erken kapanan bir oturumun borç kaydı: gateway'in Redis'i işareti bir kez alana kadar durur. Oturumu kapatan işlemle birlikte yazılır; o ana kadar Redis'in kapalı olması ya da servisin çökmesi işareti kaybettiremez. Redis aldığı işareti kendisi kaybederse yeniden yazılmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `At(sessionId, endedAt)` | Kaydı oluşturur. |
| `NeedsMark(now, markLifetime)` | Oturumun bir erişim token'ı hâlâ gateway'den geçebilecek kadar yeniyse `true` döner. |

### `identity-service/Element.Services.Identity.Core/Entities/ApiKey.cs`
Bir API anahtarı ve kuralları: sahibi, özeti, maskeli görünümü, açıklaması, durumu ve saniyelik istek sınırı. Anahtar yalnızca `Issue` ile doğar ve `Revoke` ile kapanır, tekrar açılamaz. Sabitler: `MaxActivePerAccount` (20), `MaxRevokedKept` (20), `MinRateLimitTps`/`MaxRateLimitTps` (1/10).

| Fonksiyon | Ne yapar |
|---|---|
| `CanIssueAnother(activeKeyCount)` | Hesapta 20'den az etkin anahtar varsa `true` döner. |
| `Issue(userId, description, rateLimitTps, createdAt)` | `ele_live_` + 32 rastgele küçük harfli onaltılık karakterli ham anahtar üretir, hız sınırını 1-10 arasına sıkıştırır; ham anahtarı (bir kez gösterilir) ve özetiyle maskesini (`ele_live_abcd...1234`) taşıyan kaydı döner. |
| `Revoke()` | Anahtarı kalıcı olarak pasif yapar; iki kez çağrılması zararsızdır. |

### `identity-service/Element.Services.Identity.Core/Entities/WebhookUrl.cs`
Webhook gönderilebilecek adres.

| Fonksiyon | Ne yapar |
|---|---|
| `From(text)` | Boşlukları kırpar; mutlak `https`, kullanıcı bilgisi içermeyen, en az bir nokta içeren DNS adlı (IP ya da `localhost` değil) bir adresse döner, değilse `null`. Çözülen IP'leri bağlantı anında notification servisi ayrıca denetler. |

### `identity-service/Element.Services.Identity.Core/Entities/WebhookEvents.cs`
Bir webhook'un dinlediği olaylar: `price.updated`, `order.updated`.

| Fonksiyon | Ne yapar |
|---|---|
| `From(requested)` | İstenen adları kırpar, küçük harfe çevirir, tekrarları ve desteklenmeyenleri atar; geriye bir şey kalmazsa `null`. |
| `NameOf(text)` | Metnin kastettiği desteklenen olay adını, yoksa `null` döner. |

### `identity-service/Element.Services.Identity.Core/Entities/WebhookSubscription.cs`
Bir webhook aboneliği: sahibi, adresi, imza sırrı, virgülle ayrılmış olayları. Yalnızca `Create` ile doğar, bu yüzden saklanan her abonelikte geçerli adres, sır ve en az bir olay vardır. `MaxActivePerUser` 10'dur.

| Fonksiyon | Ne yapar |
|---|---|
| `CanAddAnother(activeCount)` | Hesapta 10'dan az etkin abonelik varsa `true` döner. |
| `Create(userId, url, secret, events, createdAt)` | Etkin aboneliği oluşturur; boş sır `ArgumentException` fırlatır. |
| `EventNames` | Olay metnini tek tek adlara ayırır. |

### `identity-service/Element.Services.Identity.Core/Entities/LearningCatalogue.cs`
Öğrenilebilecek her şey: keşfedilebilir bileşikler ve her dersin gerektirdiği keşifler.

| Fonksiyon | Ne yapar |
|---|---|
| `Knows(claimedDiscoveries, claimedLessons)` | Bütün değerler katalogdaysa ve listeler katalogdan uzun değilse `true` döner. |
| `RequirementsOf(lesson)` | Dersin gerektirdiği keşifleri döner. |

### `identity-service/Element.Services.Identity.Core/Entities/LearningProgress.cs`
Bir hesabın keşifleri ve dersleri; yalnızca büyür.

| Fonksiyon | Ne yapar |
|---|---|
| `FromAchievements(names)` | Saklanan adlardan (`discovery:h2o`, `lesson:…`) ilerlemeyi kurar. |
| `Merge(discoveries, lessons, catalogue)` | Yeni keşifleri ekler, sonra keşifleri tamamlanmış yeni dersleri ekler ve yeni başarıların adlarını döner. |

### `identity-service/Element.Services.Identity.Core/Entities/AccountErasure.cs`
Silinmiş bir hesabın duyuru kaydı: hesabın kimliği, silinme zamanı ve ikinci duyurunun zamanı. Kişiye ait başka hiçbir şey taşımaz. `KeptFor` (30 gün) bitmiş kaydın ne kadar tutulacağını söyler.

| Fonksiyon | Ne yapar |
|---|---|
| `IsConfirmedBy(typed)` | Kullanıcı `HESABIMI SİL` cümlesini harfi harfine yazdıysa `true` döner. |
| `For(userId, deletedAt)` | Kaydı oluşturur; zamanı mikrosaniyeye keser, çünkü PostgreSQL mikrosaniye saklar ve iki duyuru da bu satırdan aynı değeri taşımalıdır. |
| `MarkFollowUpSent(now)` | İkinci duyurunun kuyruğa yazıldığı zamanı kaydeder. |

### `identity-service/Element.Services.Identity.Core/Entities/AccountMail.cs`
Bir hesap maili (alıcı, konu, metin) ve nedeni (`AccountMailPurpose`). `QuietTime` (2 dakika) aynı nedenle ikinci mailin ne kadar bekleyeceğini söyler. `ToString` metni yazmaz, çünkü içindeki bağlantı bir sırdır.

### `identity-service/Element.Services.Identity.Core/Element.Services.Identity.Core.csproj`
Alan ve kullanım durumlarının projesi; bilerek hiçbir paket ya da proje referansı taşımaz.

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/ApplicationUser.cs`
Saklanan hesap: standart Identity kullanıcısına ad, soyad ve oluşturulma zamanı ekler.

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/IdentityAppDbContext.cs`
Identity tablolarına ek olarak `ApiKeys`, `UserSessions`, `EndedSessions`, `WebhookSubscriptions`, `AccountErasures` ve MassTransit inbox/outbox tablolarını tanımlayan EF Core bağlamı.

| Fonksiyon | Ne yapar |
|---|---|
| `ConfigureConventions(conventions)` | `SecretHash` tipini her yerde metin sütununa çevirir. |
| `OnModelCreating(builder)` | Alan uzunluklarını, benzersiz indeksleri (`KeyHash`, `TokenHash`, `FamilyHash`), hesapla birlikte silinme kuralını, ikinci duyurusu bekleyen satırların kısmi indeksini ve alan kurallarını tekrarlayan `CHECK` kısıtlarını tanımlar. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/EfTransactions.cs`
Kullanım durumlarının işlemi; READ COMMITTED.

| Fonksiyon | Ne yapar |
|---|---|
| `BeginAsync(ct)` | İşlem açar. Onay (`CommitAsync`) bekleyen değişiklikleri yazar ve işlemi bitirir. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/IdentityAccounts.cs`
ASP.NET Identity'nin üç kapının arkasındaki tek yüzü. Özet, kilit sayacı, damga ve token'lar kütüphanenin işidir; bu sınıf onlara satır kilidini ekler.

| Fonksiyon | Ne yapar |
|---|---|
| `LockAsync(userId)` | Hesap satırını `FOR UPDATE` ile kilitler ve o anki hâlini döner; daha önce okunmuş eski kopyayı bırakır. |
| `CreateAsync(account, password)` | Hesabı açar. Aynı anda gelen ikinci kaydın benzersiz indeks hatasını Identity'nin kendi `DuplicateEmail` yanıtına çevirir. |
| `CompareAheadAsync(userId, password)` | Karşılaştırmanın yavaş kısmını kilitten ve işlemden önce yapar, sonucu bu istek için aklında tutar; kilitli hesapta hiçbir şey yapmaz. Hatırlanan sonuç yalnız aynı şifre ve aynı özet için geçerlidir. |
| `CheckAsync(userId, password)` | Denemeyi kilit altında değerlendirir ve yanlışı kilit sayacına yazar; özet bu arada değiştiyse yeniden karşılaştırır. |
| `CompareWithNothing(password)` | Kimsenin olmayan bir özetle karşılaştırma yapar; bilinmeyen adres bilinenle aynı işi yaptırsın diye. |
| `ResetAsync(userId, resetToken, newPassword)` | Yeni şifreyi koyar, hata sayacını ve kilidi sıfırlar. |
| `FindAsync`, `FindByEmailAsync`, `DeleteAsync`, `ChangeAsync`, `NewResetTokenAsync`, `NewTokenAsync`, `ConfirmAsync` | Kapıların geri kalanı; her biri kütüphanenin tek bir çağrısıdır. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/SessionRepository.cs`
Oturumlar (`UserSessions`) ve borç kalan işaretler (`EndedSessions`).

| Fonksiyon | Ne yapar |
|---|---|
| `LockByTokenAsync(token)` | Oturumu şu anki, bir önceki ya da aile özetiyle bulur ve satırını kilitler. |
| `EndLongestUnusedAsync`, `EndByTokenAsync`, `EndByIdAsync`, `EndAllAsync` | `DELETE … RETURNING` ile oturumları kapatır; gerçekten silinen her oturum için aynı işlemde bir borç kaydı ekler. |
| `ListOwedMarksAsync(limit)` / `ForgetMarksAsync(sessionIds)` | Borç kayıtlarını eskiden yeniye okur ve siler. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/ApiKeyRepository.cs`
`ApiKeys` tablosu; etkin anahtarları sayar ve yükler, eski iptal kayıtlarını siler, özetle arar.

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/WebhookRepository.cs`
`WebhookSubscriptions` tablosu.

| Fonksiyon | Ne yapar |
|---|---|
| `RemoveAsync(userId, subscriptionId)` / `RemoveAllAsync(userId)` | Hesabın bir aboneliğini ya da hepsini, sırrıyla birlikte siler; başka hesabınkine dokunmaz. |
| `PageAsync(eventName, customerId, after, limit)` | Birincil anahtara göre sıralı bir sayfa; sonraki sayfa son kimlikten sonrasıdır. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/LearningRepository.cs`
Başarıları `AspNetUserTokens` tablosunda ayrı satırlar olarak tutar (`ElementLearning.v1`).

| Fonksiyon | Ne yapar |
|---|---|
| `AchievementsOfAsync(userId, ct)` | Hesabın bütün başarı adlarını okur. |
| `AddAsync(userId, achievements, ct)` | Yenileri tek `INSERT` ile ekler; zaten var olana dokunmaz. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/MailSlots.cs`
Son hesap mailinin zamanı (`AspNetUserTokens`, `ElementMail.v1`); veri indirmede yer almaz.

| Fonksiyon | Ne yapar |
|---|---|
| `TryClaimAsync(userId, purpose, now, unlessSentAfter)` | Tek atomik upsert: son mail yeterince eskiyse zamanı günceller ve `true` döner. |
| `GiveBackAsync(userId, purpose, claimedAt)` | Gitmeyen mailin hakkını siler; daha sonra alınmış bir hakka dokunmaz. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/ErasureRepository.cs`
`AccountErasures` tablosu ve duyuruyu outbox'a yazan `OutboxDeletionAnnouncer`.

| Fonksiyon | Ne yapar |
|---|---|
| `LockWithoutFollowUpAsync(deletedBefore, limit, ct)` | İkinci duyurusu bekleyen kayıtları kilitleyerek okur; başka kopyanın kilitlediklerini atlar (`SKIP LOCKED`). |
| `PurgeAsync(followedUpBefore, ct)` | Bitmiş eski kayıtları siler. |
| `OutboxDeletionAnnouncer.AnnounceAsync(erasure, ct)` | `UserDeletedEvent`'i çağıranın işlemi içinde outbox satırı olarak yazar. |

### `identity-service/Element.Services.Identity.Infrastructure/Persistence/Migrations/`
EF Core şema geçmişi (`InitialCreate`, `AddWebhookSubscriptions`, `AddAccountErasureAndOutbox`, `AddUserSessions`, `AddSessionFamiliesAndRules`) ve model anlık görüntüsü; servis açılışta uygular. Hepsi yalnız ekler, var olan satırlara dokunmaz. Sonuncusu `FamilyHash` sütununu, `EndedSessions` tablosunu ve `CHECK` kısıtlarını ekler; tablo kilidini 2 saniyede alamazsa vazgeçer ve açılış yeniden dener, yoksa bir yedeğin arkasında kimse giriş yapamazdı; kısıtlar elle `NOT VALID` yazılmıştır, eski satırlar taranmaz.

### `identity-service/Element.Services.Identity.Infrastructure/Services/AccountMailer.cs`
Hesap maillerini `Mail:*` ayarlarıyla SMTP üzerinden gönderir.

| Fonksiyon | Ne yapar |
|---|---|
| `Enabled` | `Mail:Host` ve `Mail:From` doluysa `true` döner. |
| `SendAsync(mail, ct)` | Maili gönderir (varsayılan port 587, SSL açık) ve en çok 10 sn bekler. Ayar yoksa hata fırlatır. Sunucu maili almazsa ya da yanıt vermezse `false` döner ve yalnız ret türünü loglar, çünkü sunucular ret cümlesinde alıcının adresini tekrarlar. |
| `SendInBackground(mail)` | Göndermeyi başlatıp hemen döner; hata yalnız uyarı olarak loglanır (ne bağlantı ne adres loga yazılır). |

### `identity-service/Element.Services.Identity.Infrastructure/Services/CaptchaVerifier.cs`
Kayıt ve girişte gönderilen captcha jetonunu Cloudflare Turnstile ile doğrulayan adaptör.

| Fonksiyon | Ne yapar |
|---|---|
| `TurnstileCaptchaVerifier.Enabled` | `CAPTCHA_SECRET_KEY` doluysa `true` döner. |
| `TurnstileCaptchaVerifier.VerifyAsync(token, ct)` | Kontrol kapalıysa hep `true`; açıksa boş jetonu reddeder, Cloudflare'e sorar ve yalnızca `success: true` cevabını kabul eder. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/RedisGatewayKeyCache.cs`
İptal edilen anahtarların ve kapanan oturumların işaretini gateway'in Redis'ine yazar. Redis yokken servis açılır; bağlanma ve yazma en çok 2 saniye bekler, bağlantı kopukken yazma hemen başarısız olur (`BacklogPolicy.FailFast`).

| Fonksiyon | Ne yapar |
|---|---|
| `MarkRevokedAsync(keyHashes)` | Her özet için `apikey:<özet>` anahtarına `revoked` değerini 5 dakikalığına yazar. Yazamazsa anahtar sayısıyla bir uyarı loglar (özetler loglanmaz) ve döner. |
| `MarkSessionsEndedAsync(sessionIds)` | Her oturum için `session:<kimlik>` anahtarına `ended` değerini `EndedMarkLifetime` boyunca (erişim token'ının ömrü artı bir buçuk dakika) yazar. Yazamazsa uyarı loglar ve `false` döner; borç kaydı durur. |
| `DisposeAsync()` | Açıldıysa Redis bağlantısını kapatır. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/TokenService.cs`
Oturumun erişim token'ını (imzalı JWT) üretir; güvenlik damgası talep adını da tanımlar. Varsayılan ömür `DefaultExpiryMinutes` (15).

| Fonksiyon | Ne yapar |
|---|---|
| `Lifetime` | `JwtSettings:ExpiryMinutes` ayarından okunan token ömrü. |
| `ReadAccessTokenLifetime(configuration)` | Ayarı kültürden bağımsız okur; yoksa 15 dakika döner. Gateway işaretinin süresi de buna göre hesaplanır. |
| `Issue(account, sessionId)` | Kullanıcı kimliği, e-posta, ad, soyad, güvenlik damgası ve `session_id` ile HMAC-SHA256 imzalı bir JWT üretir. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/WebSessionOptions.cs`
`Session` ayar bölümü: `IdleDays` (14), `LongestDays` (90), `EndedMarkRetryEvery` (10 sn).

### `identity-service/Element.Services.Identity.Infrastructure/Services/PeriodicJob.cs`
Arka plan işlerinin ortak gövdesi: her turda yeni bir kapsam açar ve bir kullanım durumunu çağırır. Hata alan tur loglanır, bir sonraki turda yeniden denenir.

| Fonksiyon | Ne yapar |
|---|---|
| `RunAsync(service, ct)` | Alt sınıfın yazdığı tek tur. |
| `ExecuteAsync(stoppingToken)` / `RunOnceAsync(stoppingToken)` | Servis durana kadar aralıklarla turu çalıştırır; hatayı yakalar. |

### `identity-service/Element.Services.Identity.Infrastructure/Services/EndedSessionMarkJob.cs`
`Session:EndedMarkRetryEvery` aralığıyla `SessionService.MarkOwedAsync` çağırır: kapanan oturum, Redis o an kapalı olsa ya da servis tam o sırada dursa bile sonradan gateway'e bildirilir.

### `identity-service/Element.Services.Identity.Infrastructure/Services/AccountErasureFollowUp.cs`
`AccountErasure:CheckEvery` aralığıyla zamanı gelen ikinci duyuruları yazdırır. Ayarları aynı dosyadaki `AccountErasureOptions`'tır (`FollowUpAfter` 30 dk, `CheckEvery` 1 dk).

### `identity-service/Element.Services.Identity.Infrastructure/Services/LearningCatalogueFile.cs`
Öğrenme kataloğunu uygulamanın yanındaki `Data/known-compounds.json` ve `Data/lessons.json` dosyalarından okur. `science-service/Data/scientific-compounds.json` bilim API'sinin kataloğudur, burada ikinci bir izin listesi değildir.

| Fonksiyon | Ne yapar |
|---|---|
| `Load()` | İki dosyayı `LearningCatalogue` olarak yükler; dosya eksik ya da bozuksa hata fırlatır. |

### `identity-service/Element.Services.Identity.Infrastructure/Element.Services.Identity.Infrastructure.csproj`
ASP.NET Identity EF Core, Npgsql, JWT, MassTransit (EF Core outbox) ve StackExchange.Redis paketlerini ve `shared-lib` referansını içeren altyapı projesi.

Veri dosyaları: öğrenme izin listesi olarak `web-app/src/data/known-compounds.json` ve `web-app/src/data/lessons.json` kullanılır (derlemede kopyalanır); identity içinde başka büyük veri dosyası yoktur.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | `appsettings.json`'daki yerel PostgreSQL (`element_identity_db`) | Veritabanı bağlantısı; sağlık kontrolünde de kullanılır. Docker'da `Maximum Pool Size=20` taşır; `Timeout=5` ve `Command Timeout=4` ise kapanan ya da donan bir veritabanında çağıranın saniyeler içinde 503 almasını sağlar. |
| `JwtSettings__Secret` | yok (yalnızca Development'ta `appsettings.Development.json`'daki geliştirme değeri); hiç yoksa servis açılmaz | JWT imzalama ve doğrulama anahtarı; yenileme token'larının anahtarı da bundan türetilir. Gateway de aynı değerle doğrular; ikisine aynı `JWT_SECRET` verilmelidir. |
| `JwtSettings__Issuer` | `ElementGateway` | JWT yayıncısı. |
| `JwtSettings__Audience` | `ElementMicroservices` | JWT hedef kitlesi. |
| `JwtSettings__ExpiryMinutes` | `15` | Erişim token'ının ve çerezinin ömrü (dakika). |
| `Session__IdleDays` | `14` | Yenilenmeyen web oturumunun kapanacağı gün sayısı. Pozitif olmayan bir `Session` değeriyle servis açılmaz. |
| `Session__LongestDays` | `90` | Bir web oturumunun girişten sonra en çok kaç gün sürebileceği. |
| `Session__EndedMarkRetryEvery` | `00:00:10` | Kapanan ama gateway'e henüz bildirilememiş oturumlara ne sıklıkla bakılacağı. |
| `INTERNAL_API_KEY` | boş (yalnızca Development'ta `appsettings.Development.json`'daki geliştirme değeri) | İç uçlara (`/api/v1/internal/...`) erişim için beklenen ortak anahtar; boşsa iç uçlar herkesi `403` ile reddeder. |
| `PUBLIC_WEB_ORIGIN` | `http://localhost:5173` (Docker'da `http://localhost:3000`) | Şifre yenileme ve doğrulama e-postalarındaki bağlantıların web adresi; https ise oturum çerezleri `Secure` olur. |
| `DataProtection__KeyPath` | boş (Docker'da `/app/keys`) | Doluysa e-posta token'larını imzalayan anahtarlar bu klasörde kalıcı tutulur. |
| `Mail__Host` | boş | SMTP sunucusu; boşsa e-posta özellikleri kapalıdır. |
| `Mail__Port` | `587` | SMTP portu. Bağlantı STARTTLS ile şifrelenir; baştan TLS isteyen 465 portu desteklenmez. |
| `Mail__From` | boş | Gönderen adresi; boşsa e-posta özellikleri kapalıdır. |
| `Mail__Username` | boş | SMTP kullanıcı adı. |
| `Mail__Password` | boş | SMTP şifresi. |
| `Mail__EnableSsl` | `true` | STARTTLS kullanılsın mı. Sunucunun sertifikası güvenilir değilse mail gitmez. |
| `CAPTCHA_SECRET_KEY` | boş | Cloudflare Turnstile gizli anahtarı; boşsa captcha kontrolü kapalıdır. |
| `RabbitMQ__Host` | `localhost` (Docker'da `rabbitmq`) | Hesap silme duyurusunun gönderildiği RabbitMQ sunucusu. Ulaşılamazsa servis yine çalışır; duyurular outbox'ta bekler. |
| `RabbitMQ__Port` | `5672` | RabbitMQ portu. |
| `RabbitMQ__Username` | `guest` | RabbitMQ kullanıcı adı. |
| `RabbitMQ__Password` | `<yerel-varsayılan>` | RabbitMQ parolası. |
| `RedisConnection` | `localhost:6379` (Docker'da `redis:6379`) | Gateway'in kullandığı Redis. İptal edilen API anahtarının ve kapanan oturumun işareti buraya yazılır. Ulaşılamazsa servis yine çalışır ve iptal başarılı olur; anahtar gateway'de en çok 30 saniye daha kabul edilir, oturum işareti ise Redis dönünce yazılır. |
| `AccountErasure__FollowUpAfter` | `00:30:00` | Silmeden ne kadar sonra ikinci duyurunun yapılacağı. En uzun saga süresinden (7 dk) ve sipariş servisinin beklediği 10 dakikadan uzun olmalıdır. |
| `AccountErasure__CheckEvery` | `00:01:00` | İkinci duyurusu gelen silmelere ne sıklıkla bakılacağı. |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Development` Swagger'ı açar; `Production` geliştirme sırlarıyla açılışı reddeden kontrolü çalıştırır. |

## Testler

Birim testleri (`deploy/tests/Element.Services.UnitTests/Identity/`) veritabanı, Redis ve ağ istemez. İki türdür.

Alan kuralları:

- `UserSessionTests.cs`: oturumun açılışı, iki süre sınırı, yenilemenin token'ı değiştirip bitişi ileri alması ama en uzun ömrü aşmaması; değiştirilmiş token'ın 10 saniye boyunca aynı yeni token'la cevaplanması, sonra hırsızlık sayılması; başka anahtarla değiştirilmiş token için token uydurulmaması; iki yenileme önceki token'ın hemen hırsızlık sayılması; borç kaydının ne kadar süre gerekli olduğu.
- `RefreshTokenTests.cs`: token'ın biçimi, ailenin yenilemede aynı kalması, sıradaki token'ın aynı sırrı paylaşan her kopyada aynı çıkması ve anahtar olmadan bulunamaması, türetmenin bilinen bir örnekle sabitlenmesi, biçime uymayan metnin reddi, token'ın `ToString` ile yazılmaması.
- `SecretHashTests.cs`: özetin küçük harfli SHA-256 olması ve saklanan özetle eşleşmesi.
- `ApiKeyTests.cs`: anahtar biçimi (`ele_live_` + 32 küçük harfli onaltılık karakter), maskeleme, iki anahtarın aynı çıkmaması, hız sınırının 1-10 arasına sıkıştırılması, iptalin kalıcı olması, 20 etkin anahtar sınırı.
- `WebhookUrlTests.cs`: herkese açık HTTPS DNS adlarının (port, sorgu ve IDN dahil) kabulü; boş, göreli, `http`/`ftp`, `kullanıcı:şifre`, `localhost` türevleri, Docker servis adı, geçersiz DNS adı, IPv4 (ondalık, onaltılık ve özel noktalı yazımlar dahil), özel ağ, bulut meta veri adresi ve IPv6 hedeflerinin reddi.
- `WebhookSubscriptionTests.cs`: olay adlarının normalleştirilmesi ve bilinmeyenlerin atılması, 10 abonelik sınırı, sırsız aboneliğin reddi.
- `LearningProgressTests.cs`: birleştirmenin yalnız eklemesi, dersin keşifleri tamamlanınca sayılması, katalog dışı değerlerin tanınmaması.
- `AccountErasureTests.cs`: onay cümlesinin harfi harfine istenmesi, ikinci duyurunun yazılana kadar borç kalması, silinme zamanının mikrosaniyeye kesilmesi.

Kullanım durumları; kapılar `IdentityWorld.cs` içindeki bellek içi sürümlerdir. Bu sürümler hangi adımın hangi sırayla yapıldığını yazar, hesaba bağlı bir yazımın kilitsiz, şifre karşılaştırmasının ise işlem içinde yapılmasına izin vermez:

- `SignInServiceTests.cs`: yanlış denemenin onaylanıp sayılması, kilitli hesapta doğru şifrenin de reddi, bilinmeyen adresin bir karşılaştırmaya mal olması, beklerken silinen hesabın oturum alamaması, 21. girişin en eskiyi kapatması.
- `SessionServiceTests.cs`: yenileme, aynı token'la tekrarın aynı cevabı alması, her ikinci cevabı kaybeden tarayıcının açık kalması, çıkış, jetonun kabulü, yazılamayan işaretin borç kalması ve Redis dönünce yazılması.
- `PasswordServiceTests.cs`, `EmailVerificationServiceTests.cs`: her şeyin tek işlemde kapanması ve gateway'e onaydan sonra söylenmesi, kilit, 2 dakikada bir mail, bilinmeyen adres ile bozuk bağlantının aynı ret olması.
- `AccountErasureServiceTests.cs`: duyurunun işlemin içinde olması, başarısız silmenin geri alınması, ikinci duyurunun zamanı.
- `AccountServiceTests.cs`, `ApiKeyServiceTests.cs`, `WebhookServiceTests.cs`, `LearningServiceTests.cs`: kayıt ve veri indirme; anahtar sınırı, eski oturuma anahtar verilmemesi, iptal; webhook sınırı, eski oturuma webhook verilmemesi ve hangi müşteriye ne listelendiği; öğrenme birleştirme.
- `IdentityArchitectureTests.cs`: `Core`'un hiçbir pakete bağlı olmaması, alanın kullanım durumlarını ve HTTP gövdelerini tanımaması, sistem saatinin okunmaması, denetleyicilerin yalnız kullanım durumu çağırması, varlık alanlarının dışarıdan yazılamaması.

Adaptörler: `TokenServiceTests.cs` (JWT'nin talepleri ve ömrü), `RedisGatewayKeyCacheTests.cs` (Redis yokken beklemeden dönme ve özet içermeyen uyarı), `CaptchaVerifierTests.cs` (sahte HTTP ile Turnstile cevapları), `AccountMailerTests.cs` (alıcıyı reddeden ve hiç olmayan SMTP sunucusu; adresin loga geçmemesi). `deploy/tests/Element.Services.UnitTests/Shared/WebSessionTests.cs` çerez adlarını, yollarını ve gateway işaretinin süresini sabitler.

Entegrasyon testleri (`deploy/tests/Element.Services.IntegrationTests/`) Docker ister; gerçek PostgreSQL, RabbitMQ ve Redis konteynerleri açılır. Servisi `Infrastructure/IdentityApp.cs` başlatır.

- `IdentityConcurrencyIntegrationTests.cs`: aynı anda gelen istekler. Yanlış şifreler tek tek sayılır; girişler 20 oturumu aşmaz; şifre değişirken eski şifreyle giriş oturum, eski oturumla istek anahtar ya da webhook bırakmaz; şifre, hesap kilitlenmeden önce ve yalnız bir kez karşılaştırılır; aynı adres bir hesap olur; silinen hesabı bekleyen istekler `500` değil ret alır; iki silme bir kez duyurulur; aynı anda istenen sıfırlama bağlantıları tek mail olur; kilitlenen hesap, istek onu daha önce okumuş olsa bile o anki hâliyle görülür; başka kopyanın duyurduğu ve vakti gelmemiş kayıt atlanır; bir hesaba karışık yüklenmede hiçbir istek `500` ya da kilitlenme görmez.
- `IdentitySecurityIntegrationTests.cs`: bilinmeyen adresin cevabı ve iş yükü, başkasının anahtarının iptal edilememesi, webhook'unun silinememesi ve oturumunun kullanılamaması, yalnız HS256 imzalı jetonun kabulü, yeni şifrenin hesabın webhook'larını silmesi, iç uçların tam anahtar istemesi (yoksa `403`; müşterinin geçersiz anahtarı `401`), sipariş webhook'larının başka müşteriye listelenmemesi, ham anahtarın `no-store` ile dönmesi, Redis kapalıyken kapanan oturumun sonradan işaretlenmesi, hiçbir log satırında şifre, token, anahtar ya da imza sırrı olmaması.
- `IdentityDatabaseIntegrationTests.cs`: `CHECK` kısıtlarının her birinin geçersiz satırı reddetmesi, eski şemadaki bir veritabanının yerinde yükselmesi ve anahtarlarıyla oturumlarının çalışmaya devam etmesi, migrasyonların modelle aynı olması.
- `IdentityServiceIntegrationTests.cs`: kayıt → giriş → anahtar → iç uçla doğrulama ve webhook akışı, eşzamanlı 11 webhook'tan birinin `409` alması, iç listenin sayfa sayfa gezilmesi, hata gövdelerinin biçimi.
- `LearningIntegrationTests.cs`: iki cihazdan eşzamanlı ilerleme, 5. hatada kilit ve `429`, silme ve şifre değiştirmenin aynı kilidi paylaşması, e-posta bağlantılarının tek kullanımlık olması, veri indirmenin sır içermemesi, eşzamanlı anahtar üretiminde 20 sınırı, iptal geçmişinin 20 kayıtla sınırlanması.
- `WebSessionIntegrationTests.cs`: çerezlerin nitelikleri, yenileme, cevabı kaybolan ve aynı anda gelen yenilemeler, eski sürümle yan yana çalışma, çalınmış token (hırsız kaç kez yenilemiş olursa olsun), 14 ve 90 günlük sınırlar, çıkış, yeni şifre, 21. giriş; gateway önünde korumalı rotaların bir sonraki istekte kapanması ve başka siteden gelen isteğin `403` alması.
- `IdentityAccountErasureIntegrationTests.cs`: duyurunun broker'a iki kez ulaşması, gerçek sipariş ve kargo servislerinin satırlarının silinmesi (order-service'in 10 dakikalık bekleyişi, notun zamanı geriye çekilerek atlanır), reddedilen silmenin hiçbir şey duyurmaması, broker yokken servisin çalışması. Her testin süre sınırı 3 dakikadır; bozuk bir outbox testi bekletmez, kırar.
- `GatewayApiKeyIntegrationTests.cs`: iptal edilen anahtarın gateway'de ilk istekte `401` alması, başka anahtarların etkilenmemesi; iç anahtarı yanlış olan gateway'in müşteriye "anahtarın geçersiz" değil `503` demesi.

Komutlar (depo kökünden):

```powershell
# Birim testleri (kimlik testleri dahil tümü)
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "Category!=Integration"

# Yalnızca kimlik birim testleri
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Element.Services.UnitTests.Identity"

# Kimlik entegrasyon testleri (Docker açık olmalı)
dotnet test deploy/tests/Element.Services.IntegrationTests --filter "FullyQualifiedName~IntegrationTests.Identity|FullyQualifiedName~WebSessionIntegrationTests|FullyQualifiedName~LearningIntegrationTests|FullyQualifiedName~GatewayApiKeyIntegrationTests"
```
