# Ortak kütüphane (shared-lib)

> Bütün .NET servislerinin paylaştığı kod: mesaj sözleşmeleri, loglama, sağlık uçları, hata yakalama, RabbitMQ ayarı ve bilimsel katalog motoru.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10 sınıf kütüphanesi (`Element.Shared`), MassTransit 8.3, EF Core 9, Serilog, RabbitMQ.Client |
| Port | Yok (kendi başına çalışan bir süreç değildir) |
| Klasör | `shared-lib/` |
| Veri | yok |
| Mesajlaşma | Kendisi yayınlamaz ve dinlemez; servislerin kullandığı 16 olay sözleşmesini tanımlar |

## Ne işe yarar?

shared-lib bir kütüphanedir, kendi başına çalışmaz. gateway, identity, catalog, compound, shipment ve notification servisleri onu `ProjectReference` ile projelerine ekler. Böylece her servis aynı biçimde log yazar, aynı sağlık uçlarını sunar, hataları aynı JSON biçiminde döndürür ve RabbitMQ'ya aynı ayarlarla bağlanır.

En önemli parça `Events/` klasörüdür. Sipariş akışındaki (saga) bütün mesajların tip adı ve alanları burada tanımlıdır. MassTransit mesaj adresini (URN) tip adından ve `Element.Shared.Events` ad alanından üretir. order-service (Node) ve wallet/inventory (Java) bu DLL'i yüklemez, aynı adları kendi kodlarında tekrarlar. Bu yüzden buradaki bir tipin ya da alanın adını değiştirirseniz üç dilde birden değiştirmeniz gerekir; yoksa mesajlar sessizce kaybolur.

`Science/ScientificCatalog.cs` bilimsel v2 API'nin motorudur. catalog servisi elementler için, compound servisi bileşikler için, bağımsız bilim atlası (science-service) ise ikisi için de onu kullanır. Bilim atlası bu dosyayı doğrudan derler, bu yüzden dosya shared-lib içindeki başka hiçbir koda bağımlı olmamalıdır.

Kütüphanede iş kuralı yoktur; fiyat, stok ve ödeme mantığı servislerde kalır. Veritabanı şeması ve `/metrics` ya da `/health-ui` uçları da burada yer almaz.

## Uç noktalar

shared-lib kendi başına uç açmaz. Aşağıdaki uçlar, `MapStandardOpsEndpoints` çağıran her .NET servisinde (gateway, identity, catalog, compound, shipment, notification) aynı şekilde bulunur.

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/info` | Herkese açık | Servisin adını, sürümünü, ortamını ve servisin verdiği bağlantıları döndürür. |
| GET | `/health/live` | Herkese açık | Hiçbir bağımlılığı denetlemeden sürecin cevap verdiğini gösterir. |
| GET | `/health/ready` | Herkese açık | Servisin kaydettiği bütün sağlık kontrollerini (PostgreSQL, gateway'de Redis) çalıştırır; RabbitMQ için ayrı bir kontrol yoktur. |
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
| `ApplyDatabaseAsync<TContext>(app, databaseLabel)` | Verilen EF Core bağlamı için bekleyen migration'ları uygular ve sonucu loglar. Geçici hatada uyarı loglar, bekler ve yeniden dener. Kalıcı hatada ya da deneme hakkı bitince hatayı loglar ve servisin açılmasını durdurur. |
| `IsTransientStartupError(ex)` | Hatanın "Postgres henüz ulaşılamaz/hazır değil" (beklemeye değer) türünden olup olmadığını söyler. İç içe hata zincirini dolaşır; sağlayıcının kendi kararını (`DbException.IsTransient`) ve soket/zaman aşımı hatalarını geçici sayar. Postgres açılıyor (57P03) ya da bağlantı reddedildi ise bekler; yanlış parola ya da migration hatasında hemen durur. Testi: `Shared/DatabaseExtensionsTests.cs`. |

### `shared-lib/Extensions/LoggingExtensions.cs`
Bütün servislerde aynı biçimde JSON konsol logu üretir.

| Fonksiyon | Ne yapar |
|---|---|
| `AddConsoleLogging(builder, applicationName)` | Önce production sırlarını denetler, sonra Serilog'u uygulama adı ve ortam bilgisiyle sıkıştırılmış JSON yazacak şekilde kurar. |
| `UseRequestLogging(app)` | Her HTTP isteği için yöntem, yol, durum kodu ve süreyi içeren tek satırlık log yazar. |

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
| `ConfigureRabbitMqHost(cfg, configuration)` | MassTransit RabbitMQ veri yolunu ayarlardaki sunucu, port ve kimlik bilgilerine bağlar (varsayılan localhost:5672, guest/guest). |

### `shared-lib/Extensions/ServiceOpsExtensions.cs`
Her servisin sunduğu standart operasyon uçlarını ekler.

| Fonksiyon | Ne yapar |
|---|---|
| `MapStandardOpsEndpoints(app, serviceName, links)` | `/info`, `/health/live`, `/health/ready` ve `/health` uçlarını ekler; canlılık hiçbir kontrol çalıştırmaz, hazırlık hepsini çalıştırır. |

### `shared-lib/Health/HealthCheckResponseWriter.cs`
Sağlık uçlarının kısa ve her serviste aynı olan JSON gövdesini yazar.

| Fonksiyon | Ne yapar |
|---|---|
| `WriteJsonResponse(context, report)` | `{ status, checks: [{ name, ok, ms }] }` biçiminde genel durumu ve her kontrolün sonucunu yazar. |

### `shared-lib/Middleware/ExceptionHandlingMiddleware.cs`
Yakalanmamış her hatayı loglayan ve HTML yerine JSON 500 yanıtı döndüren son ara katman.

| Fonksiyon | Ne yapar |
|---|---|
| `ExceptionHandlingMiddleware(next, logger, environment)` | Sonraki ara katmanı, logger'ı ve ortam bilgisini saklar. |
| `InvokeAsync(context)` | İsteği çalıştırır ve hata olursa loglar. İstemci bağlantıyı kendisi kopardıysa (iptal) hata saymaz: log yazmaz, yanıtı 499 olarak işaretler. Yanıt henüz başlamadıysa hatadan önce eklenmiş başlıkları (ör. `Cache-Control`) temizler ve JSON problem gövdesi yazar, böylece hata yanıtı önbelleğe alınmaz. Hata ayrıntısı yalnız Development'ta görünür. |
| `UseGlobalExceptionHandling(app)` | Bu ara katmanı istek hattına ekler. |

### `shared-lib/Science/ScientificCatalog.cs`
Bilimsel element ve bileşik kayıtlarını salt okunur olarak sunan motor: arama, filtre, sayfalama, alan seçimi (projeksiyon) ve ETag önbelleği.

| Fonksiyon | Ne yapar |
|---|---|
| `ScientificCatalog(filename, elements)` | `Data/<dosya>` JSON'unu belleğe yükler, boşsa hata fırlatır, her kaydın aranabilir metnini bir kez hesaplayıp saklar ve element mi bileşik mi kurallarının kullanılacağını belirler. |
| `Read(request, response, identifier)` | Kimlik verildiyse tek kaydı, verilmediyse filtrelenmiş ve sayfalanmış listeyi döndürür; hatalı sorguda 400, bulunamayan kayıtta 404 verir. |
| `Project(record, paths)` | Kayıttan yalnızca istenen nokta yollarını (ör. `atomic_properties.atomic_mass`) iç içe yapıyı koruyarak yeni bir nesneye kopyalar. |
| `ResolveView(requestedView, identifier)` | `view` boşsa tek kayıtta `full`, listede `summary` seçer; başka bir değer gelirse hata verir. |
| `EnsurePathsExist(paths)` | `include` ve `fields` içindeki her yolun gerçekten var olduğunu ilk kayda bakarak doğrular. |
| `ChooseProjectionPaths(view, include, fields)` | `fields` varsa onu, `full` görünümde bütün bölümleri, `summary` görünümde özet listesi ile `include` alanlarını seçer. |
| `BuildPagedList(request, paths)` | Kayıtları filtreler, istenen sayfayı keser ve `info` (sayı, sayfa, önceki/sonraki bağlantı) ile `results` nesnesini kurar. |
| `PageLink(targetPage)` | `BuildPagedList` içindeki yerel yardımcı; sayfa aralık dışındaysa null, değilse o sayfanın bağlantısını döndürür. |
| `FilterRecords(query)` | `q` serbest metin aramasını (önceden hesaplanmış arama metinleri üzerinde) ve elementlere özel `category`, `block`, `group`, `period` filtrelerini uygular. |
| `BuildPageLink(request, targetPage, pageSize)` | Mevcut sorgu parametrelerini koruyup yalnızca `page` ve `pageSize` değerini (büyük/küçük harf duyarsız, `Page=` gibi yazımlar dahil) değiştirerek sayfa bağlantısı üretir. |
| `CachedJson(request, response, json)` | Gövdenin özetinden zayıf bir ETag üretir, `Cache-Control` ekler ve istemci aynı sürüme sahipse 304 döndürür. |
| `MatchesIdentifier(record, identifier)` | Elementte id, sembol veya atom numarasını; bileşikte id, slug veya PubChem CID'yi büyük/küçük harf duyarsız eşleştirir. |
| `EqualsIgnoreCase(node, value)` | Bir JSON değerinin metin halini verilen değerle büyük/küçük harf duyarsız karşılaştırır. |
| `Fold(value)` | Metni küçük harfe çevirip aksanları ve Türkçe "ı"/"İ" farkını kaldırır; "bakır", "bakir" ve "BAKIR" aynı sayılır, "iyot" da "İyot"u bulur. |
| `SearchText(record)` | Kimlik, sembol, atom numarası, ad değerleri, gösterim ve molekül formülleri ile CID üzerinden arama metnini bir kez oluşturur. Dil anahtarlarını ve boş değerleri dizine katmaz. |
| `ParsePositiveInt(value, fallback, max, name)` | Boş değerde varsayılanı döndürür; aksi halde 1 ile üst sınır arasında bir tam sayı bekler. |
| `ParsePaths(value)` | Virgülle ayrılmış yol listesini okur; en fazla 2048 karakter, 32 yol ve 6 seviye derinliğe izin verir. |
| `PathExists(record, path)` | Nokta yolunun her parçasının bir nesne alanı olarak var olup olmadığını söyler (dizilerin içine girilmez). |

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

## Testler

- `deploy/tests/Element.Services.UnitTests/Element/ScientificCatalogTests.cs`: kimlik eşleştirme (Fe, FE, 26, fe-26), projeksiyonun null değerleri koruduğunu, hatalı sorguların 400 aldığını, sayfa bağlantılarının filtreleri koruduğunu, `include` ile özetin genişlediğini, ETag ile 304 döndüğünü ve `Cache-Control: public, max-age=3600` yazıldığını, `Page`/`PageSize` gibi farklı harf büyüklüklü anahtarlarla bile `next` bağlantısının geçerli kaldığını, Türkçe/ASCII aramanın çalıştığını ve filtrelerle birleştiğini, aspirin kaydının doğru olduğunu denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/ApiKeyCacheEntryTests.cs`: yazılan kaydın sahibi ve kotasıyla geri okunduğunu; iptal işaretinin, boş, eksik, fazla alanlı, tiresiz kimlikli, büyük harfli ya da eksi kotalı değerlerin kayıt sayılmadığını ve kullanıcı kimliği bırakmadığını; iptal işaretinin kayıttan ve gateway'in 5 saniyelik identity beklemesinden uzun yaşadığını; Redis anahtarının `apikey:` ön ekiyle özet olduğunu denetler.
- `deploy/tests/Element.Services.UnitTests/Shared/WebSessionTests.cs`: çerez adlarını ve yollarını (yenileme çerezinin yalnız oturum uçlarına gittiğini), işaret anahtarının oturum kimliğiyle kurulduğunu ve işaretin oturumun her erişim token'ından uzun yaşadığını denetler.
- `deploy/tests/Element.Services.UnitTests/Shipment/ShipmentRequestedConsumerTests.cs`: shared-lib olay tiplerini kullanan tüketiciyi denetler; catalog ve shipment olaylarının MassTransit zarfı (`messageId`, `messageType[0]`) `CatalogOutboxIntegrationTests` ve `ShipmentOutboxIntegrationTests` içinde gerçek RabbitMQ üzerinden doğrulanır.
- Diğer parçalar (loglama, sağlık uçları, hata yakalama, veritabanı hazırlığı, RabbitMQ ayarı) servislerin entegrasyon testlerinde dolaylı olarak çalışır.

Çalıştırmak için:

```powershell
dotnet build shared-lib/Element.Shared.csproj
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "Category!=Integration"
```
