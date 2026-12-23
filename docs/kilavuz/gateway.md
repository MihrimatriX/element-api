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

Tarayıcı, web uygulaması ve API anahtarlı istemciler arka plandaki servislere doğrudan gitmez, bu kapı üzerinden konuşur. Kapı element, sipariş ya da cüzdan hakkında bir şey bilmez. Yalnız isteğin yoluna bakar ve `appsettings.json` içindeki YARP rotalarına göre isteği doğru kümeye (identity, catalog, compound, science, order, wallet, inventory, shipment, notification) iletir.

Kestrel 1 MB'tan büyük istek gövdelerini (Caddy ile aynı sınır) ve 8 KB'tan uzun istek satırlarını reddeder, yanıtlara `Server` başlığı eklemez. Bir istek şu sırayla ilerler:

1. `UseRequestLogging` (shared-lib) isteğe bir `X-Request-Id` verir ve isteği tek satır olarak loglar. İstemci kendisi bir kimlik gönderdiyse o korunur; yanıt başlığında taşınamayacak (ASCII dışı) bir kimlik yenisiyle değiştirilir.
2. Genel hata yakalayıcı, beklenmeyen hatayı JSON problem cevabına çevirir.
3. CORS kuralları ve IP başına hız sınırı uygulanır. Kayıt, şifre sıfırlama ve doğrulama e-postası POST'ları birlikte 5/dk, diğer auth POST'ları 15/dk, geri kalan her şey (oturum yenileme ve çıkış dahil) 60/10 sn hakka sahiptir. HEAD istekleri sayılır; CORS ön isteğini (preflight) kapı sınırdan önce kendisi yanıtladığı için ön istek sayılmaz. Pencere istekleri sayar, açık kalan yanıtları saymaz; bu yüzden uzun süre açık kalabilen iki yanıt ayrıca açıkken sayılır. Bir IP aynı anda en çok 20 canlı fiyat akışı (`GET /api/v1/market/stream`) ve en çok 40 bilimsel API yanıtı (`/api/v2/**`) tutabilir. Yanıt bitince, istemci kaybolunca ya da kapı onu kesince yer boşalır.
4. `CrossOriginGuardMiddleware` GET, HEAD ve OPTIONS dışındaki istekleri kaynağına göre süzer (ADR 0009). `Sec-Fetch-Site` başka bir site diyorsa ya da `Origin` CORS izin listesinde değilse `403` döner. Tarayıcıdan geldiğini gösteren iki başlığı da taşımayan istek, oturum çerezi getiriyorsa yine `403` alır; çerezsiz gelen betik ve sunucu istekleri (API anahtarıyla) etkilenmez.
5. `ApiKeyValidationMiddleware` her rotada istemcinin gönderdiği `X-User-Id`, `INTERNAL_API_KEY` ve `X-API-Key` başlıklarını istekten siler. Arka servisler ilk ikisini kapının koyduğunu varsayarak güvenir; üçüncüsü yalnız kapının denetlediği bir sırdır ve arka servisin loguna düşmemelidir.
6. Rota `RequireApiKey` olarak işaretliyse iki kimlikten biri istenir. `X-API-Key` geldiyse (ikisi birden gelirse anahtar geçerlidir) anahtarın biçimi denetlenir, sahibi bulunur ve Redis'te anahtar başına saniyelik kota sayılır; sahip önce Redis'teki kayıttan okunur, kayıt yoksa identity servisine sorulur ve olumlu cevap 30 saniyeliğine Redis'e yazılır. Anahtar yoksa web oturumunun erişim çerezine (`element_session`) bakılır: JWT kapıda doğrulanır, Redis'te oturumun kapandı işareti aranır ve hesap başına saniyede 10 istek sayılır. Başarılı olursa isteğe `X-User-Id` ve `INTERNAL_API_KEY` eklenir ve istek YARP'a geçer.
7. Rota `ForwardSession: "true"` olarak işaretliyse (identity'nin hesap, API anahtarı ve webhook rotaları) erişim çerezi identity'ye `Authorization: Bearer` olarak iletilir; istemci kendi `Authorization` başlığını gönderdiyse ona dokunulmaz. Bunun dışındaki rotalarda `Cookie` ve `Authorization` başlıkları arka servise hiç gitmez.

Bilimsel API'nin tamamı tek rotadır: `science-route`, `/api/v2/**` altındaki her şeyi science-service'e (yerelde port `5009`) iletir. `/api/v2/coverage` de artık kapı üzerinden çalışır. Rota GET, HEAD ve OPTIONS kabul eder ve her siteye açıktır; tarayıcıdaki betik `ETag`, `Retry-After`, `Link`, `X-Total-Count` ve `X-Request-Id` başlıklarını okuyabilir. Sıkıştırma ve önbellek başlıkları science-service'in işidir, kapı onları değiştirmeden geçirir.

İstemci IP'si: bağlantı güvenilen bir vekilden (loopback, Docker özel ağı ya da `TRUSTED_PROXY_CIDRS` içindeki adresler) geldiyse `X-Forwarded-For` **sağdan sola** okunur ve güvenilen vekil olmayan ilk adres istemci sayılır. Her vekil gördüğü adresi sağa ekler; soldakiler istemcinin kendi iddiasıdır ve hiçbir şeyi belirlemez. Güvenilmeyen bir bağlantıda başlık hiç okunmaz. IPv6'da sınır tek adrese değil `/64` ağına uygulanır, çünkü tek abonenin 2^64 adresi vardır.

Caddy'nin önünde Cloudflare gibi ikinci bir vekil varsa **iki ayar birlikte** gerekir; biri eksikse bütün ziyaretçiler tek kotayı paylaşır (gerçek Caddy 2.9 ve bu kapıyla denendi):

1. Caddyfile'ın genel ayarlarında `servers { trusted_proxies static <Cloudflare ağları> }`. Yoksa Caddy, Cloudflare'in bildirdiği ziyaretçi adresini atar ve yerine Cloudflare'in adresini yazar.
2. `TRUSTED_PROXY_CIDRS` içinde özel ağlar **ve** Cloudflare ağları. Özel ağlar olmadan kapı Caddy'ye inanmaz; Cloudflare ağları olmadan ziyaretçi yerine Cloudflare'i sayar.

Kurulum adımları `docs/PUBLIC-HOST.md` içindedir.

Arka servislere giden `X-Forwarded-Host` ve `X-Forwarded-Proto` değerlerini her zaman kapı yazar: isteğin `Host` satırı ve kapının kendi şeması (`http`). İstemcinin gönderdikleri silinir, çünkü catalog ve compound `PUBLIC_API_BASE` tanımlı değilken yanıtlardaki bağlantıları bu değerlerle kurar ve o yanıtlar önbelleğe girer. Caddy bu başlıkları yalnız güvendiği bir vekilden geldiğinde geçirir; Cloudflare ayarı açıldığında geçirmeye başlar ve tek engel kapıdır.

Anahtar kaydı (ADR 0007): doğrulanan anahtar Redis'te `apikey:<SHA-256 özeti>` altında sahibi ve saniyelik kotasıyla 30 saniye durur; bu sürede identity'ye sorulmaz, yani identity yeniden başlarken son 30 saniyede kullanılmış anahtarlar çalışmaya devam eder. Bir anahtar iptal edildiğinde, hesabın şifresi değiştiğinde ya da hesap silindiğinde identity aynı kaydın üzerine `revoked` yazar (5 dakika kalır) ve kapı o anahtarı identity'ye sormadan `401` ile reddeder. Kapı kaydı yalnız boş yere yazar (`SET NX`), bu yüzden iptal sırasında yolda olan bir doğrulama anahtarı geri getiremez. Tanınmayan anahtar kaydedilmez. Sonuç: iptal bir sonraki istekte geçerlidir; identity işareti yazamadıysa (Redis'e ulaşamadı) anahtar en çok 30 saniye daha çalışır.

Web oturumu (ADR 0009): identity girişte iki httpOnly çerez kurar; kapı erişim token'ını identity ile paylaştığı `JwtSettings:Secret` ile kendisi doğrular (imza, yayıncı, hedef kitle, süre, `sub` ve `session_id`). Bir oturum çıkışla, şifre değişimi ya da sıfırlamasıyla veya hesap silinerek kapanınca identity Redis'e `session:<oturum kimliği>` altında `ended` yazar (erişim token'ının ömrü artı bir buçuk dakika kalır) ve kapı o token'ı süresi dolmadan da reddeder. İşaret okunamıyorsa oturumun kapanıp kapanmadığı bilinemez ve istek `503` alır.

Yavaş okuyan istemci: bir bilimsel yanıt 1,6 MB olabilir ve okunana kadar bellekte bekler. Pencere 10 saniyede 60 yeni isteğe izin verdiği için, saniyede 1 KB okuyan tek bir istemci sınır yokken yanıt biriktirir. Gerçek science-service ile ölçüldü (iki servise de 512 MB, en büyük yanıt, küçük alma tamponu):

| IP başına açık yanıt | Açık kalan | science-service en çok | Kapı en çok |
|---|---|---|---|
| Sınırsız | 244 | 355 MB | 345 MB |
| **40** | 40 | 203 MB | 106 MB |
| 20 | 20 | 135 MB | 79 MB |

Boşta bellek sırayla 48 ve 30 MB'tır; tablo aşağıdaki tampon sınırlarından önce ölçüldü. Sayı neden 20 değil 40: bir sayfa her şeyi birden isteyebilir (`Promise.all`, HTTP/2). Aynı anda istenen 60 element kaydının 23'ü ve 30 tam listenin 10'u 20 sınırında `429` aldı, 40 sınırında hiçbiri almadı. Tek adresten çıkan bir okul da bu sınıra takılmaz: pencere saniyede ortalama 6 istek geçirir, 40 yanıtın birden açık kalması için bir yanıtın ortalama 7 saniye sürmesi gerekir. Kapı adres başına sayar; bütün adreslerin toplamını science-service sınırlar ve doluysa kendi `503` cevabı gövdesi ve `Retry-After` başlığıyla değişmeden geçer. science-service bir yanıtı yarıda keserse kapı da istemcinin bağlantısını keser, yani yarım yanıt tam sanılmaz.

Duran bağlantının bedeli: okunmayan bir yanıt ya da gövde kapının ve çekirdeğin (kernel) tamponlarında bekler ve ikisi de kapsayıcının 512 MB'ından düşer. Linux tamponları kendiliğinden megabaytlarca büyütür. Bu yüzden istemciye ve arka servise açılan soketlerin tamponları 64 KB'tır, okunmayan gövdenin 1 MB'ı değil 64 KB'ı içeri alınır ve kapı aynı anda en çok 3000 bağlantı kabul eder (fazlası hemen kapatılır). 512 MB ve 1 işlemciyle ölçüldü:

| Yük | Önce | Şimdi |
|---|---|---|
| 1 MB gövde yollayıp yanıtı okumayan 700 istek | süreç çöktü | 211 MB |
| Okunmayan 300 yanıt, her biri 1,6 MB | 499 MB | 188 MB |
| Okunmayan 6500 yanıt, her biri 30 KB | 279 MB | 216 MB |
| Tek adresten, başlıklarını bitirmeyen 8000 bağlantı | 441 MB, başka ziyaretçi yanıt alamadı | 288 MB |

Dürüst indirmeler aynı hızdadır: 1,6 MB'lık tek yanıt iki durumda da yaklaşık 7 ms, aynı anda on tanesinde fark birkaç yüzdedir.

Arka servis çalışmıyorsa: bağlantı (isim çözümü dahil) en çok 2 saniye beklenir, sonra `502` döner. Bağlantıyı kabul edip susan servis `504` ile sonuçlanır: sessizlik sınırı 30 saniyedir, catalog için 60 saniyedir çünkü canlı fiyat akışı oradan geçer ve 20 saniyede bir nabız (ping) taşır. Akışın toplam süresine sınır yoktur.

Kapının yapmadığı işler: token vermez ve yenilemez, bunu identity yapar. Korumalı rotalarda `Authorization: Bearer` başlığını kimlik olarak kabul etmez. Yanıtları önbelleğe almaz. Başarısız isteği yeniden denemez. Tanımadığı bir anahtarı hatırlamaz. Ödeme ve kargo kuyruklarına HTTP yolu açmaz. Birden fazla servisten veri toplayıp birleştirmez.

## Uç noktalar

Kapının kendi uçları ile YARP üzerinden yönlendirdiği yollar aşağıdadır. `/**` yolun altındaki her şeyi (yolun kendisi dahil) kapsar. Tüm yollar IP başına hız sınırına tabidir. "Çağıran şart" satırlarında `X-API-Key` ya da oturum çerezi gerekir.

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/info` | Herkese açık | Kapının adını, sürümünü, ortamını ve örnek bağlantıları döndürür. |
| GET | `/health/live` | Herkese açık | Süreç ayakta mı diye bakar; hiçbir bağımlılığı denetlemez. |
| GET | `/health/ready` | Herkese açık | Redis'i isteklerin kullandığı bağlantı üzerinden (3 sn zaman aşımıyla) denetler; Redis yavaşsa ya da yoksa `Degraded`. |
| GET | `/health` | Herkese açık | `/health/ready` ile aynı yanıt. |
| Tümü | `/api/v1` | Herkese açık | Catalog servisinin API bilgi ucuna gider. |
| Tümü | `/api/v1/auth/**` | Herkese açık (identity kendi içinde JWT ister; oturum çerezi Bearer olarak iletilir) | Kayıt, giriş, oturum yenileme ve çıkış, hesap işlemleri için identity servisine gider. |
| Tümü | `/api/v1/api-keys`, `/api/v1/api-keys/**` | Oturum çerezi ya da JWT (identity denetler) | API anahtarı oluşturma, listeleme ve iptal için identity servisine gider. |
| Tümü | `/api/v1/webhooks`, `/api/v1/webhooks/**` | Oturum çerezi ya da JWT (identity denetler) | Webhook kayıtları için identity servisine gider. |
| Tümü | `/api/v1/elements/{symbol}/history` | Çağıran şart | Bir elementin fiyat geçmişi için catalog servisine gider. |
| GET | `/api/v1/elements/{symbol}/ticker` | Herkese açık | Bir elementin anlık fiyat özeti için catalog servisine gider. |
| GET | `/api/v1/elements/{symbol}/compounds` | Herkese açık | Elementi içeren bileşikler için compound servisine gider (catalog rotasından önce eşleşir). |
| POST, PUT, DELETE | `/api/v1/elements/**` | Çağıran şart | Element yazma işlemleri için catalog servisine gider. |
| GET | `/api/v1/elements/**` | Herkese açık | Element okuma işlemleri için catalog servisine gider. |
| GET, HEAD, OPTIONS | `/api/v2/**` | Herkese açık (her kökene açık CORS) | Bilimsel API'nin tamamı (`elements`, `compounds`, `coverage`, `tools`, `openapi.json` …) için science-service'e gider. |
| Tümü | `/api/v1/categories/**` | Herkese açık | Element kategorileri için catalog servisine gider. |
| Tümü | `/api/v1/statistics`, `/api/v1/statistics/**` | Herkese açık | Piyasa istatistikleri için catalog servisine gider. |
| Tümü | `/api/v1/market/**` | Herkese açık | Piyasa verileri ve canlı fiyat akışı için catalog servisine gider. |
| GET | `/api/v1/compounds`, `/api/v1/compounds/**` | Herkese açık | Ürün bileşikleri için compound servisine gider. |
| Tümü | `/api/v1/orders/**` | Çağıran şart | Sipariş verme ve sorgulama için order servisine gider. |
| Tümü | `/api/v1/me/**` | Çağıran şart | Kullanıcının cüzdanı, varlıkları ve kredi hareketleri (`/me/ledger`) için wallet servisine gider. |
| Tümü | `/api/v1/desk/**` | Çağıran şart | Masa (desk) alım-satım işlemleri için wallet servisine gider. |
| Tümü | `/api/v1/stock`, `/api/v1/stock/**` | Herkese açık | Stok sorguları için inventory servisine gider: yalın yol rafın tamamını, `/{symbol}` tek sembolü döner. |
| Tümü | `/api/v1/shipments/track/**` | Çağıran şart | Kargo takibi için shipment servisine gider. |
| GET | `/api/v1/status/messages` | Herkese açık | Park kuyruklarında bekleyen mesajların toplamı için notification servisine gider; mesaj bekliyorsa ya da broker'a sorulamıyorsa `503`. |
| Tümü | `/swagger`, `/swagger/**` | Herkese açık | Catalog servisinin OpenAPI sayfasına gider. |

Hata yanıtları (JSON gövdeli olanların hepsi `application/problem+json`, `no-store`):

| Durum | Ne zaman | Gövde |
|---|---|---|
| `400` | Anahtarın biçimi bozuk | problem |
| `401` | Kimlik yok; anahtar tanınmıyor, pasif ya da iptal edilmiş; oturum token'ı geçersiz, süresi dolmuş ya da kapandı işaretli (`Session expired. Sign in again.`) | problem |
| `403` | Başka siteden gelen ya da kaynağı belli olmayan çerezli değişiklik isteği (`Cross-Origin Request Refused`) | problem |
| `404` | Adres yok; servis bir şey yazmadıysa gövdeyi kapı yazar | problem |
| `405` | Yolun bu yöntemi yok (`Allow` hangileri olduğunu yazar) | problem |
| `413`, `414` | Gövde 1 MB'ı ya da istek satırı 8 KB'ı aştı | boş (Kestrel yanıtlar) |
| `429` | IP'nin penceresi doldu (`Retry-After`: kalan saniye); 21. açık akış (`Retry-After` yok); 41. açık v2 yanıtı (`Retry-After: 1`); anahtarın ya da hesabın saniyelik kotası doldu (`Retry-After: 1`, `X-RateLimit-*`) | problem |
| `502` | Arka servis bağlantıyı 2 saniyede kabul etmedi, reddetti ya da 64 KB'tan büyük yanıt başlığı gönderdi (`Retry-After: 5`) | problem |
| `503` | Arka servis dolu olduğunu söylüyor (kendi yanıtı olduğu gibi geçer); Redis cevap vermiyor, yani çağıranın kotası ve oturumu denetlenemiyor (`Retry-After: 5`); identity cevap veremiyor ya da kapının kendisini reddediyor (`INTERNAL_API_KEY` iki serviste farklı) ve anahtar son 30 saniyede doğrulanmamış | problem |
| `504` | Arka servis isteği aldı ama sessizlik sınırı içinde yanıt vermedi (`Retry-After: 5`) | problem |

## Kod haritası

### `gateway-service/Program.cs`
Uygulamanın giriş noktası: servisleri kaydeder ve ara katman sırasını kurar. Bu sıra korumanın bir parçasıdır.

| Fonksiyon | Ne yapar |
|---|---|
| (üst düzey başlangıç kodu) | Kestrel sınırlarını koyar, loglamayı açar, `TRUSTED_PROXY_CIDRS` bozuksa ya da `JwtSettings:Secret` yoksa başlamayı reddeder; Redis bağlantısını (bağlantı yokken komut beklemeden hata verir), `Callers` kurallarını ve onların bağdaştırıcılarını, YARP'ı (`UpstreamConnection` ile), sağlık kontrolünü, hız sınırını ve CORS'u kaydeder; ara katmanları dizer. Beklenmeyen çöküşte çıkış kodunu 1 yapar. |
| `ResolveCorsOrigins(configuration)` | `Cors:AllowedOrigins` listesini (yoksa yerel geliştirme kökenlerini) okur ve `PUBLIC_WEB_ORIGIN` tanımlıysa onu da ekler. |
| `Program` (partial sınıf) | Testlerin kapıyı `WebApplicationFactory` ile ayağa kaldırabilmesi için giriş sınıfını açık (public) yapar. |

### `gateway-service/Callers/ApiKey.cs`
Değer nesnesi: identity'nin verdiği biçimdeki bir API anahtarı. Biçimi bozuk bir anahtarın örneği oluşturulamaz.

| Fonksiyon | Ne yapar |
|---|---|
| `Parse(presented)` | `ele_live_` ile başlayan 41 karakterlik metni anahtara çevirir; başka her şeyde null döner. |
| `Raw`, `Hash` | Sırrın kendisi (yalnız identity'ye gider) ve SHA-256 özeti (Redis ve identity tablosu anahtarı bununla tanır). |
| `ToString()` | Anahtarı asla yazmaz; log satırı ya da hata mesajı onu taşıyamaz. |

### `gateway-service/Callers/ApiKeyOwner.cs`
Aktif bir anahtarın sahibi ve hatırlanan anahtarın iki hâli.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiKeyOwner(userId, requestsPerSecond)` | Boş kullanıcıyı ve sıfır ya da eksi kotayı kabul etmez. |
| `RememberedKey` | Kapalı küme: `Confirmed(Owner)` ya da `Revoked`. Kayıt yoksa null. |

### `gateway-service/Callers/CallerCheck.cs`
"Korumalı rotayı kim çağırıyor?" sorusunun bütün cevapları, kapalı bir küme olarak.

| Fonksiyon | Ne yapar |
|---|---|
| `QuotaUsage(Limit, Used)` | Saniyenin kotasından ne kadar kullanıldığını taşır; `Remaining` ve `IsExceeded` kuralı buradadır. |
| `CallerCheck` | `Accepted` ya da bir ret: `KeyMissing`, `KeyMalformed`, `KeyInvalid`, `SessionEnded`, `QuotaExceeded`, `IdentityUnavailable`, `CallerStoreUnavailable`. |

### `gateway-service/Callers/WebSessionIdentity.cs`
Geçerli bir erişim token'ının adını verdiği hesap ve oturum.

### `gateway-service/Callers/Ports.cs`
Kuralların dışarıdan ihtiyaç duyduğu dört küçük arayüz (port) ve hepsinin ortak hatası.

| Fonksiyon | Ne yapar |
|---|---|
| `IApiKeyDirectory.FindOwnerAsync(key, cancellationToken)` | Aktif anahtarın sahibini, yoksa null döner. |
| `IRememberedKeys.FindAsync(key)`, `RememberAsync(key, owner)` | Hatırlanan anahtarı okur; onaylanan sahibi yalnız boş yere yazar. |
| `IEndedSessions.ContainsAsync(sessionId)` | Oturumun süresinden önce kapanıp kapanmadığını söyler. |
| `IRequestCounter.AddAsync(callerId, unixSecond)` | Bir isteği sayar ve o saniyedeki toplamı döner. |
| `UnavailableException` | "Karşı taraf işe yarar bir cevap vermedi." Bunun çağıran için ne anlama geldiğine bağdaştırıcı değil, bu klasördeki kurallar karar verir. |

### `gateway-service/Callers/CallerQuota.cs`
Anahtar ve oturum için ortak son adım: saniyelik kota. Sayılamayan istek reddedilir.

| Fonksiyon | Ne yapar |
|---|---|
| `SpendAsync(userId, callerId, requestsPerSecond)` | Saatten (`TimeProvider`) saniyeyi alır, isteği sayar; kota içindeyse `Accepted`, aşıldıysa `QuotaExceeded`, sayılamadıysa `CallerStoreUnavailable` döner. |

### `gateway-service/Callers/ApiKeyAuthenticator.cs`
Bir API anahtarının kime ait olduğunu bulan kullanım durumu.

| Fonksiyon | Ne yapar |
|---|---|
| `CheckAsync(presentedKey, cancellationToken)` | Biçim, hafıza, identity ve kota adımlarını sırayla çalıştırır, ilk rette durur. |
| `RecallAsync(key)` | Hafıza okunamıyorsa boşmuş gibi davranır: identity'ye sorulur ve o her iptali bilir. |
| `RememberAsync(key, owner)` | Hafızaya yazılamıyorsa istek yine geçer; bir sonraki istek yeniden sorar. |

### `gateway-service/Callers/SessionAuthenticator.cs`
Web oturumunun korumalı rotayı çağırıp çağıramayacağına karar veren kullanım durumu.

| Fonksiyon | Ne yapar |
|---|---|
| `RequestsPerSecond` (sabit) | Oturumlu hesap başına saniyelik istek sınırı: 10. |
| `CheckAsync(presented)` | Geçerli token yoksa ya da oturum kapandıysa `SessionEnded`; kapandığı bilinemiyorsa `CallerStoreUnavailable`; aksi hâlde hesabın kotası. |

### `gateway-service/Adapters/RedisCallerStore.cs`
`IRememberedKeys`, `IEndedSessions` ve `IRequestCounter` portlarının Redis tarafı.

| Fonksiyon | Ne yapar |
|---|---|
| `FindAsync(key)` | `apikey:<özet>` kaydını okur: `revoked`, sahip ya da (tanınmayan her değer için) hiçbir şey. |
| `RememberAsync(key, owner)` | `SET ... EX 30 NX`: varsa iptal işaretinin üzerine yazmaz. |
| `ContainsAsync(sessionId)` | `session:<id>` değerinin `ended` olup olmadığına bakar. |
| `AddAsync(callerId, unixSecond)` | `INCR` ve `EXPIRE`'ı tek `MULTI/EXEC` içinde çalıştırır. |
| `AskAsync(question, ask)` | Her hatayı `UnavailableException`'a çevirir ve anahtar içermeyen bir uyarı loglar. |

### `gateway-service/Adapters/IdentityKeyDirectory.cs`
`IApiKeyDirectory` portunun HTTP tarafı; identity'nin cevabını kapının diline çevirir.

| Fonksiyon | Ne yapar |
|---|---|
| `FindOwnerAsync(key, cancellationToken)` | Anahtarı `/api/v1/internal/api-keys/validate` ucuna sorar (5 sn). `200` ve aktifse sahibi; pasifse ya da `401` "Invalid or inactive API Key." derse null döner. Başka metinli `401` ve her `403` kapının kendisinin reddedilmesidir: `Error` seviyesinde `INTERNAL_API_KEY must be the same in both services` yazar ve kesinti sayılır. Diğer her cevap da (404, 429, 5xx, bozuk ya da sahipsiz gövde) kesintidir. Bağlantıyı kesen istemcinin iptali kesinti değildir, olduğu gibi geçer. |

### `gateway-service/Adapters/SessionTokenReader.cs`
Web oturumunun erişim token'ını identity ile paylaşılan sırla doğrular.

| Fonksiyon | Ne yapar |
|---|---|
| `SessionTokenReader(configuration)` | `JwtSettings` (sır, yayıncı, hedef kitle) ile HS256'dan başka algoritma kabul etmeyen, 30 saniye saat payı bırakan doğrulama ayarlarını kurar. Sır yoksa hiçbir token'ı kabul etmez. |
| `ReadAsync(token)` | Token'ı doğrular (4 KB'tan uzunu hiç denemez); geçerliyse `sub` ve `session_id` iddialarından kimliği döner, değilse null. |
| `TryReadGuid(claims, name, out value)` | Bir iddiayı GUID olarak okur. |

### `gateway-service/Middleware/ApiKeyValidationMiddleware.cs`
HTTP ile `Callers` arasındaki çevirmen: başlıkları temizler, kontrolü çalıştırır, sonucu durum koduna ya da arka servis başlıklarına çevirir.

| Fonksiyon | Ne yapar |
|---|---|
| `NeverForwarded` (alan) | Hiçbir rotada arka servise gitmeyen istemci başlıkları: `X-User-Id`, `INTERNAL_API_KEY`, `X-API-Key`. |
| `InvokeAsync(context)` | Temizler; `ForwardSession` rotasında çerezi Bearer'a çevirir; diğer rotalarda `Cookie` ve `Authorization` başlığını siler; korumalı rotada çağıranı doğrular, geçerliyse `X-User-Id` ve `INTERNAL_API_KEY` ekleyip devam eder. |
| `Describe(refusal)` | Her ret için durum kodu ve mesaj. Karşılığı olmayan yeni bir ret testte yakalanır. |
| `RefuseAsync(context, refusal)` | Reddi problem gövdesiyle yazar; kota aşımında `Retry-After: 1` ekler. |
| `WriteUsage(response, usage)` | `X-RateLimit-Limit` ve `X-RateLimit-Remaining` başlıklarını yazar. |
| `ForwardSessionAsBearer(request)` | İstemci `Authorization` göndermediyse ve erişim çerezi varsa onu `Authorization: Bearer` başlığı yapar. |
| `NeedsCaller(routeMetadata)` | `RequireApiKey` yazılmışsa ve değeri `false` değilse true. `True` ya da yanlış yazılmış bir değer rotayı açmaz, korur. |
| `ForwardsSession(routeMetadata)` | Yalnız açıkça `true` ise true. |

### `gateway-service/Middleware/CrossOriginGuardMiddleware.cs`
Çerezli oturum için CSRF koruması: başka siteden gelen değişiklik isteklerini arka servise ulaşmadan durdurur (ADR 0009).

| Fonksiyon | Ne yapar |
|---|---|
| `InvokeAsync(context)` | GET, HEAD ve OPTIONS'ı olduğu gibi geçirir. Diğer yöntemlerde isteği `TrustedOrigins.Classify` ile sınıflar: `CrossOrigin` ise, ya da `NotABrowser` iken oturum çerezi taşıyorsa `403` yazar; aksi halde devam eder. |
| `CarriesSessionCookie(request)` | İstekte `element_session` ya da `element_refresh` çerezi olup olmadığını söyler. |
| `IsSafe(method)` | Yöntem GET, HEAD ya da OPTIONS ise true döner. |
| `WriteForbiddenAsync(context, detail)` | `Cross-Origin Request Refused` başlıklı `403` problem cevabını yazar. |

### `gateway-service/Middleware/TrustedOrigins.cs`
Bir isteğin tarayıcıda hangi sayfadan geldiğini, sayfadaki bir betiğin değiştiremeyeceği başlıklarla söyler.

| Fonksiyon | Ne yapar |
|---|---|
| `RequestSource` (enum) | `NotABrowser` (tarayıcı başlığı yok), `Trusted` (sitenin kendisi), `CrossOrigin` (başka bir köken). |
| `TrustedOrigins(origins)` | CORS izin listesini (`PUBLIC_WEB_ORIGIN` dahil) büyük-küçük harf duyarsız bir küme olarak saklar. |
| `Classify(request)` | `Sec-Fetch-Site` `same-origin` ya da `none` ise `Trusted`; `Sec-Fetch-Site` ve `Origin` ikisi de yoksa `NotABrowser`; aksi halde `Origin` listede ise `Trusted`, değilse `CrossOrigin` döner. |

### `gateway-service/RateLimitPolicy.cs`
IP başına sabit pencereli kotaların sayılarını, hangi isteğin hangi kotaya düştüğünü ve açık yanıt sınırlarını tanımlar.

| Fonksiyon | Ne yapar |
|---|---|
| `CreateLimiter()` | Kapının sınırlayıcısını kurar: her istek IP'sinin penceresinden geçer, canlı akış ve v2 isteği ayrıca IP'sinin yerlerinden birini alır. Yer, yanıt nasıl biterse bitsin geri verilir. |
| `Resolve(context)` | İsteğin istemci ağına, yöntemine ve yoluna bakarak kota anahtarını, izin sayısını ve pencere süresini seçer. |
| `ResolveOpen(context)` | IP'nin açık yanıt yerlerini döner (kuyruk yok): canlı akış için `StreamConnectionsPerIp` = 20, `/api/v2` için `ScienceAnswersPerIp` = 40; ikisi ayrı sayılır, diğer istekler için sınır yoktur. Akış sayısı bilerek geniştir: bir ofis ya da kampüs tek adresten çıkar ve reddedilen sayfa yoklamayla çalışmaya devam eder. |
| `WriteRejectionAsync(rejection, cancellationToken)` | `Retry-After` başlığını (pencerenin açılmasına kalan saniye; v2'nin yerleri dolduysa 1) ve problem gövdesini yazar; kayıt denemelerine, canlı fiyat akışına ve açık kalan v2 yanıtlarına özel birer mesaj gösterir. |
| `IsStreamRequest(request)`, `IsScienceRequest(request)`, `IsSignUpRequest(request)`, `IsRegisterBucketRequest(request)`, `IsPost(request)` | İsteğin hangi gruba girdiğini söyleyen küçük sorular. |
| `SessionPathPrefix` (sabit) | `/api/v1/auth/session`: altındaki yenileme ve çıkış istekleri giriş kotasına değil genel kotaya düşer. |

### `gateway-service/ClientIp.cs`
Hız sınırı için gerçek istemci adresini bulur ve hangi vekillere güvenileceğine karar verir.

| Fonksiyon | Ne yapar |
|---|---|
| `ResolveNetwork(context)` | Sınırların saydığı birim: istemcinin IPv4 adresi ya da IPv6'nın `/64` ağı. |
| `ResolveAddress(context)` | TCP bağlantısından başlayıp `X-Forwarded-For` listesini sağdan sola yürür; güvenilen vekil olmayan ilk adresi döner. Adres olmayan bir parçada durur. |
| `IsTrustedProxy(address)` | Adres loopback ise ya da `TRUSTED_PROXY_CIDRS` listesinde (liste boşsa özel/yerel ağlarda) ise güvenilir sayar. |
| `ReadTrustedNetworks()` | Listeyi okur; bozuk bir parça için hata fırlatır. `Program.cs` açılışta çağırdığı için yazım hatası kapıyı açılmadan durdurur. |

### `gateway-service/AwayProblem.cs`
Kapının kendi yazdığı hata gövdeleri: neyin olmadığı ve, bir kesintiyse, ne zaman yeniden deneneceği.

| Fonksiyon | Ne yapar |
|---|---|
| `WriteAsync(context, status, detail)` | `502`, `503` ya da `504` için problem gövdesini ve `Retry-After: 5` başlığını yazar. |
| `LeaveRoomForAMissingBodyAsync(context)` | Servisin açıklamadığı hatadan `Content-Length: 0` başlığını kaldırır. ASP.NET Core olmayan yolu, yanlış yöntemi ve eksik oturumu gövdesiz yanıtlar; başlık kalsaydı kapı da bir şey yazamazdı. |
| `WriteMissingBodyAsync(context)` | `/api` altında gövdesiz kalan hataya gövde verir. v2'de `type` alanı yayımlanmış sözleşmenin (RFC 9110 bağlantısı) parçası olduğu için ortak yazıcıyı kullanmaz. Bir servisin kendi yazdığı yanıta dokunmaz. |

### `gateway-service/UpstreamConnection.cs`
Arka servise TCP bağlantısını isim çözümüyle birlikte 2 saniyede açar ya da vazgeçer.

| Fonksiyon | Ne yapar |
|---|---|
| `BufferBytes` (sabit) | Bir soket tamponunun boyutu, 64 KB. İstemci tarafındaki soketler de (`Program.cs`) bunu kullanır. |
| `OpenAsync(context, cancellationToken)` | YARP'ın ve identity istemcisinin `ConnectCallback`'i. Süre dolunca iptal değil "bağlantı zaman aşımı" hatası fırlatır; yanıt iki durumda da `502`'dir, ama logda servise ulaşılamadığı okunur. |

Yapılandırma ve dağıtım dosyaları: `appsettings.json` (YARP rotaları ve `RequireApiKey`/`ForwardSession` meta verileri, kümeler ve sessizlik sınırları, varsayılan ayarlar), `appsettings.Development.json` (log seviyeleri ve identity ile aynı geliştirme `JwtSettings:Secret` değeri), `Properties/launchSettings.json` (yerel port 5010), `Dockerfile` (iki aşamalı imaj; root olmayan `$APP_UID` kullanıcısıyla çalışır, diske hiçbir şey yazmaz).

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `RedisConnection` | `localhost:6379` | Sayaçlar, anahtar kayıtları, oturum işaretleri ve hazırlık kontrolü için Redis bağlantısı. identity aynı Redis'e bağlanmalıdır, yoksa iptal işaretleri kapıya ulaşmaz. Bağlantı metni `connectTimeout` (2000) ve `asyncTimeout` (1000) değerlerini ezebilir. |
| `IdentityServiceInternalUrl` | `http://localhost:5001` | API anahtarının sorulduğu identity servisinin iç adresi. |
| `INTERNAL_API_KEY` | `<yerel-varsayılan>` (appsettings) | Identity'ye iç sorguda ve arka servislere iletilen iç servis anahtarı; Production'da geliştirme değeri kabul edilmez. |
| `PUBLIC_WEB_ORIGIN` | yok | Genel yayındaki web sitesinin kökeni; CORS izin listesine ve dolayısıyla çerezli değişiklik isteklerinin kabul edildiği kökenlere eklenir. |
| `TRUSTED_PROXY_CIDRS` | boş (loopback + özel/yerel ağlar) | Virgülle ayrılmış CIDR listesi; `X-Forwarded-For` yalnız bu vekillerden okunur. Bozuk liste kapıyı açılışta durdurur. Tek başına Caddy için özel ağlar yeter. Caddy'nin önüne başka bir vekil (ör. Cloudflare) konursa onun ağları özel ağların **yanına** eklenir ve aynı ağlar Caddyfile'da `trusted_proxies` olarak da yazılır; yalnız biri yetmez (yukarıdaki "İstemci IP'si" bölümü). |
| `Cors:AllowedOrigins` | `appsettings.json`: `http://localhost:3000`, `http://localhost:5173`, `http://localhost:6241` ve aynılarının `127.0.0.1` biçimi (ayar hiç yoksa koddaki yedek liste 6241'siz ilk dördüdür) | Çerezli/kimlikli çağrılara izin verilen web kökenleri; `CrossOriginGuardMiddleware` de bu listeye bakar. |
| `ReverseProxy:Routes` | `appsettings.json` içindeki rota listesi | Hangi yolun hangi kümeye gideceği ve hangi rotanın çağıran istediği (`Metadata.RequireApiKey`). |
| `ReverseProxy:Clusters:<küme>:Destinations:destination1:Address` | `http://localhost:5001` … `5009` (science) | Arka servislerin adresleri; Docker'da `ReverseProxy__Clusters__...` ile servis adlarına çevrilir. |
| `ReverseProxy:Clusters:<küme>:HttpRequest:ActivityTimeout` | `00:00:30`; `element-cluster` için `00:01:00` | Arka servisin en çok ne kadar sessiz kalabileceği. `element-cluster` değeri 20 saniyelik akış nabzından uzun kalmalıdır. |
| `JwtSettings:Secret` | yok (Development'ta `appsettings.Development.json`'daki geliştirme değeri); hiç yoksa kapı açılmaz | Web oturumunun erişim token'ını doğrulama sırrı; identity ile aynı değer olmalıdır (compose ikisine de `JWT_SECRET` verir). Production'da zayıf değer reddedilir. |
| `JwtSettings:Issuer`, `JwtSettings:Audience` | `ElementGateway`, `ElementMicroservices` | Token'da beklenen yayıncı ve hedef kitle; identity ile aynı olmalıdır. |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Production` iken geliştirme sırlarıyla başlamayı reddeder. |

## Tasarım ilkeleri

**1. Sınırlı bağlam.** Kapının bağlamı tek sorudur: "Bu isteği kim gönderiyor ve şimdi geçebilir mi?" Hesabın, anahtarın, oturumun ve siparişin kendisi başka bağlamlara aittir; kapı onların yalnız kapıda görünen yüzünü bilir.

| Terim | Anlamı | Koddaki tip |
|---|---|---|
| Çağıran (caller) | Korumalı bir rotayı kullanan hesap; anahtarla ya da oturumla tanınır | `CallerCheck.Accepted` |
| API anahtarı | identity'nin verdiği biçimdeki sır ve onun özeti | `ApiKey` |
| Sahip | Anahtarın ait olduğu hesap ve saniyelik hakkı | `ApiKeyOwner` |
| Hatırlanan anahtar | Yakın zamanda onaylanmış ya da iptal edilmiş anahtar | `RememberedKey` |
| Oturum | Geçerli bir erişim token'ının adını verdiği hesap ve oturum | `WebSessionIdentity` |
| Kota kullanımı | Bu saniyenin hakkından ne kadarı kullanıldı | `QuotaUsage` |
| Ret | Çağıranın neden geçemediği | `CallerCheck`'in diğer yedi hâli |

Sahip olmadıkları: hesap, şifre ve anahtarın iptali (identity), sipariş ve bakiye (order, wallet), bilimsel veri (science). Bağlam haritası:

```text
web uygulaması, betikler
        |  HTTPS (Caddy: X-Forwarded-For'a gördüğü adresi ekler)
        v
   gateway-service --- sorar ---> identity-service      üst akış; IdentityKeyDirectory cevabı çevirir (ACL)
        |        \--- okur/yazar -> Redis <-- işaretler -- identity-service
        |                           ortak dil: ApiKeyCacheEntry, WebSession (shared-lib, tek tanım)
        v
   catalog, compound, science, order, wallet, inventory, shipment, notification
        alt akış; kapıya güven sözleşmesi: X-User-Id, INTERNAL_API_KEY, X-Request-Id
```

**2. DDD.** Kapıda **aggregate yoktur ve bu bilinçlidir**. Aggregate, birlikte değişen ve diske yazılan bir durumun kuralını korur; kapının kalıcı durumu yoktur, Redis'teki her değer saniyeler ya da dakikalar içinde kendiliğinden kaybolur ve yeniden üretilebilir. Olay da yayınlamaz. Korunan kurallar değer nesnelerinde ve iki kullanım durumundadır:

| Kural | Nerede korunur | Hangi test bekçilik eder |
|---|---|---|
| Biçimi bozuk anahtar ne Redis'e ne identity'ye gider | `ApiKey.Parse` (özel kurucu) | `ApiKeyTests`, `ApiKeyAuthenticatorTests` |
| Anahtar loga düşmez | `ApiKey.ToString`, `RedisCallerStore.AskAsync` | `AKey_DoesNotPrintItself`, `...TheLogNamesNoKey` |
| Sahipsiz ya da kotasız cevap sahip değildir | `ApiKeyOwner` kurucusu | `AnAnswerThatNamesNobody_IsAnOutage` |
| İptal, onaydan üstündür | `RememberedKey.Revoked` dalı ve Redis'te `NX` | `ARevocationDuringTheCheck_IsNotForgotten`, `ARevocation_IsNotOverwrittenByAConfirmation` |
| Kota N ise N+1. istek geçmez | `QuotaUsage.IsExceeded` | `AQuotaOfTen_EndsWithTheTenthRequest` |
| Bilinmeyen durum ret demektir | `CallerQuota`, `SessionAuthenticator` | `ARequestThatCannotBeCounted_IsRefused`, `NotKnowingWhetherASessionEnded_IsARefusal...` |
| Her rotanın kapısı bellidir | `appsettings.json` meta verisi, `NeedsCaller` | `RouteTableTests` |

**3. SOLID ve OOP.**

- **S:** önceki `ApiKeyValidator.cs` (249 satır) biçim, önbellek, HTTP, kota ve hata metnini birlikte taşıyordu. Şimdi kural `Callers/` içinde, Redis ve HTTP `Adapters/` içinde, durum kodu ve başlıklar `ApiKeyValidationMiddleware` içindedir; her birinin değişme nedeni ayrıdır.
- **O:** sonuçlar metin ya da durum koduyla değil, kapalı `CallerCheck` hiyerarşisiyle taşınır. C# böyle bir `switch`'in eksiksizliğini denetlemediği için bunu `CallerRefusalTests.NoOutcome_IsWithoutAnAnswer` yapar.
- **L:** `RedisCallerStore` ile testlerdeki `FakeCallerStore` aynı sözleşmeye uyar: cevap ya da `UnavailableException`. Kurallar hangisiyle çalıştığını bilmez.
- **I:** Redis tek büyük arayüz değil, üç küçük porttur; `SessionAuthenticator` anahtarları hiç görmez, `CallerQuota` yalnız sayacı bilir.
- **D:** `Callers/` ASP.NET, Redis, `HttpClient` ya da ayarları tanımaz. `ArchitectureTests` imzalara, alanlara ve yerel değişkenlere bakıp bunu zorlar.
- **OOP:** tipler değişmez ve kurulduğu anda geçerlidir; özel kurucular geçersiz hâli imkânsız kılar. Kalıtım yalnız kapalı kümeler için kullanılır.

| Port | Bağdaştırıcı | Testteki karşılığı |
|---|---|---|
| `IApiKeyDirectory` | `IdentityKeyDirectory` (HTTP) | `FakeKeyDirectory` |
| `IRememberedKeys`, `IEndedSessions`, `IRequestCounter` | `RedisCallerStore` | `FakeCallerStore` |
| `TimeProvider` (.NET) | `TimeProvider.System` | `ManualClock` |

`SessionTokenReader` için arayüz yoktur: dışarıya çıkmaz, testler onu gerçek token'larla çalıştırır.

**4. ACID.** Kapının veritabanı, dolayısıyla veritabanı işlemi yoktur; outbox ve inbox da yoktur. Yerine verdiği güvenceler:

| İşlem | Sınır | Eşzamanlılık | Tekrarlanırsa | Süreç ortasında ölürse |
|---|---|---|---|---|
| İsteği saymak | Tek `MULTI/EXEC`: `INCR` + `EXPIRE` | Redis komutları sıraya koyar; aynı andaki 200 istek 1…200 alır | Bilerek yeniden sayılır | İkisi de yazılır ya da hiçbiri; süresiz sayaç kalamaz |
| Anahtarı hatırlamak | Tek komut: `SET EX 30 NX` | İlk yazan kazanır; iptal işareti varsa yazılmaz | Zararsız | Hatırlanmaz, sonraki istek sorar |
| İptal ve oturum kapatma | identity kendi commit'inden sonra yazar | Kapı her istekte okur | Zararsız | İşaret yazılamadıysa anahtar en çok 30 saniye, oturum en çok token ömrü (15 dk) kadar yaşar |
| IP penceresi ve açık yanıt yeri | Süreç belleği | `System.Threading.RateLimiting` | Sayılır | Yeniden başlatmada sıfırlanır |
| İsteği iletmek | Bir istek, bir iletim | Yok | Kapı **asla yeniden denemez** | İstemci bağlantı hatası görür; siparişte tekrarı `Idempotency-Key` güvenli kılar |

En önemli akış, ilk kez kullanılan bir anahtarla sipariş vermektir. Her adımda çökerse:

1. Biçim ve hafıza kontrolü: hiçbir şey yazılmadı, istemci yeniden gönderir.
2. identity'ye soruldu, cevap gelmeden çöktü: identity yalnız okudu.
3. Cevap geldi, hatırlanmadan çöktü: sonraki istek bir kez daha sorar.
4. Sayıldı, iletilmeden çöktü: o saniyenin hakkından bir istek eksilir, 2 saniyede silinir.
5. İletildi, yanıt dönmeden çöktü: sipariş alınmış olabilir. Kapı bunu bilemez; istemci aynı `Idempotency-Key` ile sorar, tekrarı order-service tanır.

Tutarlılık yönü yazılıdır. **Redis yoksa korumalı rotalar kapanır** (kota ve oturum işareti bilinemez), açık rotalar etkilenmez. **identity yoksa** son 30 saniyenin anahtarları çalışır, diğerleri `503` alır. İkisinde de belirsizlik geçiş hakkı vermez.

**Ara katman sırası** da bir güvencedir: hız sınırı, başka site denetiminden ve kimlik denetiminden **önce** gelir. Tersi olsaydı reddedilen istek bedava olur, anahtar denemesi sınırsız sürerdi. `PipelineOrderTests` bunu sabitler: aynı IP'den 60 yanlış anahtardan sonra identity'ye artık sorulmaz.

**5. TDD.**

| Katman | Dosyalar | Ne kadar |
|---|---|---|
| Değerler ve kurallar (G/Ç yok) | `ApiKeyTests`, `ApiKeyAuthenticatorTests`, `SessionAuthenticatorTests`, `CallerRefusalTests`, `ClientIpTests`, `RateLimitPolicyTests` | milisaniyeler |
| HTTP çevirisi | `SessionRouteTests`, `TrustedHeaderTests`, `CrossOriginGuardTests` | milisaniyeler |
| Bağdaştırıcılar | `IdentityKeyDirectoryTests`, `IdentityConnectionTests`, `SessionTokenReaderTests`; `RedisCallerStoreTests` gerçek Redis'te (Testcontainers) | birkaç saniye |
| Bütün kapı, gerçek `appsettings.json` | `RouteTableTests`, `ScienceRouteTests`, `PipelineOrderTests`, `OutageTests`, `TransportTests`, `SlowReaderTests`, `StalledCallerTests` | birkaç saniye |
| Mimari | `ArchitectureTests` | milisaniyeler |

Toplam 261 test. Yeni bir kural önce testle yazılır. Gerçek bir örnek: eski kod, kapandı işaretini okuyamayınca "işaret yok" sayıyordu; sayaç o sırada çalışıyorsa kapatılmış oturum geçiyordu. Önce test yazıldı ve eski kodda kırmızı görüldü ("nobody could say whether this session was ended"):

```csharp
[Fact]
public async Task NotKnowingWhetherASessionEnded_IsARefusal_EvenWhenTheQuotaCouldBeCounted() =>
    (await CheckAsync(new FakeCallerStore { SessionsUnreadable = true }, Session))
        .Should().Be(new CallerCheck.CallerStoreUnavailable());
```

Sonra `SessionAuthenticator` içindeki `catch` dalı ret döndürecek şekilde yazıldı, en son o satır silinip testin yine kızardığı doğrulandı. Yeni bir **ret nedeni** eklerken sıra şudur: `SessionAuthenticatorTests` ya da `ApiKeyAuthenticatorTests` içine davranış, `CallerCheck` içine yeni kayıt, kural; `CallerRefusalTests` durum kodu ve mesaj isteyene kadar kırmızı kalır. Yeni bir **rota** eklerken `RouteTableTests.Routes` satırı istenir.

**6. Bilinen sınırlar ve bilinçli tercihler.**

- IP pencereleri süreç belleğindedir. İkinci bir kapı örneği her IP'ye ikinci bir hak verir; bugün tek örnek çalışır. Anahtar ve hesap kotaları Redis'te ortaktır.
- Açık yanıt sınırı yalnız canlı akışta ve v2'dedir. v1 yanıtları küçük sayfalardır ve yalnız pencereye tabidir.
- Açık yanıt, kapının yazmayı bitirmediği yanıttır. İstemcinin bilgisayarının ya da Caddy'nin tamponuna sığan küçük bir yanıt okunmamış olsa da bitmiş sayılır; o artık arka serviste yer tutmaz.
- Çok yavaş ama durmadan okuyan istemci yerini korur: Kestrel saniyede 240 baytın altını, YARP 30 saniyelik sessizliği keser. Böyle bir istemci yalnız kendi 40 yerini doldurur.
- 3000 bağlantı sınırı adres başına değildir: kapının portu doğrudan açıksa tek bir istemci bütün yerleri tutabilir ve onlar kesilene kadar (bitmeyen başlıklar 30, boş bağlantı 130 saniye) yeni bağlantı kabul edilmez. Süreç ayakta kalır. Genel kurulumda port kapalıdır ve kapıya yalnız Caddy bağlanır.
- 64 KB'lık tampon uzak bir istemcide bağlantı başına hızı sınırlar (100 ms gecikmede saniyede yaklaşık 1 MB). Bu yalnız kapıya doğrudan bağlanan istemci için geçerlidir; Caddy'nin arkasında istemciyle Caddy konuşur.
- Pencereler sabittir: iki pencerenin sınırında kısa süre iki katı istek geçebilir.
- Redis yokken korumalı istek `503` alır, geçirilmez: kota ve iptal işareti okunamadan kimseye güvenilmez. `401` yanlış olurdu, web uygulamasını kesinti yüzünden oturumu kapatmaya iterdi.
- identity, tanımadığı anahtara da tanımadığı kapıya da `401` döner; ikisini yalnız yanıtın metni ayırır ve kapı o metne bakar. Metin identity'de değişirse tanınmayan anahtarlar `503` alır; gerçek identity ile çalışan `UnknownKey_Is401EveryTime_AndIsNotRemembered` testi bunu yakalar. identity kapıyı `403` ile reddetseydi metne gerek kalmazdı.
- Devre kesici, pasif sağlık denetimi ve yeniden deneme yoktur. Küme başına tek hedef vardır, seçilecek ikinci hedef yoktur; 2 saniyelik bağlantı sınırı beklemeyi zaten keser.
- `TRUSTED_PROXY_CIDRS` boşken özel ağların tamamı vekil sayılır. Yerelde kolaylıktır; kapının portu ortak bir ağa açılacaksa liste verilmelidir.
- `X-Request-Id` istemciden gelebilir; logları birleştirmeye yarar, kanıt değildir.
- İmaj, shared-lib'in getirdiği ama kapının yüklemediği MassTransit, EF Core ve Npgsql dosyalarını (yaklaşık 12 MB) taşır. Ayrıntı [shared-lib sayfasında](shared-lib.md#tasarım-ilkeleri).

## Testler

Birim testleri `deploy/tests/Element.Gateway.Tests/` altındadır (261 test):

- `ApiKeyTests.cs`: anahtarın biçimi, özeti, kendini yazdırmaması; sahibin geçerli olması; kotanın sınır değeri.
- `ApiKeyAuthenticatorTests.cs`: anahtar yok, bozuk, tanınmıyor, iptal edilmiş; hatırlanan sahipte identity'ye sorulmaması ve kotanın yine sayılması; identity çökükken hatırlanan anahtarın çalışması; onayın bir kez sorulması; doğrulama sırasında gelen iptalin unutulmaması; hafıza okunamaz ve yazılamazken isteğin geçmesi; sayılamayan isteğin reddi; anahtar başına ayrı kota ve yeni saniyede yeni hak; ayrılan istemcinin kesinti sayılmaması.
- `SessionAuthenticatorTests.cs`: hesabın kotası, kapanan oturum, okunamayan işaretin ret olması.
- `CallerRefusalTests.cs`: her reddin durum kodu ve metni sözleşmedir; karşılığı olmayan ret kalmaz.
- `IdentityKeyDirectoryTests.cs`: sorunun biçimi, sahip ve "yok" cevapları; 404, 429, 400, 3xx, 5xx, boş, bozuk ve sahipsiz cevapların kesinti sayılması; kapının kendisinin reddedilmesinin müşteri hatası sayılmaması ve logda ne onarılacağının yazması; logda anahtar olmaması.
- `IdentityConnectionTests.cs`: gerçek soketlerle; ham anahtarı taşıyan çağrı yönlendirmeyi izlemez, makinenin vekil ayarını (`HTTP_PROXY`) kullanmaz; reddedilen kapı `503` verir ve hiçbir şey hatırlamaz.
- `TransportTests.cs`: kapı gerçek Kestrel üzerinde; 1 MB gövde geçer, bir bayt fazlası `413` olur ve servise ulaşmaz (parçalı gövde dahil); istemcinin `X-Forwarded-Host`, `-Proto` ve `-Prefix` başlıkları yanıtlardaki bağlantıları değiştiremez.
- `RedisCallerStoreTests.cs`: gerçek Redis'te 30 saniyelik kayıt, iptalin üzerine yazılmaması, 200 eşzamanlı isteğin eksiksiz sayılması, süresiz kalmış bir sayacın bile süre alması, tek işlem. Docker yoksa bu testler atlanır ve atlandığı raporda görünür.
- `SessionRouteTests.cs`, `TrustedHeaderTests.cs`: hangi rotada hangi başlığın arka servise gittiği; sahte `X-User-Id` ve `INTERNAL_API_KEY`; anahtarla çerez birlikte gelince anahtarın geçerliliği; işaretin yazımı ne olursa olsun rotanın korunması; problem gövdesinin biçimi.
- `RouteTableTests.cs`: `appsettings.json` içindeki 26 rotanın her biri dışarıdan çağrılır: açık mı, çağıran mı ister, oturumu mu iletir, hangi kümeye gider. Tabloya yazılmamış rota testi kırar. Sessizlik sınırları da buradadır.
- `ScienceRouteTests.cs`: v2'nin tamamının science-service'e gitmesi, GET ve HEAD, ön istek, CORS başlıkları, ETag ve gzip'in değişmeden geçmesi, kapının kendi v2 hatalarının problem olması.
- `PipelineOrderTests.cs`: anahtar denemesinin ve sahte site isteklerinin IP sınırına sayılması.
- `OutageTests.cs`: gerçek soketlerle; bağlantı kabul etmeyen servis birkaç saniyede `502` ve hatanın zaman aşımı olarak adlandırılması, susan servis `504`, 48 KB yanıt başlığı geçer, 100 KB temiz bir `502` olur; v1'in kapalı bir servisi okunur bir gövde ve `Retry-After: 5` ile bildirilir; Redis yokken korumalı istek 3 saniyeden kısa sürede `503`, açık istekler etkilenmez, `/health` `Degraded`; identity yokken `503`; dolu bir servisin `503` yanıtının gövdesi ve `Retry-After` başlığıyla geçmesi; yarıda kesilen yanıtın istemcide de kesilmesi.
- `SlowReaderTests.cs`: gerçek soketlerle; okumayan 40 istemciden sonra aynı adrese `429` ve `Retry-After: 1`, başka adresin ve v1'in etkilenmemesi; kaybolan istemcinin ve okumayı bırakıp kesilen istemcinin yerlerinin boşalması.
- `StalledCallerTests.cs`: okuması duran istemci için arka servisten, gövdeyi okumayan servis için istemciden en çok 600 KB alınması; 30 KB başlığın hâlâ geçmesi; bağlantı sayısı sınırı. Soket tamponlarının büyümesi yalnız Linux'ta görülür: bu dosyayı değiştirince testleri bir Linux kapsayıcısında da çalıştır.
- `ClientIpTests.cs`: sağdan sola okuma, birden çok başlık satırı, port ve IPv6 biçimleri, `/64` ağı, `TRUSTED_PROXY_CIDRS` ve bozuk listenin açılışı durdurması.
- `RateLimitPolicyTests.cs`: 5/dk, 15/dk ve 60/10 sn sayıları, hangi yolun hangi kotaya düştüğü, IPv6 ağının tek istemci sayılması, 20 açık akış, 40 açık v2 yanıtı ve boşalan yer, `Retry-After`.
- `SessionTokenReaderTests.cs`: başka sırla imzalanmış, süresi geçmiş, başka yayıncı ya da hedef kitleli, imzasız ya da başka algoritmalı token'ların reddi; 30 saniyelik saat payı.
- `CrossOriginGuardTests.cs`: GET'lerin her zaman geçmesi; `Sec-Fetch-Site: cross-site`, izinsiz `Origin` ve başlıksız çerezli değişiklik isteklerinin `403` alması.
- `ArchitectureTests.cs`: `Callers` hiçbir çerçeveyi tanımaz; ara katman Redis'e ya da HTTP istemcisine doğrudan uzanmaz.

Çalıştırmak için:

```powershell
dotnet test deploy/tests/Element.Gateway.Tests/Element.Gateway.Tests.csproj
```

Uçtan uca davranış (gerçek identity, Postgres ve Redis ile: anahtarın bir kez sorulup hatırlanması, iptal, şifre değişikliği, çıkış ve hesap silmeden sonraki ilk istekte ret, identity çökükken hatırlanan anahtarın çalışması) `deploy/tests/Element.Services.IntegrationTests/` altındaki `GatewayApiKeyIntegrationTests.cs` ve `WebSessionIntegrationTests.cs` içindedir; Docker gerektirir:

```powershell
dotnet test deploy/tests/Element.Services.IntegrationTests/Element.Services.IntegrationTests.csproj --filter "FullyQualifiedName~GatewayApiKey|FullyQualifiedName~WebSession"
```
