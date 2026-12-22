# API kapısı (gateway-service)

> Dışarıdan gelen her HTTP isteği bu kapıdan girer. Kapı hız sınırı uygular, başka siteden gelen değişiklik isteklerini durdurur, gerekiyorsa API anahtarını ya da web oturumunun çerezini doğrular ve isteği doğru servise yönlendirir.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10, ASP.NET Core, YARP 2.3 (ters vekil), StackExchange.Redis, Serilog |
| Port | Docker'da `5000` (konteyner içi `8080`); `dotnet run` ile `5010` |
| Klasör | `gateway-service/` |
| Veri | Veritabanı yok. Redis: API anahtarı ve oturumlu hesap başına saniyelik istek sayacı, doğrulanmış anahtarın 30 saniyelik kaydı, kapanmış oturumların işareti |
| Mesajlaşma | yok |

## Ne işe yarar?

Tarayıcı, web uygulaması ve API anahtarlı istemciler arka plandaki servislere doğrudan gitmez, bu kapı üzerinden konuşur. Kapı element, sipariş ya da cüzdan hakkında bir şey bilmez. Yalnız isteğin yoluna bakar ve `appsettings.json` içindeki YARP rotalarına göre isteği doğru kümeye (identity, catalog, compound, order, wallet, inventory, shipment) iletir.

Kestrel 1 MB'tan büyük istek gövdelerini (Caddy ile aynı sınır) kapıya girmeden reddeder ve yanıtlara `Server` başlığı eklemez. Bir istek şu sırayla ilerler:

1. `CorrelationIdMiddleware` isteğe bir `X-Request-Id` verir. İstemci kendisi gönderdiyse onu korur.
2. İstek loglanır ve genel hata yakalayıcıdan geçer.
3. CORS kuralları ve IP başına hız sınırı uygulanır. Kayıt, şifre sıfırlama ve doğrulama e-postası POST'ları birlikte 5/dk, diğer auth POST'ları 15/dk, geri kalan her şey (oturum yenileme ve çıkış dahil) 60/10 sn hakka sahiptir. Canlı fiyat akışı (`GET /api/v1/market/stream`) dakikalarca açık kalan tek yanıttır, bu yüzden ayrıca açıkken sayılır: bir IP aynı anda en çok 20 akış tutabilir, akış kapanınca yeri boşalır.
4. `CrossOriginGuardMiddleware` GET, HEAD ve OPTIONS dışındaki istekleri kaynağına göre süzer (ADR 0009). `Sec-Fetch-Site` başka bir site diyorsa ya da `Origin` CORS izin listesinde değilse `403` döner. Tarayıcıdan geldiğini gösteren iki başlığı da taşımayan istek, oturum çerezi getiriyorsa yine `403` alır; çerezsiz gelen betik ve sunucu istekleri (API anahtarıyla) etkilenmez.
5. `ApiKeyValidationMiddleware` her rotada istemcinin gönderdiği `X-User-Id` ve `INTERNAL_API_KEY` başlıklarını siler. Arka servisler bu başlıkları kapının koyduğunu varsayarak güvenir, bu yüzden istemci bunları hiçbir yoldan gönderemez.
6. Rota `RequireApiKey: "true"` olarak işaretliyse `ApiKeyValidationMiddleware` iki kimlikten birini ister. `X-API-Key` geldiyse (ikisi birden gelirse anahtar geçerlidir) anahtarın biçimini denetler, sahibini bulur ve Redis'te anahtar başına saniyelik kotayı sayar; sahibi önce Redis'teki kayıttan okur, kayıt yoksa identity servisine sorar ve olumlu cevabı 30 saniyeliğine Redis'e yazar. Anahtar yoksa web oturumunun erişim çerezine (`element_session`) bakar: JWT'yi kendisi doğrular, Redis'te oturumun kapandı işaretini arar ve hesap başına saniyede 10 isteği sayar. Başarılı olursa isteğe `X-User-Id` ve `INTERNAL_API_KEY` başlıklarını ekleyip YARP'a bırakır.
7. Rota `ForwardSession: "true"` olarak işaretliyse (identity'nin hesap, API anahtarı ve webhook rotaları) erişim çerezini identity'ye `Authorization: Bearer` olarak iletir; istemci kendi `Authorization` başlığını gönderdiyse ona dokunmaz. Bunun dışındaki rotalarda `Cookie` başlığı arka servise hiç gitmez.

Gerçek istemci IP'si yalnız güvenilen bir vekil (loopback, Docker özel ağı ya da `TRUSTED_PROXY_CIDRS` içindeki adresler) arkasından gelindiğinde `X-Forwarded-For` başlığından okunur. Böylece doğrudan gelen bir istemci sahte başlıkla hız sınırını atlatamaz.

Anahtar kaydı (ADR 0007): doğrulanan anahtar Redis'te `apikey:<SHA-256 özeti>` altında sahibi ve saniyelik kotasıyla 30 saniye durur; bu sürede identity'ye sorulmaz, yani identity yeniden başlarken son 30 saniyede kullanılmış anahtarlar çalışmaya devam eder. Bir anahtar iptal edildiğinde, hesabın şifresi değiştiğinde ya da hesap silindiğinde identity aynı kaydın üzerine `revoked` yazar (5 dakika kalır) ve kapı o anahtarı identity'ye sormadan `401` ile reddeder. Kapı kaydı yalnız boş yere yazar (`SET NX`), bu yüzden iptal sırasında yolda olan bir doğrulama anahtarı geri getiremez. Tanınmayan anahtar kaydedilmez. Sonuç: iptal eskisi gibi bir sonraki istekte geçerlidir; identity işareti yazamadıysa (Redis'e ulaşamadı) anahtar en çok 30 saniye daha çalışır.

Web oturumu (ADR 0009): identity girişte iki httpOnly çerez kurar; kapı erişim token'ını identity ile paylaştığı `JwtSettings:Secret` ile kendisi doğrular (imza, yayıncı, hedef kitle, süre, `sub` ve `session_id`). Bir oturum çıkışla, şifre değişimi ya da sıfırlamasıyla veya hesap silinerek kapanınca identity Redis'e `session:<oturum kimliği>` altında `ended` yazar (erişim token'ının ömrü artı bir buçuk dakika kalır) ve kapı o token'ı süresi dolmadan da reddeder. Redis yoksa çerezli istek `429` alır (kapalı başarısızlık).

Kapının yapmadığı işler: token vermez ve yenilemez, bunu identity yapar. Korumalı rotalarda `Authorization: Bearer` başlığını kimlik olarak kabul etmez. Yanıtları önbelleğe almaz. Tanımadığı ya da iptal edilmiş bir anahtarı hatırlamaz. Ödeme ve kargo kuyruklarına HTTP yolu açmaz. `/api/v2/coverage` gibi birden fazla servisten veri toplayan uçlar sunmaz.

## Uç noktalar

Kapının kendi uçları ile YARP üzerinden yönlendirdiği yollar aşağıdadır. `/**` yolun altındaki her şeyi (yolun kendisi dahil) kapsar. Tüm yollar IP başına hız sınırına tabidir.

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/info` | Herkese açık | Kapının adını, sürümünü, ortamını ve örnek bağlantıları döndürür. |
| GET | `/health/live` | Herkese açık | Süreç ayakta mı diye bakar; hiçbir bağımlılığı denetlemez. |
| GET | `/health/ready` | Herkese açık | Redis bağlantısını da (3 sn zaman aşımıyla) denetleyerek hazır olup olmadığını söyler (Redis yavaşsa ya da yoksa `Degraded`). |
| GET | `/health` | Herkese açık | `/health/ready` ile aynı yanıt. |
| Tümü | `/api/v1` | Herkese açık | Catalog servisinin API bilgi ucuna gider. |
| Tümü | `/api/v1/auth/**` | Herkese açık (identity kendi içinde JWT ister; oturum çerezi Bearer olarak iletilir) | Kayıt, giriş, oturum yenileme ve çıkış, hesap işlemleri için identity servisine gider. |
| Tümü | `/api/v1/api-keys`, `/api/v1/api-keys/**` | Oturum çerezi ya da JWT (identity denetler) | API anahtarı oluşturma, listeleme ve iptal için identity servisine gider. |
| Tümü | `/api/v1/webhooks`, `/api/v1/webhooks/**` | Oturum çerezi ya da JWT (identity denetler) | Webhook kayıtları için identity servisine gider. |
| Tümü | `/api/v1/elements/{symbol}/history` | API anahtarı | Bir elementin fiyat geçmişi için catalog servisine gider. |
| GET | `/api/v1/elements/{symbol}/ticker` | Herkese açık | Bir elementin anlık fiyat özeti için catalog servisine gider. |
| GET | `/api/v1/elements/{symbol}/compounds` | Herkese açık | Elementi içeren bileşikler için compound servisine gider (catalog rotasından önce eşleşir). |
| POST, PUT, DELETE | `/api/v1/elements/**` | API anahtarı | Element yazma işlemleri için catalog servisine gider. |
| GET | `/api/v1/elements/**` | Herkese açık | Element okuma işlemleri için catalog servisine gider. |
| GET, OPTIONS | `/api/v2/elements/**` | Herkese açık (her kökene açık CORS) | Bilimsel element kataloğu için catalog servisine gider. |
| GET, OPTIONS | `/api/v2/compounds/**` | Herkese açık (her kökene açık CORS) | Bilimsel bileşik kataloğu için compound servisine gider. |
| Tümü | `/api/v1/categories/**` | Herkese açık | Element kategorileri için catalog servisine gider. |
| Tümü | `/api/v1/statistics`, `/api/v1/statistics/**` | Herkese açık | Piyasa istatistikleri için catalog servisine gider. |
| Tümü | `/api/v1/market/**` | Herkese açık | Piyasa verileri için catalog servisine gider. |
| GET | `/api/v1/compounds`, `/api/v1/compounds/**` | Herkese açık | Ürün bileşikleri için compound servisine gider. |
| Tümü | `/api/v1/orders/**` | API anahtarı ya da oturum çerezi | Sipariş verme ve sorgulama için order servisine gider. |
| Tümü | `/api/v1/me/**` | API anahtarı ya da oturum çerezi | Kullanıcının cüzdanı, varlıkları ve kredi hareketleri (`/me/ledger`) için wallet servisine gider. |
| Tümü | `/api/v1/desk/**` | API anahtarı ya da oturum çerezi | Masa (desk) alım-satım işlemleri için wallet servisine gider. |
| Tümü | `/api/v1/stock`, `/api/v1/stock/**` | Herkese açık | Stok sorguları için inventory servisine gider: yalın yol rafın tamamını, `/{symbol}` tek sembolü döner (ikisi de aynı `stock-route` kuralıyla eşleşir). |
| Tümü | `/api/v1/shipments/track/**` | API anahtarı | Kargo takibi için shipment servisine gider. |
| GET | `/api/v1/status/messages` | Herkese açık | Park kuyruklarında bekleyen mesajların toplamı için notification servisine gider; mesaj bekliyorsa ya da broker'a sorulamıyorsa `503`. Yalnız GET yönlendirilir. |
| Tümü | `/swagger`, `/swagger/**` | Herkese açık | Catalog servisinin OpenAPI sayfasına gider. |

Hata yanıtları:

- İstek gövdesi 1 MB'ı aşarsa `413`.
- Hız sınırı aşılınca `429` ve önbelleğe alınmayan JSON problem gövdesi döner. Açık v2 rotalarında tarayıcılar hem `ETag` hem de `Retry-After` başlığını okuyabilir. Bir IP'nin 21. açık canlı fiyat akışı da `429` alır (bu durumda `Retry-After` yoktur; bir akış kapanınca yer açılır).
- Başka siteden gelen ya da kaynağı belli olmayan çerezli bir değişiklik isteği `403` (`Cross-Origin Request Refused`).
- Ne API anahtarı ne geçerli bir oturum çerezi varsa `401`; anahtarın biçimi bozuksa `400`, identity anahtarı tanımıyorsa ya da anahtar iptal edilmiş olarak işaretliyse `401`. Süresi dolmuş, imzası tutmayan ya da kapandı işaretli oturum çerezi de `401` alır (`Session expired. Sign in again.`).
- identity'ye ulaşılamıyorsa ve anahtar son 30 saniyede doğrulanmamışsa `503`.
- Anahtarın ya da oturumlu hesabın saniyelik kotası dolduysa ya da Redis yoksa `429`.

## Kod haritası

### `gateway-service/Program.cs`
Uygulamanın giriş noktası: servisleri (Redis, YARP, sağlık kontrolü, hız sınırı, CORS, sıkıştırma) kaydeder ve ara katman sırasını kurar.

| Fonksiyon | Ne yapar |
|---|---|
| (üst düzey başlangıç kodu) | Kestrel'e 1 MB gövde sınırı koyar ve `Server` başlığını kapatır, loglamayı açar, Redis/YARP/CORS/hız sınırını (`RateLimitPolicy.CreateLimiter`) kaydeder (Redis sağlık kontrolü 3 sn zaman aşımlı), `JwtSettings:Secret` yoksa başlamayı reddeder, `SessionTokenReader` ile CORS kökenlerinden kurulan `TrustedOrigins`'i kaydeder, ara katmanları doğru sırayla dizer (hız sınırı, `CrossOriginGuardMiddleware`, `ApiKeyValidationMiddleware`) ve kapıyı çalıştırır; beklenmeyen çöküşte çıkış kodunu 1 yapar. |
| `ResolveCorsOrigins(configuration)` | `Cors:AllowedOrigins` listesini (yoksa yerel geliştirme kökenlerini) okur ve `PUBLIC_WEB_ORIGIN` tanımlıysa onu da ekler. |
| `RateLimitPolicy.WriteRejectionAsync(rejection, cancellationToken)` | (`RateLimitPolicy.cs` içinde) Hız sınırı aşıldığında 429 için `Retry-After` başlığını (pencerenin açılmasına kalan saniye) ve JSON problem gövdesini yazar; kayıt (`register`) denemelerine ve canlı fiyat akışına özel birer mesaj gösterir (akış mesajı panoyu okumayı önerir). |
| `Program` (partial sınıf) | Entegrasyon testlerinin kapıyı `WebApplicationFactory` ile ayağa kaldırabilmesi için giriş sınıfını açık (public) yapar. |

### `gateway-service/RateLimitPolicy.cs`
IP başına sabit pencereli kotaların sayılarını, hangi isteğin hangi kotaya düştüğünü ve açık canlı akış sınırını tanımlar.

| Fonksiyon | Ne yapar |
|---|---|
| `CreateLimiter()` | Kapının sınırlayıcısını kurar: her istek IP'sinin penceresinden geçer, canlı akış isteği ayrıca IP'sinin akış yerlerinden birini alır. İki sınırlayıcı zincirlenir; yer, akışın yanıtı bitince geri verilir. |
| `Resolve(context)` | İsteğin istemci IP'sine, yöntemine ve yoluna bakarak kota anahtarını, izin sayısını ve pencere süresini seçer. |
| `ResolveStream(context)` | Canlı akış isteği için IP'nin eşzamanlılık kotasını (`stream:<ip>`, `StreamConnectionsPerIp` = 20, kuyruk yok) döner; diğer istekler için sınır yoktur. Sayı bilerek geniştir: bir ofis ya da kampüs tek adresten çıkar ve reddedilen sayfa yoklamayla çalışmaya devam eder. |
| `IsStreamRequest(request)` | İstek `GET /api/v1/market/stream` (`StreamPath`) ise true döner. |
| `IsSignUpRequest(request)` | İstek yalnızca `POST /api/v1/auth/register` ise true döner; özel 429 mesajını seçmek için kullanılır. |
| `IsRegisterBucketRequest(request)` | İstek `POST /api/v1/auth/register`, `/api/v1/auth/password/forgot` ya da `/api/v1/auth/email/send-verification` ise true döner; hesap açan ya da e-posta gönderen bu uçlar aynı sıkı (5/dk) kotayı paylaşır. |
| `IsPost(request)` | İsteğin POST olup olmadığını söyler. |
| `SessionPathPrefix` (sabit) | `/api/v1/auth/session`: altındaki yenileme ve çıkış istekleri giriş kotasına değil genel kotaya düşer, birçok sekmenin yenilemesi kimseyi kilitlemesin diye. |

### `gateway-service/ClientIp.cs`
Hız sınırı için gerçek istemci IP'sini bulur ve hangi vekillere güvenileceğine karar verir.

| Fonksiyon | Ne yapar |
|---|---|
| `Resolve(context)` | Güvenilen bir vekilden gelindiyse `X-Forwarded-For` içindeki ilk adresi, aksi halde TCP bağlantısının adresini döndürür. |
| `IsTrustedProxy(address)` | Adres loopback ise ya da `TRUSTED_PROXY_CIDRS` listesinde (liste boşsa özel/yerel ağlarda) ise vekil olarak güvenilir sayar. |
| `IsPrivateOrLinkLocal(address)` | IPv4 için 10/8, 172.16/12, 192.168/16 ve 169.254/16; IPv6 için link-local, site-local ve unique-local adresleri tanır. |
| `IsUniqueLocal(address)` | IPv6 adresinin `fc00::/7` (IPv6'daki özel ağ) aralığında olup olmadığını söyler. |

### `gateway-service/CorrelationIdMiddleware.cs`
Her isteğin bir izleme kimliği (`X-Request-Id`) taşımasını sağlar; bu kimlik arka servislere, yanıta ve loglara geçer.

| Fonksiyon | Ne yapar |
|---|---|
| `CorrelationIdMiddleware(next)` | Sonraki ara katmanı saklar. |
| `InvokeAsync(context)` | Kimliği istek başlığına yazar, yanıt başlığına ekler, log bağlamına koyar ve isteği devam ettirir. |
| `ResolveRequestId(request)` | İstemcinin `X-Request-Id` ya da `X-Correlation-Id` değerini kırpıp en fazla 128 karaktere indirir; yoksa yeni bir GUID üretir. |

### `gateway-service/Middleware/CrossOriginGuardMiddleware.cs`
Çerezli oturum için CSRF koruması: başka siteden gelen değişiklik isteklerini arka servise ulaşmadan durdurur (ADR 0009).

| Fonksiyon | Ne yapar |
|---|---|
| `CrossOriginGuardMiddleware(next, origins)` | Sonraki ara katmanı ve güvenilen kökenleri (`TrustedOrigins`) saklar. |
| `InvokeAsync(context)` | GET, HEAD ve OPTIONS'ı olduğu gibi geçirir. Diğer yöntemlerde isteği `TrustedOrigins.Classify` ile sınıflar: `CrossOrigin` ise, ya da `NotABrowser` iken oturum çerezi taşıyorsa `403` yazar; aksi halde devam eder. |
| `CarriesSessionCookie(request)` | İstekte `element_session` ya da `element_refresh` çerezi olup olmadığını söyler. |
| `IsSafe(method)` | Yöntem GET, HEAD ya da OPTIONS ise true döner. |
| `WriteForbiddenAsync(context, detail)` | `Cross-Origin Request Refused` başlıklı `403` JSON problem cevabını `Cache-Control: no-store` ile yazar. |

### `gateway-service/Middleware/TrustedOrigins.cs`
Bir isteğin tarayıcıda hangi sayfadan geldiğini, sayfadaki bir betiğin değiştiremeyeceği başlıklarla söyler.

| Fonksiyon | Ne yapar |
|---|---|
| `RequestSource` (enum) | `NotABrowser` (tarayıcı başlığı yok), `Trusted` (sitenin kendisi), `CrossOrigin` (başka bir köken). |
| `TrustedOrigins(origins)` | CORS izin listesini (`PUBLIC_WEB_ORIGIN` dahil) büyük-küçük harf duyarsız bir küme olarak saklar. |
| `Classify(request)` | `Sec-Fetch-Site` `same-origin` ya da `none` ise `Trusted`; `Sec-Fetch-Site` ve `Origin` ikisi de yoksa `NotABrowser`; aksi halde `Origin` listede ise `Trusted`, değilse `CrossOrigin` döner. |

### `gateway-service/Middleware/ApiKeyValidationMiddleware.cs`
`RequireApiKey` işaretli rotaları korur (API anahtarı ya da oturum çereziyle), `ForwardSession` işaretli rotalara oturumu Bearer olarak iletir ve arka servise kullanıcı kimliğini ekler.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiKeyValidationMiddleware(next, redisMultiplexer, httpClientFactory, configuration, sessionTokens)` | Gerekli bağımlılıkları (Redis, HTTP istemcisi, ayarlar, `SessionTokenReader`) saklar. |
| `TrustedHeaders` (alan) | Arka servislerin "kapı koydu" diye güvendiği başlıklar: `X-User-Id` ve `INTERNAL_API_KEY`. |
| `InvokeAsync(context)` | Önce her rotada istemcinin gönderdiği güvenilen başlıkları siler. `ForwardSession` rotasında erişim çerezini Bearer'a çevirir; diğer rotalarda `Cookie` başlığını siler. Açık rotaları olduğu gibi geçirir. Korumalı rotada `X-API-Key` varsa anahtarı, yoksa erişim çerezini (`SessionValidator`) doğrular: geçersizse hata yazar, geçerliyse `X-User-Id` ve `INTERNAL_API_KEY` başlıklarını ekleyip devam eder. |
| `ForwardSessionAsBearer(request)` | İstemci `Authorization` göndermediyse ve erişim çerezi varsa onu `Authorization: Bearer` başlığı yapar. |
| `IsMarked(routeMetadata, key)` | Eşleşen YARP rotasının meta verisinde verilen anahtarın (`RequireApiKey`, `ForwardSession`) `"true"` olup olmadığına bakar. |
| `WriteAuthenticationProblemAsync(context, validation)` | Doğrulama hatasını uygun durum koduyla JSON problem gövdesi olarak yazar. |

### `gateway-service/Middleware/Sessions/SessionTokenReader.cs`
Web oturumunun erişim token'ını identity ile paylaşılan sırla doğrular.

| Fonksiyon | Ne yapar |
|---|---|
| `WebSessionIdentity` (kayıt) | Geçerli bir token'ın taşıdığı kullanıcı ve oturum kimliği. |
| `SessionTokenReader(configuration)` | `JwtSettings` (sır, yayıncı, hedef kitle) ile HS256'dan başka algoritma kabul etmeyen, 30 saniye saat payı bırakan doğrulama ayarlarını kurar. Sır yoksa hiçbir token'ı kabul etmez. |
| `ReadAsync(token)` | Token'ı doğrular (4 KB'tan uzunu hiç denemez); geçerliyse `sub` ve `session_id` iddialarından kimliği döner, değilse null. |
| `TryReadGuid(claims, name, out value)` | Bir iddiayı GUID olarak okur. |

### `gateway-service/Middleware/Sessions/SessionValidator.cs`
Çerezle gelen isteğin oturumunu ve hesap kotasını denetler.

| Fonksiyon | Ne yapar |
|---|---|
| `RateLimitTps` (sabit) | Oturumlu hesap başına saniyelik istek sınırı: 10. |
| `ValidateAsync(context, accessToken, tokens, redisMultiplexer)` | Token'ı okur, Redis'te `session:<id>` için `ended` işaretine bakar, `ratelimit:user:<kullanıcı>:<saniye>` sayacını artırır. Geçersiz ya da kapanmış oturumda `401`, kota dolunca ya da Redis yoksa `429` sonucu döner. |
| `IsMarkedEndedAsync(redisDb, sessionId)` | Oturumun kapandı işaretli olup olmadığını okur; okunamazsa hata fırlatır, istek kapalı başarısızlıkla `429` alır. |

### `gateway-service/Middleware/ApiKeyValidation/ApiKeyValidator.cs`
API anahtarı doğrulamasının asıl mantığı: biçim, anahtarın sahibi (Redis'teki 30 saniyelik kayıttan ya da identity'den) ve anahtar başına saniyelik kota.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiKeyValidationContext` (sınıf) | Doğrulamanın sonucunu taşır: kullanıcı kimliği, saniyelik kota, aktiflik, hata mesajı ve durum kodu. |
| `ValidateApiKeyAsync(context, apiKey, redisMultiplexer, httpClientFactory, configuration)` | Kontrolleri sırayla çalıştırır ve ilk hatada durur: biçim, Redis'teki kayıt (`revoked` ise `401`, sahibi yazılıysa identity'ye sormadan devam), kayıt yoksa identity sorgusu ve olumlu cevabın kaydı, en son saniyelik kota. Anahtarın SHA-256 özetini `HttpContext.Items["HashedApiKey"]` içine koyar. |
| `ReadRememberedKeyAsync(redisDb, hashedKey)` | Redis'te bu anahtar için duran değeri okur: sahibi, iptal işareti ya da hiçbir şey. Redis okunamazsa hiçbir şey yokmuş gibi davranır, yani identity'ye sorulur. |
| `RememberKeyAsync(redisDb, hashedKey, userId, rateLimitTps)` | Doğrulanan anahtarın sahibini ve kotasını 30 saniyeliğine, yalnız boş yere (`When.NotExists`) yazar; identity'nin bu sırada koyduğu iptal işaretinin üzerine yazmaz. Yazamazsa istek yine geçer, bir sonraki istek identity'ye sorar. |
| `AskIdentityAsync(context, apiKey, httpClientFactory, configuration)` | Anahtarı identity servisinin iç doğrulama ucuna 5 saniye zaman aşımıyla gönderir; tanınmayan anahtarda null döner, identity çökükse hata fırlatır. |
| `CountRequestAndCheckQuotaAsync(context, redisDb, callerId, limitPerSecond)` | Redis'te bu çağıran (anahtar özeti ya da `user:<kimlik>`) ve bu saniye için sayacı artırır, `X-RateLimit-*` başlıklarını yazar ve kota aşıldıysa false döner. |
| `Reject(validation, statusCode, errorMessage)` | Sonuca durum kodunu ve hata mesajını yazıp başarısız sonucu döndürür. |
| `HashKey(rawKey)` | Ham anahtarın SHA-256 özetini küçük harfli hex olarak üretir; Redis'e ham anahtar hiç yazılmaz. |
| `IdentityValidationResponse` (sınıf) | Identity servisinin doğrulama yanıtının şekli (Id, UserId, IsActive, RateLimitTps). |

Yapılandırma ve dağıtım dosyaları: `appsettings.json` (YARP rotaları ve `RequireApiKey`/`ForwardSession` meta verileri, kümeler, varsayılan ayarlar), `appsettings.Development.json` (log seviyeleri ve identity ile aynı geliştirme `JwtSettings:Secret` değeri), `Properties/launchSettings.json` (yerel port 5010), `Dockerfile` (iki aşamalı imaj: SDK ile `dotnet publish`, ardından yalnızca çalışma zamanı imajında root olmayan `$APP_UID` kullanıcısıyla çalışır; diske hiçbir şey yazmaz).

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `RedisConnection` | `localhost:6379` | API anahtarı sayaçları, doğrulanmış anahtar kayıtları ve hazırlık kontrolü için Redis bağlantısı. identity aynı Redis'e bağlanmalıdır, yoksa iptal işaretleri kapıya ulaşmaz. |
| `IdentityServiceInternalUrl` | `http://localhost:5001` | API anahtarının sorulduğu identity servisinin iç adresi. |
| `INTERNAL_API_KEY` | `<yerel-varsayılan>` (appsettings) | Identity'ye iç sorguda ve arka servislere iletilen iç servis anahtarı; Production'da geliştirme değeri kabul edilmez. |
| `PUBLIC_WEB_ORIGIN` | yok | Genel yayındaki web sitesinin kökeni; CORS izin listesine ve dolayısıyla çerezli değişiklik isteklerinin kabul edildiği kökenlere eklenir. |
| `TRUSTED_PROXY_CIDRS` | boş (loopback + özel/yerel ağlar) | Virgülle ayrılmış CIDR listesi; yalnızca bu vekillerden gelen `X-Forwarded-For` başlığına güvenilir. |
| `Cors:AllowedOrigins` | `appsettings.json`: `http://localhost:3000`, `http://localhost:5173`, `http://localhost:6241` ve aynılarının `127.0.0.1` biçimi (ayar hiç yoksa koddaki yedek liste 6241'siz ilk dördüdür) | Çerezli/kimlikli çağrılara izin verilen web kökenleri; `CrossOriginGuardMiddleware` de bu listeye bakar. |
| `ReverseProxy:Routes` | `appsettings.json` içindeki rota listesi | Hangi yolun hangi kümeye gideceği ve hangi rotanın API anahtarı istediği (`Metadata.RequireApiKey`). |
| `ReverseProxy:Clusters:<küme>:Destinations:destination1:Address` | `http://localhost:5001` … `5008` | Arka servislerin adresleri; Docker'da `ReverseProxy__Clusters__...` ile servis adlarına çevrilir. |
| `JwtSettings:Secret` | yok (Development'ta `appsettings.Development.json`'daki geliştirme değeri); hiç yoksa kapı açılmaz | Web oturumunun erişim token'ını doğrulama sırrı; identity ile aynı değer olmalıdır (compose ikisine de `JWT_SECRET` verir). Production'da zayıf değer reddedilir. |
| `JwtSettings:Issuer`, `JwtSettings:Audience` | `ElementGateway`, `ElementMicroservices` | Token'da beklenen yayıncı ve hedef kitle; identity ile aynı olmalıdır. |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Production` iken geliştirme sırlarıyla başlamayı reddeder. |

## Testler

Birim testleri `deploy/tests/Element.Gateway.Tests/` altındadır:

- `ApiKeyValidationTests.cs`: anahtar yoksa 401, biçimi bozuksa 400 ve doğru hata mesajı döndüğünü denetler.
- `GatewayHandlerTests.cs`: identity'ye ulaşılamazsa veya identity `5xx` dönerse 503 (anahtar ne geçer ne de "geçersiz" sayılır); identity anahtarı onaylarsa kullanıcı kimliği ve saniyelik kotanın alındığını; identity anahtarı pasif bildirirse 401 döndüğünü denetler. Redis'teki kayıt için: sahibi yazılı anahtarda identity'ye hiç sorulmadığı ve kotanın kayıttaki sınırla sayıldığı; identity çökükken kayıtlı anahtarın çalışmaya devam ettiği; `revoked` işaretli anahtarın identity'ye sorulmadan ve kota sayılmadan 401 aldığı; onaylanan anahtarın `apikey:<özet>` altına 30 saniyeliğine ve yalnız boş yere (`When.NotExists`) yazıldığı; identity'nin reddettiği anahtarın yazılmadığı; kapının yazmadığı bir değerin (eski biçim, bozuk kimlik, sıfır kota, boş kullanıcı) hiçbir şey kanıtlamadığı ve identity'ye sorulduğu; Redis okunamaz ve yazılamazken isteğin identity cevabıyla geçtiği denetlenir. Kota için: kota içinde `X-RateLimit-Limit`/`X-RateLimit-Remaining` başlıkları; kota aşılınca `Retry-After: 1` ile 429 ve Redis çökünce yine 429 (kapalı başarısızlık).
- `ClientIpTests.cs`: `X-Forwarded-For` başlığına yalnızca loopback/özel ağ vekillerinden gelindiğinde güvenildiğini ve `TRUSTED_PROXY_CIDRS` ayarının işlediğini denetler.
- `CorrelationIdMiddlewareTests.cs`: istek kimliği yoksa üretildiğini, varsa korunduğunu denetler.
- `RateLimitPolicyTests.cs`: kayıt 5/dk, giriş 15/dk ve genel 60/10 sn sayılarını sabitler; oturum yenileme ve çıkışın genel kotaya düştüğünü denetler; şifre sıfırlama ve doğrulama e-postası uçlarının kayıtla aynı `register:` kotasını paylaştığını denetler. Canlı akış için: aynı IP'den 20 açık akış kabul edilir, 21.si reddedilir, başka IP'nin ve aynı IP'nin sıradan isteklerinin etkilenmediği, bir akış kapanınca yerin açıldığı; sıradan isteklerin açık bağlantı sınırı olmadığı; akış reddinin gövdesinin panoyu önerdiği denetlenir.
- `SessionTokenReaderTests.cs`: identity'nin ürettiği biçimdeki token'ın kullanıcı ve oturum kimliğiyle okunduğunu; başka sırla imzalanmış, süresi geçmiş, başka yayıncı ya da hedef kitleli, `sub` ya da `session_id` taşımayan, imzasız ya da başka algoritmalı token'ların ve token olmayan değerlerin reddedildiğini; 30 saniyelik saat payını; sır yoksa hiçbir token'ın kabul edilmediğini denetler.
- `CrossOriginGuardTests.cs`: GET'lerin her zaman geçtiğini; `Sec-Fetch-Site: cross-site`, izin listesinde olmayan `Origin` ve başlıksız ama çerezli değişiklik isteklerinin `403` aldığını; aynı kökenden, izinli kökenden ve çerezsiz betikten gelen isteklerin geçtiğini denetler.
- `SessionRouteTests.cs`: korumalı rotada erişim çereziyle arka servise identity'nin değil token'ın kullanıcısının gittiğini; anahtar ile çerez birlikteyken anahtarın geçerli olduğunu; kapandı işaretli oturumun ve geçersiz token'ın `401`, hesap kotası dolunca `429` aldığını; `ForwardSession` rotasında çerezin Bearer olarak iletildiğini ve istemcinin kendi `Authorization` başlığının korunduğunu; diğer rotalarda `Cookie` başlığının arka servise gitmediğini denetler.
- `TrustedHeaderTests.cs`: API anahtarı istemeyen bir rotada bile istemcinin gönderdiği `X-User-Id` ve `INTERNAL_API_KEY` başlıklarının silindiğini, `X-Request-Id` gibi diğer başlıkların korunduğunu denetler. `RequireApiKey` işaretli bir rotada geçerli anahtarla arka servise istemcinin uydurduğu değil identity'nin onayladığı kullanıcı kimliğinin ve yapılandırılmış iç anahtarın gittiğini; anahtar yoksa isteğin arka servise hiç ulaşmadan `401` JSON problem cevabıyla (`private, no-store`) reddedildiğini denetler. Problem cevabı API'nin geri kalanıyla aynı RFC 7807 biçimindedir: alanlar camelCase (`title`, `status`) ve `instance` istek yolunun kendisidir.

Çalıştırmak için:

```powershell
dotnet test deploy/tests/Element.Gateway.Tests/Element.Gateway.Tests.csproj --filter "Category!=Integration"
```

Uçtan uca davranış (gerçek identity, Postgres ve Redis ile: anahtarın bir kez sorulup hatırlanması, iptal, şifre değişikliği ve hesap silmeden sonraki ilk istekte reddi, identity çökükken hatırlanan anahtarın çalışması) `deploy/tests/Element.Services.IntegrationTests/GatewayApiKeyIntegrationTests.cs` içindedir; Docker gerektirir:

```powershell
dotnet test deploy/tests/Element.Services.IntegrationTests/Element.Services.IntegrationTests.csproj --filter "Category=Integration"
```
