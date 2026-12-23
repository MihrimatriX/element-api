# Ortak kütüphane (shared-lib)

> Platformun .NET servislerinin paylaştığı kod: olay sözleşmeleri, gateway ile identity'nin ortak kayıt biçimleri ve her serviste aynı olması gereken HTTP, log ve başlangıç davranışı.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10 sınıf kütüphanesi (`Element.Shared`), MassTransit 8.3, EF Core 9, Serilog, RabbitMQ.Client |
| Port | Yok (kendi başına çalışan bir süreç değildir) |
| Klasör | `shared-lib/` |
| Veri | yok |
| Mesajlaşma | Kendisi yayınlamaz ve dinlemez; 18 olayın sözleşmesini tanımlar |

## Ne işe yarar?

shared-lib bir kütüphanedir, kendi başına çalışmaz. gateway, identity, catalog, compound, shipment ve notification servisleri onu `ProjectReference` ile projelerine ekler. science-service eklemez; bilim API'si platformdan bağımsız çalışabilmelidir (v2 kataloğunun kodu da artık oradadır, burada değildir).

İçinde üç farklı türde kod vardır ve her biri başka bir nedenle değişir:

- **Olay sözleşmeleri** (`Events/`). Sipariş akışındaki (saga) bütün mesajların tip adı ve alanları burada tanımlıdır. MassTransit mesaj adresini (URN) tip adından ve `Element.Shared.Events` ad alanından üretir. order-service (Node) ve wallet/inventory (Java) bu DLL'i yüklemez, aynı adları kendi kodlarında tekrarlar. Bir adı yalnız burada değiştirmek her dilde derlenir ama mesajlar sessizce kaybolur; `EventContractTests` bunu derleme sonrası ilk testte yakalar.
- **Ortak kayıt biçimleri** (`ApiKeys/`, `Sessions/`). identity'nin Redis'e ve çerezlere yazdığı, gateway'in okuduğu değerlerin tek tanımı.
- **Servis iskeleti** (`Extensions/`, `Middleware/`, `Http/`, `Health/`, `Text/`). Her serviste aynı olması gereken davranış: aramada harflerin nasıl karşılaştırıldığı, log satırının biçimi, `X-Request-Id`, hata gövdesi, sağlık uçları, RabbitMQ bağlantısı, veritabanı açılışı ve production sır denetimi.

Kütüphanede iş kuralı yoktur; fiyat, stok ve ödeme mantığı servislerde kalır. Veritabanı şeması ve `/metrics` ya da `/health-ui` uçları da burada yer almaz.

## Uç noktalar

shared-lib kendi başına uç açmaz. Aşağıdaki uçlar, `MapStandardOpsEndpoints` çağıran her .NET servisinde (gateway, identity, catalog, compound, shipment, notification) aynı şekilde bulunur.

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/info` | Herkese açık | Servisin adını, sürümünü, ortamını ve servisin verdiği bağlantıları döndürür. |
| GET | `/health/live` | Herkese açık | Hiçbir bağımlılığı denetlemeden sürecin cevap verdiğini gösterir. |
| GET | `/health/ready` | Herkese açık | Servisin kaydettiği bütün sağlık kontrollerini çalıştırır: PostgreSQL, gateway'de Redis, MassTransit kullanan servislerde veri yolunun kendi kontrolü (`masstransit-bus`). |
| GET | `/health` | Herkese açık | `/health/ready` ile aynı yanıt. |

## Mesajlar

shared-lib mesaj yayınlamaz ve dinlemez, yalnız aşağıdaki olayların sözleşmesini tanımlar. "Yön" sütunundaki "Tanımlar" bunu anlatır. Olayı kimin yayınladığı "Ne zaman", kimin dinlediği "Ne yapar" sütunundadır.

| Yön | Olay | Ne zaman | Ne yapar |
|---|---|---|---|
| Tanımlar | `OrderSubmittedEvent` | order-service yeni bir sipariş aldığında yayınlar. | inventory-service dinler ve siparişin stoğunu ayırmaya çalışır. |
| Tanımlar | `StockReservedEvent` | inventory-service stoğu ayırdığında yayınlar. | order-service saga'sı dinler ve ödeme talebine geçer. |
| Tanımlar | `StockReservationFailedEvent` | inventory-service stoğu ayıramadığında yayınlar. | order-service saga'sı dinler ve siparişi başarısız sayar. |
| Tanımlar | `PaymentRequestedEvent` | Stok ayrıldıktan sonra order-service yayınlar. | wallet-service dinler ve müşterinin KREDI bakiyesinden düşer. |
| Tanımlar | `PaymentProcessedEvent` | wallet-service ödemeyi aldığında yayınlar. | order-service saga'sı dinler ve kargo talebine geçer. |
| Tanımlar | `PaymentFailedEvent` | wallet-service ödemeyi alamadığında (ör. yetersiz bakiye) yayınlar. | order-service saga'sı dinler, siparişi başarısız sayar ve stoğu bıraktırır. |
| Tanımlar | `PaymentRefundRequestedEvent` | Sipariş iptal olduğunda ya da zaman aşımına uğradığında order-service yayınlar. | wallet-service dinler ve düşülmüş KREDI'yi iade eder. |
| Tanımlar | `AssetsCreditedEvent` | Kargo yola çıktıktan sonra order-service yayınlar. | wallet-service dinler ve satın alınan gramları müşterinin varlıklarına yazar. |
| Tanımlar | `OrderStockReleaseEvent` | Sipariş başarısız olduğunda order-service yayınlar. | inventory-service dinler ve ayrılan stoğu geri bırakır. |
| Tanımlar | `ElementPricesChangedEvent` | catalog-service birlikte değişen fiyatlar için bir kez yayınlar: simülatör turunda bütün elementler, tamamlanan sipariş ya da desk satışında tek element. | Değişim anını (`ChangedAt`) ve yeni fiyatları (`Prices`, her biri `ElementPriceItem`: sembol, fiyat) taşır. catalog-service kendi olayını canlı fiyat akışı için dinler; notification-service `price.updated` webhook'unu bu olaydan üretir. Eski, element başına yayınlanan `ElementPriceChangedIntegrationEvent` kaldırıldı (dinleyeni yoktu). |
| Tanımlar | `OrderCompletedEvent` | Sipariş başarıyla tamamlandığında order-service yayınlar. | inventory-service dinler ve ayrılan stoğu kalıcı olarak düşer; catalog-service dinler ve son fiyatı yukarı iter. |
| Tanımlar | `UpdateOrderStatusEvent` | order-service siparişin durumu değiştiğinde yayınlar. | notification-service dinler ve durumu kullanıcının kayıtlı webhook adreslerine iletir. |
| Tanımlar | `ElementSoldEvent` | wallet-service masada (desk) bir satış yapıldığında yayınlar. | catalog-service ve inventory-service dinler; stok geri eklenir ve son fiyat aşağı itilir. |
| Tanımlar | `StockLevelsChangedEvent` | inventory-service bir sembolün stoğu ya da rezervi her değiştiğinde yayınlar (haftalık takviyede yükselen semboller tek olayda). | catalog-service dinler ve element satırındaki stok kopyasını günceller; her düzey (`StockLevelItem`: sembol, stok, rezerv, sürüm) sürümüne bakılarak alınır, eskisi atılır. |
| Tanımlar | `ShipmentRequestedEvent` | Ödeme alındıktan sonra order-service yayınlar. | shipment-service dinler ve kargoyu oluşturur. |
| Tanımlar | `ShipmentDispatchedEvent` | shipment-service kargoyu yola çıkardığında yayınlar. | order-service saga'sı dinler, takip numarasını kaydeder ve siparişi tamamlar. |
| Tanımlar | `ShipmentFailedEvent` | shipment-service kargoyu oluşturamadığında yayınlar. | order-service saga'sı dinler, siparişi başarısız sayar, stoğu bıraktırır ve iade ister. |
| Tanımlar | `UserDeletedEvent` | identity-service bir hesabı sildiğinde yayınlar ve yaklaşık yarım saat sonra bir kez daha yayınlar. | Hesabın kimliğini (`UserId`) ve silinme zamanını (`DeletedAt`) taşır. wallet-service cüzdanı, holdings'i ve defteri; shipment-service kargo kayıtlarını; order-service bitmiş siparişleri siler. Dinleyenler yalnızca sildiği için tekrar zararsızdır. |

Mesajların gövdesinde iki ayrıntı vardır. Alan adları camelCase'tir. .NET `decimal` alanları **metin** olarak yazar (`"price": "12.5"`) ama sayıyı da okur; Node ve Java sayı yazar. Java okuyucuları yalnız sayı kabul eder, metin gelirse hata vermeden sıfır okur. Bugün Java'nın dinlediği hiçbir `decimal` alanı .NET'ten gelmez, bu yüzden sorun yoktur; `NoJavaService_ConsumesADecimalThatDotNetWrote` testi böyle bir olay eklenirse kırılır.

## Kod haritası

### `shared-lib/ApiKeys/ApiKeyCacheEntry.cs`
Gateway'in doğruladığı API anahtarı için Redis'te tuttuğu kaydın ve identity'nin iptalde üzerine yazdığı işaretin tek tanımı (ADR 0007). İki servis de buradan okur; iki ayrı kopya ayrışırsa iptal edilen anahtar çalışmaya devam eder.

| Fonksiyon | Ne yapar |
|---|---|
| `Revoked` (sabit) | identity'nin iptal edilen ya da hesabı silinen anahtar için yazdığı değer: `revoked`. |
| `ActiveFor` | Gateway'in doğrulanmış anahtara güvendiği süre: 30 saniye. İşaret yazılamadığında iptal edilmiş bir anahtarın en çok bu kadar çalışabileceği anlamına da gelir. |
| `RevokedFor` | İptal işaretinin kaldığı süre: 5 dakika. Gateway yalnız boş yere yazdığı için işaret dururken yolda olan bir doğrulama anahtarı geri getiremez. |
| `RedisKey(keyHash)` | Kaydın Redis anahtarı: `apikey:<SHA-256 özeti>`. |
| `Active(userId, rateLimitTps)` | Gateway'in doğrulanmış anahtar için yazdığı değer: `active:<kullanıcı kimliği>:<saniyelik kota>`. |
| `TryReadActive(entry, out userId, out rateLimitTps)` | `Active` ile yazılmış değeri okur. İptal işareti, boş değer, bozuk kimlik, sıfır ya da eksi kota ve başka her şey için `false` döner ve çağırana kullanıcı kimliği bırakmaz. |

### `shared-lib/Sessions/WebSession.cs`
Web oturumunun identity'nin verdiği ve gateway'in okuduğu biçimdeki tek tanımı (ADR 0009): iki çerez, iki tarafın uyması gereken token ayarları ve süresi dolmadan kapanan oturumun Redis işareti. İki ayrı kopya ayrışırsa ya web uygulaması dışarıda kalır ya da kapanan oturumlar çalışmaya devam eder.

| Fonksiyon | Ne yapar |
|---|---|
| `AccessCookieName`, `AccessCookiePath` (sabitler) | Erişim token'ının çerezi `element_session`, yolu `/api/v1` (bilim API'sine gitmez). |
| `RefreshCookieName`, `RefreshCookiePath` (sabitler) | Yenileme token'ının çerezi `element_refresh`, yolu `/api/v1/auth/session` (yalnız yenileme ve çıkış uçlarına gider). |
| `SessionIdClaim` (sabit) | Erişim token'ının ait olduğu oturumu söyleyen JWT iddiası: `session_id`. |
| `DefaultIssuer`, `DefaultAudience` (sabitler) | Ayar yokken beklenen yayıncı (`ElementGateway`) ve hedef kitle (`ElementMicroservices`). |
| `ClockSkew` | İmzalayan ve doğrulayan servisin saatleri arasında kabul edilen fark: 30 saniye. |
| `EndedMark` (sabit) | Kapanan oturum için yazılan değer: `ended`. |
| `EndedMarkRedisKey(sessionId)` | İşaretin Redis anahtarı: `session:<oturum kimliği>`. |
| `EndedMarkLifetime(accessTokenLifetime)` | İşaretin ne kadar kalacağı: o oturumun bir erişim token'ı imza ve süre denetiminden geçebildiği sürece, artı bir dakika. |

### `shared-lib/Events/IntegrationEvents.cs`
Sipariş, stok, ödeme, fiyat, desk satışı, stok düzeyi ve hesap silme olaylarının (`OrderSubmittedEvent` … `UserDeletedEvent`) yalnızca veri taşıyan record tanımlarıdır; mantık içermez. `StockLevelItem` olay değil, `StockLevelsChangedEvent` içindeki tek sembolün düzeyidir; `ElementPriceItem` de `ElementPricesChangedEvent` içindeki tek elementin fiyatıdır.

### `shared-lib/Events/ShipmentEvents.cs`
Kargo olaylarının (`ShipmentRequestedEvent`, `ShipmentDispatchedEvent`, `ShipmentFailedEvent`) yalnızca veri taşıyan record tanımlarıdır.

### `shared-lib/Extensions/DatabaseExtensions.cs`
Servis açılırken veritabanını hazırlayan yardımcı. Yeniden başlatmada Docker bütün konteynerleri aynı anda açar ve Postgres henüz hazır olmayabilir. Bu yüzden geçici hatalarda 2 saniye arayla en fazla 30 deneme (yaklaşık 60 sn) yapılır. Sonra hata fırlatılır ve `restart: unless-stopped` devreye girer.

| Fonksiyon | Ne yapar |
|---|---|
| `ApplyDatabaseAsync<TContext>(app, databaseLabel)` | Verilen EF Core bağlamı için bekleyen migration'ları uygular ve sonucu loglar. Geçici hatada uyarı loglar, bekler ve yeniden dener. Kalıcı hatada ya da deneme hakkı bitince hatayı loglar ve servisin açılmasını durdurur. Bir migration adımı 5 dakikaya kadar sürebilir: istekler için konan kısa sınır (`Command Timeout`) büyük bir tabloda dizin kurmayı yarıda keser ve her açılışta baştan başlatırdı. |
| `IsTransientStartupError(ex)` | Hatanın "Postgres henüz ulaşılamaz/hazır değil" (beklemeye değer) türünden olup olmadığını söyler. İç içe hata zincirini dolaşır; sağlayıcının kendi kararını (`DbException.IsTransient`) ve soket/zaman aşımı hatalarını geçici sayar. Postgres açılıyor (57P03) ya da bağlantı reddedildi ise bekler; yanlış parola ya da migration hatasında hemen durur. Kilidi beklerken vazgeçen migration (55P03, `SET LOCAL lock_timeout`) da geçici sayılır ve yeniden denenir. Testi: `Shared/DatabaseExtensionsTests.cs`. |

### `shared-lib/Extensions/LoggingExtensions.cs`
Bütün servislerde aynı biçimde JSON konsol logu üretir.

| Fonksiyon | Ne yapar |
|---|---|
| `AddConsoleLogging(builder, applicationName)` | Önce production sırlarını denetler, sonra Serilog'u uygulama adı ve ortam bilgisiyle sıkıştırılmış JSON yazacak şekilde kurar. `Microsoft`, `System` ve `Yarp` kaynaklarından yalnız uyarı ve üstünü alır: YARP her istekte tam adresi sorgu metniyle yazar, ziyaretçinin ne aradığı loga düşmemelidir. |
| `UseRequestLogging(app)` | Önce `CorrelationIdMiddleware`'i ekler, sonra her HTTP isteği için yöntem, yol, durum kodu ve süreyi içeren tek satırlık log yazar. Hattın en başına kaydedilir. |

### `shared-lib/Extensions/ProductionConfiguration.cs`
Production ortamında servisin geliştirme sırlarıyla açılmasını engeller.

| Fonksiyon | Ne yapar |
|---|---|
| `ValidateProductionConfiguration(builder)` | Ortam Production ise `INTERNAL_API_KEY` ve `JwtSettings:Secret` tanımlıysa zayıf olup olmadıklarına bakar, zayıfsa hata fırlatır. |
| `IsDevelopmentSecret(secretValue)` | Değer 32 karakterden kısaysa, "ChangeMe" ya da örnek env dosyalarının `replace-with` ön ekini içeriyorsa ya da git geçmişinde açıkta olan bilinen geliştirme sırlarından biriyse (`<yerel-varsayılan>`, eski JWT geliştirme sırrı) true döner. |

### `shared-lib/Extensions/RabbitMqExtensions.cs`
`RabbitMQ:*` ayarlarını her MassTransit veri yolu için aynı varsayılanlarla okur.

| Fonksiyon | Ne yapar |
|---|---|
| `ConfigureRabbitMqHost(cfg, configuration)` | MassTransit RabbitMQ veri yolunu ayarlardaki sunucu, port ve kimlik bilgilerine bağlar (varsayılan localhost:5672, guest/guest). Kalp atışı (heartbeat) 10 saniyedir: donan bir broker bağlantıyı açık tutar, onu yalnız gelmeyen kalp atışı ele verir ve 60 saniyelik varsayılanla bu iki dakikaya kadar sürebilirdi. |

### `shared-lib/Extensions/ServiceOpsExtensions.cs`
Her servisin sunduğu standart operasyon uçlarını ekler.

| Fonksiyon | Ne yapar |
|---|---|
| `MapStandardOpsEndpoints(app, serviceName, links)` | `/info`, `/health/live`, `/health/ready` ve `/health` uçlarını ekler; canlılık hiçbir kontrol çalıştırmaz, hazırlık hepsini çalıştırır. |

### `shared-lib/Health/HealthCheckResponseWriter.cs`
Sağlık uçlarının kısa ve her serviste aynı olan JSON gövdesini yazar.

| Fonksiyon | Ne yapar |
|---|---|
| `WriteJsonResponse(context, report)` | `{ status, checks: [{ name, ok, ms }] }` biçiminde genel durumu ve her kontrolün sonucunu yazar. Kontrolün neden başarısız olduğunu (bağlantı metni, hata mesajı) yazmaz; uç herkese açıktır. |

### `shared-lib/Http/PublicBaseUrl.cs`
Yanıtlardaki tam bağlantılar için servisin dışarıdan görünen adresi (catalog, compound, identity).

| Fonksiyon | Ne yapar |
|---|---|
| `Resolve(request, configuration)` | Önce `PUBLIC_API_BASE` değerini, yoksa `X-Forwarded-Proto/Host` başlıklarını, o da yoksa isteğin kendi adresini kullanır. Bu başlıkları gateway yazar, istemci değiştiremez; gateway'in şeması hep `http` olduğu için HTTPS yayında `PUBLIC_API_BASE` şarttır. |

### `shared-lib/Http/ProblemResponse.cs`
Hiçbir denetleyicinin üretmediği hataların (ara katman, hız sınırı, hata yakalayıcı) tek yazıcısı: RFC 9457 problem gövdesi.

| Fonksiyon | Ne yapar |
|---|---|
| `ContentType` (sabit) | `application/problem+json`. |
| `WriteAsync(context, status, title, detail, cancellationToken)` | Durum kodunu ve `{ type, title, status, detail, instance }` gövdesini yazar; `instance` isteğin yoludur, sorgu metni girmez. Hatayı hiçbir önbellek saklamasın diye `Cache-Control: no-store` koyar; yanıtta zaten `no-store` içeren daha sıkı bir değer varsa ona dokunmaz. |

### `shared-lib/Database/DatabaseOutage.cs`
Bir hatanın sebebi veritabanının ulaşılamaz olması mı? Hem kuyruktaki mesajın (aşağıdaki dosya) hem HTTP isteğinin (`ExceptionHandlingMiddleware`) kaderine bu karar verir.

| Fonksiyon | Ne yapar |
|---|---|
| `Caused(failure)` | Hata zincirinde Npgsql'in geçici saydığı bir hata varsa `true` döner: bağlantı reddi, kopma, zaman aşımı, dolu havuz, kapanan ya da açılan sunucu. Durdurulan bir konteynerin adı da çözülemez; Npgsql o hatayı veritabanından söz etmeden, olduğu gibi iletir. Böyle bir hatada bakılan şey, hatanın Npgsql'in içinden gelip gelmediğidir; başka bir servise ulaşılamaması bu sayılmaz. Kısıt ihlali ve eksik tablo geçici değildir. |

### `shared-lib/Messaging/DatabaseOutageRequeue.cs`
Denemeleri biten mesaja ne olacağı: sebep veritabanıysa kuyruğa döner, değilse `_error` kuyruğuna park edilir. Catalog ve shipment kullanır.

| Fonksiyon | Ne yapar |
|---|---|
| `KeepMessagesDuringDatabaseOutage(endpoint)` | Bir alıcı uca bu kuralı ekler. Ucun tüketicileri aynı mesajı iki kez görmeye dayanmalıdır. |

### `shared-lib/Text/SearchText.cs`
v1 aramalarının metinleri karşılaştırdığı biçim (catalog ve compound). İki serviste ayrı kopyaları vardı ve ikisi de aynı bozuk metinde hata veriyordu. catalog-service'in `Core` projesi hiçbir kitaplığa başvurmaz, bu yüzden dosyayı kendi içine derler; `COMPILED_INTO_DOMAIN` simgesi sınıfı orada `internal` yapar. science-service shared-lib'i kullanmadığı için kendi kopyasını taşır.

| Fonksiyon | Ne yapar |
|---|---|
| `Fold(text)` | Küçük harfe çevirir, `İ` ve `ı` yerine `i` koyar, aksanları atar: `gumus` metni `Gümüş`'ü bulur. Karşılaştırmanın iki tarafı da bundan geçer. Sunucunun diline bağlı değildir ve hiç hata vermez; geçersiz Unicode içeren metni olduğu gibi bırakır. Testi: `Shared/SearchTextTests.cs`. |

### `shared-lib/Middleware/CorrelationIdMiddleware.cs`
Her isteğe tek bir `X-Request-Id` verir. Bu kimlik servislerin loglarını birleştiren anahtardır (ADR 0001).

| Fonksiyon | Ne yapar |
|---|---|
| `HeaderName` (sabit) | `X-Request-Id`. |
| `InvokeAsync(context)` | Kimliği istek başlığına (gateway onu arka servise iletir), yanıt başlığına ve log kapsamına yazar; isteğin bütün log satırları `RequestId` alanında onu taşır. |
| `ResolveRequestId(request)` | İstemcinin `X-Request-Id` (yoksa `X-Correlation-Id`) değerini kırpıp en çok 128 karakterle kullanır. Boşsa ya da yazdırılabilir ASCII dışında karakter içeriyorsa yeni bir kimlik üretir; Kestrel öyle bir değeri yanıt başlığına koymaz ve sağlam yanıt 500'e dönerdi. |

### `shared-lib/Middleware/ExceptionHandlingMiddleware.cs`
Yakalanmamış her hatayı loglayan ve HTML yerine JSON problem yanıtı döndüren son ara katman.

| Fonksiyon | Ne yapar |
|---|---|
| `InvokeAsync(context)` | İsteği çalıştırır. İstemci bağlantıyı kendisi kopardıysa log yazmaz, yanıtı 499 olarak işaretler. İstek okunamıyorsa (yarım kalmış, bozuk ya da sınırdan büyük gövde) sunucunun kendi kodunu (400, 413 …) döner ve sunucu hatası saymaz. Başka her hatayı loglar. Sebep ulaşılamayan veritabanı ya da zamanında gelmeyen veriyse 503 ve `Retry-After: 5`, değilse 500 yazar. Yanıt başlamadıysa hatadan önce eklenmiş başlıkları temizler, böylece hata yanıtı önbelleğe alınmaz. Hata ayrıntısı yalnız Development'ta görünür. |
| `UseGlobalExceptionHandling(app)` | Bu ara katmanı istek hattına ekler. |

Proje dosyası: `Element.Shared.csproj` (paket bağımlılıkları). `README.md` kütüphanenin kısa tanıtımıdır.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `RabbitMQ:Host` | `localhost` | RabbitMQ sunucusunun adı. |
| `RabbitMQ:Port` | `5672` | RabbitMQ portu; geçersiz bir sayı verilirse MassTransit için 5672 kullanılır. |
| `RabbitMQ:Username` | `guest` | RabbitMQ kullanıcı adı. |
| `RabbitMQ:Password` | `<yerel-varsayılan>`| RabbitMQ şifresi. |
| `INTERNAL_API_KEY` | yok | Servisler arası iç anahtar; Production'da tanımlıysa en az 32 karakter olmalı, "ChangeMe" içermemeli ve geliştirme anahtarı olmamalıdır. |
| `JwtSettings:Secret` | yok | JWT imza sırrı (identity imzalar, gateway web oturumunun token'ını doğrular); Production'da `INTERNAL_API_KEY` ile aynı kurallarla denetlenir. |
| `ASPNETCORE_ENVIRONMENT` | `Production` | Production'da sır denetimi açılır; Development'ta hata yanıtlarında hata mesajı gösterilir. |

## Tasarım ilkeleri

**1. Sınırlı bağlam.** shared-lib bir bağlam değildir; bağlamların **arasında** duran koddur. Bu yüzden asıl soru "içinde ne olmalı?" değil "ne girmemeli?" sorusudur. Kural şudur: buraya ancak iki servisin aynı değere uymak zorunda olduğu bir sözleşme ya da her serviste aynı olması gereken, işten habersiz bir davranış girer.

| Terim | Anlamı | Koddaki tip |
|---|---|---|
| Olay | Bir serviste olmuş ve başkalarını ilgilendiren iş gerçeği ya da bir sonraki adımın isteği | `Events/` altındaki 18 record |
| Olay kalemi | Olayın içindeki tek sembolün değeri; kendi başına yayınlanmaz | `ElementPriceItem`, `StockLevelItem` |
| Anahtar kaydı | Onaylanmış ya da iptal edilmiş API anahtarının Redis'teki hâli | `ApiKeyCacheEntry` |
| Oturum işareti | Süresinden önce kapanan web oturumunun Redis'teki hâli | `WebSession` |
| Problem | Denetleyici dışında oluşan hatanın gövdesi | `ProblemResponse` |
| İstek kimliği | Bir isteğin bütün servislerdeki log satırlarını birleştiren değer | `CorrelationIdMiddleware` |

Bağlam haritasında üç ilişki türü vardır:

```text
Events/               yayımlanmış dil (published language)
                      identity, catalog, shipment, notification   derlenmiş tip
                      order (Node), wallet, inventory (Java)      aynı adlar, kendi kodlarında

ApiKeys/, Sessions/   paylaşılan çekirdek (shared kernel)
                      identity yazar  -->  Redis, çerez  -->  gateway okur

Extensions/, Middleware/, Http/, Health/, Text/
                      servis iskeleti: işten habersiz, altı .NET servisi kullanır
```

Paylaşılan çekirdek bilerek küçüktür: iki sınıf, iki servis. Onu değiştirmek gateway ile identity'nin birlikte yayınlanmasını gerektirir. Yayımlanmış dil ise birden çok sürümün aynı anda çalışmasına dayanmalıdır: kuyrukta eski gövdeli mesaj bulunabilir.

**2. DDD.** Kütüphanede **aggregate, depo (repository) ya da kullanım durumu yoktur** ve eklenmemelidir. Aggregate bir bağlamın kuralını korur; ortak kütüphaneye konan bir aggregate bütün servislerin kuralı olur ve hiçbirinin değildir. Eskiden burada duran bilimsel katalog motoru bu nedenle science-service'e taşındı. Olaylar burada tanımlanır ama hiçbiri burada doğmaz; hangi aggregate'in hangi olayı ürettiği servislerin kendi sayfalarında yazar. Burada korunan kurallar sözleşme kurallarıdır:

| Kural | Nerede korunur | Hangi test bekçilik eder |
|---|---|---|
| Bir olayın adı ve alanları değişmez; yeni alan sona ve boş olabilir biçimde eklenir | `Events/*.cs` | `EveryEvent_KeepsItsNameAndFields` |
| Olay, diğer dillerin yazdığı URN ile gider | Ad alanı `Element.Shared.Events` | `AnEvent_TravelsUnderTheUrnTheOtherLanguagesWrite` |
| Java ve Node yalnız var olan olayları ve alanları adlandırır | Kendi kaynak kodları | `AnotherLanguage_...`, `Java_...`, `Node_...` testleri |
| Yarım ya da bozuk kayıt sahip sayılmaz | `ApiKeyCacheEntry.TryReadActive` | `ApiKeyCacheEntryTests` |
| Kapandı işareti, oturumun son token'ından uzun yaşar | `WebSession.EndedMarkLifetime` | `WebSessionTests` |
| Hata yanıtı önbelleğe girmez | `ProblemResponse.WriteAsync` | `NoCacheKeepsAnError_AndAStricterRuleStays` |
| Servis production'da bilinen bir sırla açılmaz | `ProductionConfiguration` | `ProductionConfigurationTests` |

**3. SOLID ve OOP.**

- **S:** her dosyanın değişmesi için bir neden vardır. Hata gövdesi önceden dört yerde (hata yakalayıcı, kapının üç ara katmanı) ayrı ayrı yazılıyordu ve hata yakalayıcının 500'ü önbelleği yasaklamıyordu; şimdi yalnız `ProblemResponse` yazar.
- **O:** yeni bir servis iskelete satır eklemeden katılır: sağlık kontrolünü kendisi kaydeder, `MapStandardOpsEndpoints` onu kendiliğinden gösterir.
- **L:** kalıtım yoktur; olaylar düz record'dur, yardımcılar uzantı metodudur.
- **I:** bir servis yalnız çağırdığını alır. notification veritabanı açılışını, compound RabbitMQ ayarını çağırmaz. Paket düzeyinde bu geçerli değildir (6. madde).
- **D:** burada **port yoktur**. Kütüphane bağdaştırıcı tarafındadır: ASP.NET, Serilog, EF Core ve MassTransit'i tanır. Bu yüzden kural taşıyan katmanlar ona dayanmaz; catalog ve identity'nin `Core` projeleri shared-lib'e başvurmaz, yalnız `Infrastructure` ve `API` projeleri başvurur; catalog'un `Core`'u tek bir dosyayı, `SearchText.cs`'i, kendi içine derler. Yalnız saf sabit ve hesap içeren `ApiKeys/`, `Sessions/` ve `Text/` hiçbir çerçeve kullanmaz.
- **OOP:** olaylar değişmez record'dur ve davranış taşımaz. Bu bir eksik değildir: olay bir gerçeğin kaydıdır, kuralı onu yayınlayan taraf uygular.

**4. ACID.** Kütüphane kendi başına hiçbir işlem (transaction) açmaz, bu yüzden kendi işlem tablosu yoktur. Servislerin işlemlerine üç yerden dokunur:

| İşlem | Sınır | Eşzamanlılık | Tekrarlanırsa | Süreç ortasında ölürse |
|---|---|---|---|---|
| `ApplyDatabaseAsync` | EF Core 9 bekleyen bütün migration'ları tek işlemde uygular | EF Core 9'un migration kilidi: aynı anda açılan ikinci kopya bekler | Uygulanmış migration atlanır | Hiçbiri uygulanmamış olur, sonraki açılış yeniden dener |
| Olay yayınlamak | Servisin kendi işlemi ve outbox'ı | Servisin sayfasında yazılı | Olay iki kez gelebilir; dinleyen taraf inbox ya da sürüm ile eler | Outbox'taki satır kalır, yeniden gönderilir |
| Redis işaretleri | Tek komut; identity kendi commit'inden sonra yazar | Kapı yalnız boş yere yazar | Zararsız | İşaret yazılamadıysa anahtar en çok `ActiveFor` (30 sn) yaşar |

Uyumluluğu bozmadan olay değiştirmenin sırası da bir güvencedir, çünkü yayın anında kuyrukta eski mesajlar vardır:

1. Yeni alan boş olabilir biçimde sona eklenir; dinleyenler yokluğuna dayanıklı hâle getirilir ve yayınlanır.
2. Yayınlayan taraf alanı doldurmaya başlar.
3. Eski alan bırakılacaksa önce bütün dinleyenler onu okumayı bırakır. Tip adı hiç değişmez; gerekirse yeni adla ikinci bir olay açılır ve kuyruk boşalana kadar ikisi birlikte yayınlanır.

Yayın iki adımın arasında yarım kalırsa hiçbir şey kaybolmaz: alan boştur ve dinleyenler bunu zaten kabul eder.

**5. TDD.**

| Katman | Dosyalar | Ne kadar |
|---|---|---|
| Saf değerler | `ApiKeyCacheEntryTests`, `WebSessionTests`, `SearchTextTests` | milisaniyeler |
| Sözleşme | `EventContractTests` (record'lar, URN, JSON ve öbür dillerin kaynak kodu) | milisaniyeler |
| HTTP davranışı | `ProblemResponseTests`, `ExceptionHandlingMiddlewareTests`, `CorrelationIdMiddlewareTests`, `HealthCheckResponseWriterTests` | milisaniyeler; ikisi bellekte küçük bir uygulama açar |
| Başlangıç | `ProductionConfigurationTests`, `LoggingExtensionsTests`, `DatabaseExtensionsTests`, `RabbitMqExtensionsTests` | milisaniyeler |

Hepsi `deploy/tests/Element.Services.UnitTests/Shared/` altındadır (79 test). Gerçek bir kırmızı-yeşil örneği: ADR 0001 logların `X-Request-Id` ile birleştirileceğini söylüyordu, ama başlık yalnız kapıdaki koddaydı ve .NET servislerinin log satırlarında ASP.NET'in kendi kimliği duruyordu. Önce bir servisin kurduğu hattın kendisi test edildi:

```csharp
[Fact]
public async Task UseRequestLogging_GivesTheRequestAnId_InEveryService()
```

Test kırmızıydı (yanıtta başlık yoktu). Ara katman kapıdan buraya taşındı, `UseRequestLogging` onu eklemeye başladı ve altı servis tek satır değişmeden kimliği loglar oldu. Yeni bir **olay** eklerken ilk kırmızı `EveryEvent_KeepsItsNameAndFields` testindedir: record yazılır, test listedeki satırı ister, sonra yayınlayan ve dinleyen servisin kendi testleri gelir.

**6. Bilinen sınırlar ve bilinçli tercihler.**

- Kütüphane tek pakettir ve her servis onun bütün bağımlılıklarını taşır. Kapı MassTransit, EF Core, Npgsql ve RabbitMQ.Client'ı hiç yüklemez ama imajında durur: uygulama klasörünün 15 MB'ının yaklaşık 12'si (imajın tamamı 372 MB). Bölmek altı `Dockerfile`'ı ve proje dosyalarını değiştirir, kazancı disktedir; bu yüzden bugün yapılmadı. Bölünecekse doğru sınır yukarıdaki üç türdür: olaylar, paylaşılan çekirdek, iskelet.
- NuGet paketi ve sürüm numarası yoktur; `ProjectReference` ile her servis aynı commit'teki kodu derler. Tek depoda bu, sürüm takibinden basittir.
- Java ve Node olay adlarını elle tekrarlar. Kod üretimi yerine `EventContractTests` onların kaynak kodunu okur. Metin eşleştirdiği için kod çok farklı yazılırsa testin de güncellenmesi gerekir; sessizce geçmesin diye hiçbir şey bulamadığında da kırılır.
- .NET'in `decimal` alanları metin yazması MassTransit'in tercihidir. Java okuyucularını değiştirmeden .NET'ten Java'ya `decimal` taşıyan bir olay eklenemez.
- `AddConsoleLogging` production sırlarını da denetler. Adı bunu söylemez; ayrılmadı, çünkü altı servisin hepsi onu zaten çağırıyor ve ayrı bir çağrı unutulabilir.
- `RabbitMQ:Port` sayı değilse 5672 kullanılır, hata verilmez. Yanlış port sağlık kontrolünde görünür.
- `/metrics` ve sağlık arayüzü yoktur (ADR 0001).

## Testler

- `deploy/tests/Element.Services.UnitTests/Shared/EventContractTests.cs`: 18 olayın ve iki kalemin adını ve alanlarını, URN'yi, JSON biçimini; Java ve Node kaynak kodunun yalnız var olan olay ve alanları adlandırdığını, zorunlu alanları yazdığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/ApiKeyCacheEntryTests.cs`: yazılan kaydın sahibi ve kotasıyla geri okunduğunu; iptal işaretinin, boş, eksik, fazla alanlı, tiresiz kimlikli, büyük harfli ya da eksi kotalı değerlerin kayıt sayılmadığını ve kullanıcı kimliği bırakmadığını; iptal işaretinin kayıttan ve gateway'in 5 saniyelik identity beklemesinden uzun yaşadığını; Redis anahtarının `apikey:` ön ekiyle özet olduğunu denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/WebSessionTests.cs`: çerez adlarını ve yollarını (yenileme çerezinin yalnız oturum uçlarına gittiğini), işaret anahtarının oturum kimliğiyle kurulduğunu ve işaretin oturumun her erişim token'ından uzun yaşadığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/ProblemResponseTests.cs`: gövdenin tamamını, alan sırasını ve önbellek başlığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/CorrelationIdMiddlewareTests.cs`: kimliğin üretilmesini, korunmasını, 128 karakterde kesilmesini, ASCII dışı değerin değişmesini ve servisin kendi yazdığı log satırlarında da göründüğünü denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/ExceptionHandlingMiddlewareTests.cs`: 500, 503, 499, 400 ve 413 yanıtlarını, ayrıntının yalnız Development'ta görünmesini ve hangisinin loglandığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/HealthCheckResponseWriterTests.cs`: sağlık gövdesinin biçimini ve hata nedenini sızdırmadığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/LoggingExtensionsTests.cs`: çerçevenin ve YARP'ın bilgi satırlarının loga düşmediğini denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/ProductionConfigurationTests.cs`: zayıf, örnek ve bilinen sırların production'da reddedildiğini, hata mesajının değeri yazmadığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/DatabaseExtensionsTests.cs`: hangi hatanın beklemeye değer olduğunu denetler; tablo kilidini alamayan migration da bunlardandır. Uzun süren migration'ın isteklerin sınırına takılmadığını `IdentityDatabaseIntegrationTests` gerçek PostgreSQL ile dener.
- `deploy/tests/Element.Services.UnitTests/Shared/RabbitMqExtensionsTests.cs`: susan bir broker'ın saniyeler içinde fark edilmesini sağlayan kalp atışını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/DatabaseOutageTests.cs`: bağlantı reddi, kopma, zaman aşımı, dolu havuz, kapanan sunucu ve adı çözülemeyen veritabanının kesinti sayıldığını (EF Core'un sarmaladığı halleriyle de), kısıt ihlali, eksik tablo, geçersiz istek ve ulaşılamayan başka bir servisin sayılmadığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/SearchTextTests.cs`: Türkçe harflerin ve aksanların sadeleşmesini, sunucu kültürünün sonucu değiştirmediğini ve geçersiz Unicode'un hata vermediğini denetler.
- MassTransit zarfı (`messageId`, `messageType[0]`) ve RabbitMQ ayarı, servislerin gerçek RabbitMQ kullanan entegrasyon testlerinde (`CatalogOutboxIntegrationTests`, `ShipmentOutboxIntegrationTests`) doğrulanır.

Çalıştırmak için:

```powershell
dotnet build shared-lib/Element.Shared.csproj
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Shared"
```
