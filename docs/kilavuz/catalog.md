# Katalog servisi (catalog-service)

> 118 elementin mağaza kaydını, sanal KREDI piyasa fiyatını, fiyat geçmişini, kategorilerini ve istatistiklerini sunan servis (API v1).

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10 (ASP.NET Core Web API), EF Core 9 + Npgsql, MassTransit 8 (RabbitMQ), Serilog, Swashbuckle |
| Port | Docker: `5002` → konteyner `8080` · yerel `dotnet run`: `5033` (http), `7199` (https) |
| Klasör | `catalog-service/` |
| Veri | PostgreSQL `element_market_db` (elementler, fiyat geçmişi, kategoriler, işlem işaretleri, MassTransit `InboxState` / `OutboxMessage` / `OutboxState` tabloları) + `Data/element-properties.json` dosyası |
| Mesajlaşma | yayınlar: ElementPricesChangedEvent · dinler: OrderCompletedEvent, ElementSoldEvent, StockLevelsChangedEvent, ElementPricesChangedEvent (kendi olayı, canlı akış için) |

## Ne işe yarar?

Element mağazasının ve sanal piyasanın verisi bu servisten gelir: arama, filtreleme, sıralama, karşılaştırma, periyodik komşular, fiyat geçmişi, ticker (last/bid/ask), piyasa panosu ve canlı fiyat akışı. Hepsi `/api/v1` altındadır. Bilimsel API (v2) bu serviste değildir; `science-service`'tedir (platformda host portu `5009`) ve gateway onu `/api/v2/**` altında sunar. `/api/v1` keşif yanıtı v2 adreslerini yine listeler.

Bir istek şöyle akar: tarayıcı → gateway (`:5000`) → bu servis. Controller parametreleri doğrular ve tek bir sorguyu çağırır (`CatalogueQueries` ya da `MarketQueries`). Sorgu 118 elementi paylaşılan bellek görüntüsünden alır; süzme, sıralama ve istatistik saf C# sınıfı `ElementAnalytics` ile yapılır. Sonucu `ElementDtoMapper` herkese açık JSON'a çevirir. JSON'daki fiziksel değerler (kütle, yoğunluk, erime noktası...) veritabanındaki eski tohum değerlerinden değil, kaynağı belli olan `element-properties.json` dosyasından gelir. Bağlantılar (`links`) `PUBLIC_API_BASE` ya da `X-Forwarded-*` başlıklarına göre üretilir.

Fiyatların hepsi simülasyondur. `PriceSimulator` her 15 saniyede bir tur çalıştırır: her elementin fiyatı en çok ±%0,4 oynar ve tohum fiyatına doğru küçük bir çekim alır (fiyatlar tohumun kabaca ±%10 çevresinde kalır). Turun bütün yeni fiyatları geçmişe yazılır ve tek bir `ElementPricesChangedEvent` olayıyla duyurulur. Saatte bir, 2 günden eski geçmiş silinir. Bir sipariş tamamlanınca (`OrderCompletedEvent`) fiyat biraz yukarı, masada satış olunca (`ElementSoldEvent`) biraz aşağı itilir; tek işlemin etkisi en çok %3'tür.

Ortak okumalar bellekte paylaşılır (`CatalogueSnapshot`; Redis yok, her kopyanın kendi görüntüsü vardır): element listesi 5 saniye, 24 saat önceki fiyatlar 10 saniye, bir elementin günlük özeti 5 saniye, kategoriler 1 saat. Süre dolduğunda ilk istek tek bir okuma başlatır, aynı anda gelen herkes o okumayı bekler (`SharedValue`). Veritabanı yavaşlarsa ya da susarsa eldeki değer bir süre daha verilir ("Veritabanı cevap vermezse" bölümü). Tek elementin kendisi ve geçmişi bilerek paylaşılmaz: order- ve wallet-service işlem fiyatını ticker'dan okur, bu yüzden `last`, `bid`, `ask` ve stok her istekte veritabanından gelir. HTTP tarafında `[ResponseCache]` yalnız `Cache-Control` başlığı koyar: kategoriler 300 sn, canlı fiyat taşıyan yanıtlar 5 sn, `random` hiç önbelleğe alınmaz, anahtarlı `history` yalnız istemcide (private) 5 sn tutulur.

Açılışta önce `element-properties.json` okunur, sonra migration'lar uygulanır; ikisi de `try` bloğunun içindedir. Dosya eksikse ya da veritabanına hiç bağlanılamazsa servis `Fatal` loglar ve çıkış kodu 1 ile kapanır (yeniden başlatma politikası devreye girer). `Market__SpreadPct` 1 ya da üstündeyse servis hiç açılmaz, çünkü o durumda alış teklifi sıfır ya da eksi olurdu.

Bu servis stok ayırmaz ve düşmez; gram stok `inventory-service`'tedir. Element satırındaki stok sütunları o stoğun kopyasıdır (aşağıdaki "Stok kopyası" bölümü). Bileşik ve ürün listesi `compound-service`'tedir. Servisin kendisinde kimlik doğrulama yoktur; fiyat geçmişi için API anahtarını gateway ister.

### Veritabanı cevap vermezse

Paylaşılan okuma herkesin beklediği tek okumadır; takılırsa herkesi durdurur. Bu yüzden üç sınırı vardır:

1. Okuma 5 saniyede biter. Süre dolunca sorgu iptal edilir (PostgreSQL'de de) ve bağlantı havuza döner. Cevap vermeyen bir sunucuda sürücü iptali geç fark etse bile okuma bırakılır, bir sonraki istek yenisini başlatır.
2. Elinde eski değer olan istek yeni okumayı en çok 1 saniye bekler, sonra eski değeri alır. Okumalar art arda başarısız oluyorsa hiç beklemez; o sırada saniyede bir okuma denenir, böylece veritabanı döndüğünde bu hemen fark edilir.
3. Eski değerin de bir yaşı vardır: fiyat ve stok taşıyan değerler en çok 1 dakika, kategoriler en çok 1 gün. Daha eskisi verilmez; istek okumayı bekler ve `503` ile `Retry-After: 5` alır.

Fiyat için sınır 1 dakikadır, çünkü PostgreSQL'in yeniden başlaması bu sürede biter. Bir dakika dört tur demektir, fiyat bu sürede kabaca %0,5 oynar, bu da spread'den azdır. Veritabanı kapalıyken fiyatı zaten kimse değiştiremez, eski fiyatla işlem de yapılmaz: işlem fiyatı ticker'dan okunur ve o her istekte veritabanına gider. Bir dakikadan sonra kimsenin arkasında duramayacağı bir fiyatı göstermektense hata vermek daha dürüsttür. Kategoriler yalnız yeni sürümle değiştiği için dünkü liste de doğrudur.

Görüntüden gelen uçlar liste, arama, komşular, benzerler, karşılaştırma, rastgele element, kategoriler, istatistik, pano ve hareket edenlerdir. Tek element, fiyat geçmişi ve ticker veritabanına gider; kesintide en geç birkaç saniyede `503` verir.

Kuyruktan gelen siparişler, masa satışları ve stok düzeyleri kesintide kaybolmaz ve park edilmez. 5 saniye arayla 3 deneme de veritabanı yüzünden başarısız olursa mesaj kendi kuyruğuna döner ve veritabanı cevap verene kadar bu tekrarlanır (`shared-lib/Messaging/DatabaseOutageRequeue.cs`; shipment-service de aynı kuralı kullanır). Park edilen bir sipariş fiyatı hiç itmez ve günün hacminde eksik kalırdı. Ölçüm (gerçek PostgreSQL ve RabbitMQ, saniyede yaklaşık 20 mesaj, 41 saniye kapalı veritabanı): önceden 918 mesajın 96'sı park ediliyordu; şimdi hiçbiri edilmiyor ve kuyruklar veritabanı döndükten 12 saniye sonra boş.

### Stok kopyası

Yanıtlardaki `stockWeightGrams` ve `availableStock` (element, ticker, pano, istatistik, "stokta" filtresi) `inventory-service`'teki stoğun kopyasıdır. Önceden bu sütunlar tohum değerinde kalıyordu: sipariş ne kadar stok tüketirse tüketsin katalog aynı sayıyı gösteriyor, bu sayı siparişin gerçekten denetlendiği stokla (varsayılan 100.000 g) uyuşmuyordu. Kopya iki yoldan beslenir:

- Olay: `inventory-service` her stok değişiminden sonra `StockLevelsChangedEvent` yayınlar; `StockLevelsChangedConsumer` düzeyi ilgili satıra yazar. Gecikme normalde bir saniyenin altındadır (inventory outbox'ı 500 ms'de bir bakar).
- Rafın tamamı: `StockShelfSync` açılışta ve sonra 5 dakikada bir `GET {Inventory__BaseUrl}/api/v1/stock` çağırır. Bu okuma olayların kapsayamadığı durumlar içindir: ilk açılış, stoğu hiç değişmemiş semboller ve denemeleri tükenip park edilmiş bir olay. Listede olmayan element inventory'nin varsayılan stoğundadır. `inventory-service` kapalıysa katalog yine açılır, son kopyayı gösterir, kesintiyi bir kez loglar ve 15 saniyede bir yeniden dener.

İki yol da aynı kuraldan geçer (`ChemicalElement.ApplyStockLevel`): inventory her stok satırında her değişimde bir artan bir sürüm tutar, kopya bu sürümü `StockVersion` sütununda saklar ve kendisindekinden eski bir düzeyi yok sayar. Böylece geç, iki kez ya da sırası karışık gelen olay ve bir olaydan önce okunup sonra yazılan raf okuması yeni düzeyi ezemez. Sürümler yalnız inventory veritabanı sıfırdan kurulursa geri gider; o durumda kopya kendiliğinden düzelmez, `UPDATE "ChemicalElements" SET "StockVersion" = 0` çalıştırıp katalogu yeniden başlatmak gerekir.

Fiyat modeli stoğa bakmaz. Alış ve satışın fiyatı ne kadar iteceğini belirleyen derinlik ayrı bir sütundadır (`MarketDepthGrams`) ve bu servise aittir. Migration onu o andaki stoktan kopyaladı; bu yüzden stok sütunları inventory'nin sayılarıyla değişince fiyatların davranışı değişmedi (tohum stokları 500 g ile 1.000.000 g arasındadır; derinlik stoğu izleseydi her elementte 100.000 g'a eşitlenir ve itişlerin büyüklüğü değişirdi). Kopya gösterim içindir: siparişin stok ön kontrolünü ve rezervasyonu yine doğrudan inventory yapar. Kararın gerekçesi ve elenen seçenekler: [ADR 0004](../adr/0004-stock-single-source.md).

### Canlı fiyat akışı

`GET /api/v1/market/stream` fiyat değişimlerini Server-Sent Events (SSE) olarak gönderir; sayfa panoyu birkaç saniyede bir yeniden istemek zorunda kalmaz. Akış yalnız değişimi taşır: başlangıç durumu için önce `GET /api/v1/market/board` okunur. Bağlantı açılınca bir `ready` olayı gelir, sonra her değişimde bir `prices` olayı: yaklaşık 15 saniyede bir bütün elementler (simülatör turu), bir sipariş ya da masa satışından hemen sonra tek element. Gövde `{ changedAt, prices: [{ symbol, last, change24hPct, bid, ask }] }` biçimindedir; alanlar pano satırıyla aynıdır, stok akışta yoktur. 20 saniye hiçbir şey gönderilmezse `ping` olayı gider, böylece aradaki proxy'ler sessiz bağlantıyı kapatmaz (YARP 100 saniyede kapatır).

Akış tek bir kaynaktan beslenir: servisin kendi yayınladığı `ElementPricesChangedEvent`. `PriceStreamConsumer` bu olayı RabbitMQ'dan okur, fiyatı değiştiren koddan değil. Bunun iki nedeni var. Olay outbox'tan ancak fiyat onaylandıktan (commit) sonra çıkar, yani akışta geri alınmış bir fiyat görünmez. Ayrıca her kopya (replica) olayı kendi kuyruğundan alır (`catalog-price-stream-<makine>-<rastgele>`), böylece fiyatı hangi kopya değiştirirse değiştirsin bütün kopyalar aynı değişimi yayınlar. Bu kuyruk kalıcı değildir ve yalnız o sürece aittir (exclusive); süreç kapanınca RabbitMQ kuyruğu siler. RabbitMQ 4.3 ve sonrası kalıcı da exclusive de olmayan kuyruğu reddettiği için MassTransit'in hazır "geçici uç" ayarı kullanılmadı. Bu tüketicide inbox/outbox yoktur, çünkü veritabanına hiçbir şey yazmaz; hata fırlatmaz, kuramadığı kareyi atlar (bir sonraki tur bütün fiyatları yeniden taşır).

Olaylar yapıldıkları sırayla gelmeyebilir: her işlemin outbox'ı kendi olayını kendisi gönderir ve iki işlem üst üste binince eskisi sonra varabilir. `StreamedPrices` her element için gördüğü en yeni `changedAt` değerini tutar ve ondan eski fiyatı akışa koymaz. Karar element başınadır: bir alışın geçtiği tur olayından yalnız o elementin fiyatı düşer, ötekiler gider. Bir bağlantıda her elementin son karesi bu yüzden her zaman en yeni fiyatıdır; tarayıcının ayrıca karşılaştırma yapması gerekmez. Kararın gerekçesi ve elenen seçenekler: [ADR 0005](../adr/0005-price-events-stream-and-webhooks.md).

Bir kare (frame) olay başına bir kez JSON'a çevrilir ve o kopyadaki bütün bağlantılara aynı metin gider (`PriceStreamHub`). 24 saatlik değişimin başlangıç fiyatları 10 saniye önbellekte tutulur: her tur bir kez okunur, ardından gelen itişler aynı değeri kullanır. Kimse bağlı değilken tüketici hiçbir şey okumaz ve hesaplamaz. Yavaş okuyan bağlantı en çok 8 kare biriktirir; fazlasında en eski kare düşer, yani yavaş istemci geçmişi kaybeder, güncel fiyatı değil. Bir kopya en çok `Market__StreamMaxConnections` (500) bağlantı tutar; doluyken yeni istek `503` ve `Retry-After: 30` alır. Akış yeniden bağlanınca eskiyi tekrar göndermez (`Last-Event-ID` desteklenmez): kaçan değişimi en geç bir sonraki tur düzeltir. Gateway ayrıca bir IP'nin aynı anda en çok 20 akış açmasına izin verir.

### Fiyat kuralları ve tutarlılık

Fiyatı yalnız element nesnesi değiştirir: `ChemicalElement.RecordTrade` bir alış ya da satıştan sonra, `ChemicalElement.Drift` simülatör turunda. İkisi de ne olduğunu `PriceChanged` olarak döner; geçmiş satırı ve yayınlanan olay bundan üretilir. Fiyat 0,0001 tabanının altına inmez. Bir sipariş ya da masa satışı fiyatı en çok bir kez iter; bunu `StockReservations` tablosundaki işaret satırı (`TradeMarker`) sağlar.

Fiyatı değiştiren her yol önce element satırını `SELECT … FOR UPDATE` ile kilitler ve fiyatı, geçmiş satırını, işareti ve giden olayı tek veritabanı işleminde yazar. Olay outbox tablosuna yazılır ve ancak işlem onaylanınca RabbitMQ'ya gider. Kuralların tamamı, her iş akışının işlem sınırı ve çökme anında ne olduğu aşağıdaki "Tasarım ilkeleri" bölümündedir.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/api/v1` | Herkese açık | Tüm kaynakların örnek bağlantılarını listeler (keşif uç noktası). |
| GET | `/api/v1/elements` | Herkese açık | Elementleri sayfalı listeler; `category`, `block`, `phase`, `group`, `period`, `minPrice`, `maxPrice`, `inStock`, `sort`, `order`, `page`, `pageSize` (1–100, varsayılan 20) destekler. next/prev bağlantıları gönderilen tüm diğer parametreleri korur. `Cache-Control: max-age=5`. |
| GET | `/api/v1/elements/search?q=` | Herkese açık | İngilizce ad, Türkçe ad, sembol veya atom numarasında arar; `q` yoksa ya da 120 karakteri aşarsa 400. |
| GET | `/api/v1/elements/random` | Herkese açık | Rastgele bir element döner; yanıt önbelleğe alınmaz (`no-store`). |
| GET | `/api/v1/elements/compare?symbols=au,ag` | Herkese açık | 2–6 elementi yan yana koyar ve en ucuz/pahalı/ağır/hafif/yüksek erime/yoğun olanı söyler. |
| GET | `/api/v1/elements/{symbol}` | Herkese açık | Tek elementi sembolle (büyük/küçük harf fark etmez) döner; yoksa 404. |
| GET | `/api/v1/elements/{symbol}/neighbors` | Herkese açık | Periyodik tabloda sağ, sol, üst ve alt komşu hücreleri döner. |
| GET | `/api/v1/elements/{symbol}/related?limit=6` | Herkese açık | Aynı kategoride atom numarasına en yakın elementleri döner (1–20). |
| GET | `/api/v1/elements/{symbol}/history?limit=20` | API anahtarı (gateway `X-API-Key`) | Son fiyat noktalarını en yeniden eskiye döner (1–365); yalnız istemci 5 sn saklayabilir (`private`). |
| GET | `/api/v1/elements/{symbol}/ticker` | Herkese açık | Last, bid, ask, 24 saatlik değişim/yüksek/düşük, hacim, sparkline ve stok gösterir. |
| GET | `/api/v1/categories` | Herkese açık | 15 kategoriyi bağlantılarıyla listeler (`Cache-Control: max-age=300`). |
| GET | `/api/v1/categories/{slug}` | Herkese açık | Tek kategoriyi slug ile döner (ör. `noble-gas`). |
| GET | `/api/v1/categories/{slug}/elements` | Herkese açık | Kategorideki elementleri sayfalı döner; `pageSize` 1–100 (varsayılan 20), canlı fiyat taşıdığı için `max-age=5`. |
| GET | `/api/v1/statistics` | Herkese açık | Tüm katalog için sayım, ortalama/medyan fiyat ve liderleri döner. |
| GET | `/api/v1/statistics/category/{name}` | Herkese açık | Aynı istatistiği kategori adı bu metni içeren elementler için hesaplar; hiç yoksa 404. |
| GET | `/api/v1/market/board` | Herkese açık | Her element için last, bid, ask ve 24 saatlik değişimi tek çağrıda döner (ısı haritası); pano sunucuda 5 sn paylaşılır. |
| GET | `/api/v1/market/movers?limit=12` | Herkese açık | 24 saatte en çok oynayan elementleri mutlak değişime göre sıralar (1–50). |
| GET | `/api/v1/market/stream` | Herkese açık | Canlı fiyat akışı (`text/event-stream`): `ready`, her değişimde `prices` (`changedAt` ve her fiyat için `symbol`, `last`, `change24hPct`, `bid`, `ask`), sessizlikte 20 sn'de bir `ping`. Önbelleğe alınmaz (`no-store`). Kopya doluysa `503` + `Retry-After`; gateway bir IP'den 20'den fazla açık akışa `429` döner. |
| GET | `/info` | Herkese açık | Servis adı, sürüm, ortam ve bağlantılar. |
| GET | `/health`, `/health/ready` | Herkese açık | PostgreSQL dahil hazır olma kontrolü. |
| GET | `/health/live` | Herkese açık | Sadece sürecin ayakta olduğunu söyler. |
| GET | `/swagger` | Herkese açık | Swagger arayüzü ve `swagger/v1/swagger.json`. |

`/api/v2/**` yolları bu serviste yoktur; gateway onları `science-service`'e iletir ([Bilim atlası](science.md)). Sembol ve slug her yazımla kabul edilir (`au`, `AU`, ` Au `) ve sunucunun diline bağlı değildir. Sembol olamayacak metin (rakam, 3 harften uzun ad, boş karakter) veritabanına hiç gitmez: tek element uçları 404 döner, karşılaştırma onu atlar.

## Mesajlar

| Yön | Olay | Ne zaman | Ne yapar |
|---|---|---|---|
| Yayınlar | `ElementPricesChangedEvent` | Fiyat simülatörünün her turunda bir kez (bütün elementler) ve her fiyat itişinden sonra (tek element) | Birlikte değişen fiyatları tek olayda duyurur (`changedAt`, `prices[]` içinde `symbol` ve `price`). Önceden tur başına 118 ayrı olay yazılıyordu (günde yaklaşık 680.000 outbox satırı) ve onları dinleyen yoktu. notification-service bu olaydan `price.updated` webhook'unu üretir. |
| Dinler | `ElementPricesChangedEvent` | Kendi yayınladığı her fiyat olayında (kopyaya özel `catalog-price-stream-…` kuyruğu) | Olayı canlı akışın karesine çevirip o kopyadaki açık bağlantılara gönderir. Veritabanına yazmaz, inbox kullanmaz, hata fırlatmaz. |
| Dinler | `OrderCompletedEvent` | Sipariş saga'sı (order-service) siparişi tamamlayınca | Fiyatı alış yönünde biraz yukarı iter; aynı sipariş ikinci kez gelirse yok sayar. |
| Dinler | `ElementSoldEvent` | Kullanıcı masada (wallet-service) gram sattığında | Fiyatı satış yönünde biraz aşağı iter; mesaj kimliğine göre tek sefer çalışır. |
| Dinler | `StockLevelsChangedEvent` | `inventory-service` bir sembolün stoğunu ya da rezervini değiştirdiğinde | Düzeyi element satırındaki stok kopyasına yazar; kopyadakinden eski sürümlü düzeyi yok sayar. Fiyata dokunmaz, olay yayınlamaz. |

Not: `OrderSubmittedEvent` ve `OrderStockReleaseEvent` bu servisle ilgili değildir; stok ayırma inventory-service'tedir. Stok düzeyi olayını Java servisi yayınlar: gramlar zarfta JSON sayısıdır, semboller büyük harflidir (`AU`); tüketici sembolü büyük/küçük harfe bakmadan eşler. Başarısız mesajlar 5 saniye arayla 3 kez yeniden denenir; her deneme yeni bir işlemdir. Sonra sebep veritabanı kesintisiyse mesaj kuyruğunda kalır, başka bir hataysa `…_error` kuyruğuna park edilir. Hiçbir zaman geçerli olamayacak bir mesaj (örneğin eksi stok) yeniden denenmeden park edilir. Olaylar outbox'tan en geç ~1 saniye içinde gönderilir ve en az bir kez teslim edilir, MassTransit zarfı (`messageId`, `messageType[0]` URN) değişmez. Sayılar zarfta MassTransit'in her zamanki gibi metin olarak yazılır (`"price": "75.4311"`).

## Kod haritası

### `Element.Services.Element.API/Program.cs`
Servisin başlangıç kodu: veritabanı, RabbitMQ, arka plan işleri, Swagger, sağlık kontrolleri ve uç noktalar burada bağlanır.

| Fonksiyon | Ne yapar |
|---|---|
| `Program` (üst düzey kod) | Loglamayı ve `ElementDbContext`'i kaydeder. Bağlantı havuzu 30 ile sınırlıdır (`MaxDatabaseConnections`; bağlantı metnindeki `Maximum Pool Size` onu ezer). Sorguları ve iş akışlarını `AddCatalogue()` ile, `Spread`'i ayarlardan, `PriceStreamHub`'ı `Market:StreamMaxConnections` sınırıyla ekler. `PriceSimulator:Enabled` açıksa simülatörü, `Inventory:BaseUrl` doluysa raf okumasını (`InventoryStockClient`, `CopyStockShelf`, `StockShelfSync`; 10 sn zaman aşımı) kaydeder. MassTransit EF Core outbox'ını Postgres kilitleriyle, `ReadCommitted` yalıtımla ve 1 sn sorgu aralığıyla açar, veri değiştiren üç tüketicinin ucuna inbox/outbox süzgeci ve kesintide mesajı kuyrukta tutan kuralı koyar. Hatada 5 saniye arayla 3 yeniden deneme vardır; `ArgumentException` yeniden denenmez. `PriceStreamConsumer`'a süreç başına ayrı bir kuyruk açar: kalıcı değil, exclusive, aynı anda tek mesaj işler, süzgeci yoktur. `try` içinde özellik dosyasını okur, migration'ları uygular ve uygulamayı çalıştırır; hata olursa çıkış kodunu 1 yapar. |

### `Element.Services.Element.API/MarketOptions.cs`
`Market` yapılandırma bölümünü taşır.

| Fonksiyon | Ne yapar |
|---|---|
| `SpreadPct` | Yapılandırmadaki spread oranı; anlamlı bir değere `Spread.FromSetting` çevirir. |
| `StreamMaxConnections` | Bir kopyanın aynı anda tuttuğu canlı akış bağlantısı sayısı (varsayılan 500); sonraki istek `503` alır. |

### `Element.Services.Element.API/Controllers/ApiInfoController.cs`
`/api/v1` keşif uç noktası.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiInfoController(configuration)` | Bağlantı adresi için yapılandırmayı alır. |
| `GetApiInfo()` | v1 kaynaklarının ve science-service'teki v2 listelerinin örnek bağlantılarını sözlük olarak döner. `health`/`info` bağlantısı vermez: proxy arkasında o yollar web sunucusuna gider. |

### `Element.Services.Element.API/Controllers/ElementsController.cs`
Element listesi, arama, karşılaştırma, komşular, fiyat geçmişi ve ticker uç noktaları. Sınıf düzeyinde `[ResponseCache(Duration = 5)]` vardır.

| Fonksiyon | Ne yapar |
|---|---|
| `ElementsController(catalogue, market, configuration)` | Element ve piyasa sorgularını, bağlantı adresi için de yapılandırmayı alır. |
| `GetAll(...)` | Sorgu parametrelerinden `ElementFilter` kurar ve sayfalı listeyi döner. |
| `Search(q, page, pageSize)` | `q` boşsa ya da 120 karakteri (`MaxSearchLength`) aşarsa 400 döner; değilse arar ve sayfalı döner. |
| `GetBySymbol(symbol)` | Tek elementi döner; yoksa 404. |
| `GetRandom()` | Rastgele bir element döner; yanıt `no-store` taşır. |
| `Compare(symbols)` | Virgüllü 2–6 sembolü doğrular, istenen sırayı koruyarak elementleri ve metrik kazananlarını döner. |
| `GetNeighbors(symbol)` / `GetRelated(symbol, limit)` | Periyodik tablo komşularını ya da aynı kategoride atom numarasına en yakın elementleri döner; geçersiz `limit` 6 olur. |
| `GetPriceHistory(symbol, limit)` | Son fiyat noktalarını döner; geçersiz `limit` 20 olur. |
| `GetTicker(symbol)` | `MarketQueries.TickerAsync` sonucunu `TickerResponseDto`'ya çevirir; element yoksa 404. |
| `Paginate(source, request, path)` | Sayfayı `PageRequest.Cut` ile keser; next/prev bağlantıları çağıranın `page`/`pageSize` dışındaki bütün parametrelerini kaçışlı olarak tekrarlar. |
| `IsPagingKey(key)` | Anahtar harf büyüklüğüne bakılmadan `page` ya da `pageSize` ise `true` döner (bağlantıda çift anahtar oluşmasın diye). |

### `Element.Services.Element.API/Controllers/CategoriesController.cs`
Kategori listesi ve kategoriye göre elementler. Sınıf 300 sn, element sayfası 5 sn `Cache-Control` taşır.

| Fonksiyon | Ne yapar |
|---|---|
| `CategoriesController(catalogue, configuration)` | Sorguları ve bağlantı adresi için yapılandırmayı alır. |
| `GetAll()` / `GetBySlug(slug)` | Kategorileri kimlik sırasıyla ya da tek kategoriyi slug ile döner; yoksa 404. |
| `GetElements(slug, page, pageSize)` | Kategorinin elementlerini atom numarası sırasıyla sayfalar ve bağlantılarıyla döner. |
| `MapToDto(category)` | Kategoriyi `self` ve `elements` bağlantılarıyla yanıt nesnesine çevirir. |

### `Element.Services.Element.API/Controllers/MarketController.cs`
Piyasa panosu ve en çok hareket edenler. Sınıf düzeyinde `[ResponseCache(Duration = 5)]` vardır.

| Fonksiyon | Ne yapar |
|---|---|
| `Movers(limit)` | 24 saatte en çok oynayan `limit` elementi döner; geçersiz `limit` 12 olur. |
| `Board()` | Bütün elementlerin pano satırlarını döner. |

### `Element.Services.Element.API/Controllers/MarketStreamController.cs`
Canlı fiyat akışının uç noktası (`GET /api/v1/market/stream`).

| Fonksiyon | Ne yapar |
|---|---|
| `MarketStreamController(hub, lifetime)` | Bağlantıları tutan hub'ı ve uygulamanın yaşam döngüsünü alır. |
| `Stream(requestAborted)` | Hub'dan yer ister; yer yoksa `503` problem yanıtı ve `Retry-After: 30` döner. Yer varsa `TypedResults.ServerSentEvents` ile `PriceStreamEvents.ReadAsync` olaylarını gönderir. Akış istemci ayrılınca da servis kapanırken de biter; açık bir akış kapanışı bekletmez. Yanıt önbelleğe alınmaz. |

### `Element.Services.Element.API/Streaming/PriceStreamHub.cs`
Bir kopyadaki açık akış bağlantılarını tutar ve her kareyi hepsine dağıtır; geçmişi saklamaz.

| Fonksiyon | Ne yapar |
|---|---|
| `PriceStreamHub(maxConnections)` | Aynı anda en çok bu kadar bağlantı kabul eden hub'ı kurar. |
| `ConnectionCount` | O an açık bağlantı sayısı; sıfırken tüketici iş yapmaz. |
| `TrySubscribe()` | Yer varsa bağlantıya 8 karelik (`FramesBufferedPerConnection`) sınırlı bir kuyruk açıp `Subscription` döner, hub doluysa `null`. Saymak ve eklemek tek kilidin içindedir; aynı anda gelen bağlantılar son yeri paylaşamaz. |
| `Publish(frame)` | Kareyi beklemeden bütün bağlantıların kuyruğuna koyar; dolu kuyrukta en eski kare düşer. |
| `Subscription.Frames` / `Dispose()` | Bağlantının okuyacağı kareler; `Dispose` bağlantının yerini boşaltır (iki kez çağrılabilir). |

### `Element.Services.Element.API/Streaming/PriceStreamFrame.cs`
Akıştaki bir `prices` olayının gövdesi ve onu fiyat olayından kuran kod.

| Fonksiyon | Ne yapar |
|---|---|
| `From(message, openPrices, spread)` | Olaydaki her fiyat için bid/ask'i spread'den, 24 saatlik değişimi başlangıç fiyatından hesaplar (başlangıç fiyatı yoksa değişim `null`); sembolü boş olan kalemi atlar. |
| `ToJson()` | Kareyi REST yanıtlarıyla aynı biçimde (camelCase, sayılar JSON sayısı) metne çevirir. |
| `PriceStreamQuote(...)` | Tek elementin akıştaki satırı: `symbol`, `last`, `change24hPct`, `bid`, `ask`. |

### `Element.Services.Element.API/Streaming/PriceStreamEvents.cs`
Tek bir akış bağlantısının SSE olaylarını üretir.

| Fonksiyon | Ne yapar |
|---|---|
| `Prices` / `Ready` / `Ping` | Olay adları: `prices`, `ready`, `ping`. |
| `KeepAliveInterval` | Hiçbir şey gönderilmeden geçebilecek en uzun süre (20 sn); dolunca `ping` gider. |
| `ReadAsync(subscription, keepAliveInterval, closed)` | Önce `ready` olayını (tarayıcıya 5 sn sonra yeniden bağlanmasını söyleyen `retry` alanıyla) hemen gönderir, sonra her kare için bir `prices` olayı, sessizlikte `ping` üretir. `closed` iptal edilince hata fırlatmadan biter ve bağlantının hub'daki yerini boşaltır. |

### `Element.Services.Element.API/Streaming/StreamedPrices.cs`
Akışın geriye gitmemesini sağlayan kayıt: her elementin bu kopyaya ulaşan en yeni fiyatı ne zaman oluştu? Süreç başına bir tanedir, çünkü tüketici nesnesi yalnız bir mesaj yaşar.

| Fonksiyon | Ne yapar |
|---|---|
| `TakeNewer(message)` | Olayı, daha yenisi görülmüş fiyatlar çıkarılmış olarak döner ve kalanların zamanını kaydeder. Aynı anda oluşmuş fiyat kabul edilir. |

### `Element.Services.Element.API/Streaming/PriceStreamConsumer.cs`
Servisin kendi fiyat olayını canlı akışın karesine çeviren RabbitMQ tüketicisi.

| Fonksiyon | Ne yapar |
|---|---|
| `NewQueueName()` | Bu sürece özel kuyruk adını üretir: `catalog-price-stream-<makine adı>-<8 hane>`. |
| `Consume(context)` | Önce `StreamedPrices` ile geç kalmış fiyatları ayıklar; bunu kimse bağlı değilken de yapar, çünkü biraz sonra bağlanan ziyaretçi yeni fiyatı panodan okumuş olur. Bağlı kimse yoksa ya da fiyat kalmadıysa kare göndermez. Varsa paylaşılan başlangıç fiyatlarını alır, kareyi kurar ve hub'a verir. Hata olursa uyarı loglar ve kareyi atlar; yeniden deneme eski fiyatı yenilerinin ardından göndereceği için hata fırlatmaz. |

### `Element.Services.Element.API/Controllers/StatisticsController.cs`
Katalog istatistikleri. Sınıf düzeyinde `[ResponseCache(Duration = 5)]` vardır.

| Fonksiyon | Ne yapar |
|---|---|
| `GetOverview()` | Bütün elementlerin istatistiğini döner. |
| `GetByCategory(name)` | Kategori adı bu metni içeren elementlerin istatistiğini döner; hiç yoksa 404. |

### `Element.Services.Element.API/DTOs/ElementDtoMapper.cs`
Veritabanındaki elementi herkese açık v1 JSON şekline çevirir.

| Fonksiyon | Ne yapar |
|---|---|
| `ToDto(element, baseUrl)` | Referans dosyasındaki değerleri tercih ederek detay, medya, ticaret, piyasa ve bağlantı bloklarını doldurur; 10 g fiyatı 120 KREDI ve üstüyse ücretsiz kargo işaretler. |
| `BuildLinks(element, baseUrl)` | `self`, `history`, `ticker`, `compounds`, `category` ve PubChem bağlantılarını üretir. |

### `Element.Services.Element.API/DTOs/ElementResponseDto.cs`
Sadece veri sınıfları: `ElementResponseDto` ve alt blokları `ElementDetailInfo`, `ElementMediaInfo`, `ElementCommerceInfo`, `ElementMarketInfo` (alan sırası JSON sırasıdır).

### `Element.Services.Element.API/DTOs/CategoryResponseDto.cs`
Sadece veri sınıfı: kategori yanıtı (id, ad, slug, açıklama, bağlantılar).

### `Element.Services.Element.API/DTOs/PaginatedResponse.cs`
Liste yanıtının zarfı (`PaginatedResponse<T>`, `PaginationInfo`) ve istenen sayfa.

| Fonksiyon | Ne yapar |
|---|---|
| `PageRequest(page, pageSize)` | 1'den küçük sayfayı 1, 1'den küçük boyutu 20, 100'den büyük boyutu 100 yapar. |
| `Cut(source, map, link, minPages)` | Listeden sayfayı keser (atlama sayısı taşmasın diye `long` hesap) ve sayı, sayfa, next/prev bilgisini kurar. |

### `Element.Services.Element.API/DTOs/TickerResponseDto.cs`
Ticker yanıtının şekli: `TickerResponseDto` ve sparkline noktası `SparklinePointDto`.

| Fonksiyon | Ne yapar |
|---|---|
| `From(ticker)` | `Ticker` değerini herkese açık alan adlarına çevirir. |

### `Element.Services.Element.API/DTOs/AnalyticsDtos.cs`
Sadece veri sınıfı: karşılaştırma yanıtı (`elements` + `comparison`).

### `Element.Services.Element.Core/Application/CatalogueQueries.cs`
API'nin elementler ve kategoriler hakkında sorabildiği her şey.

| Fonksiyon | Ne yapar |
|---|---|
| `ListAsync(filter)` / `StatisticsAsync(filter)` | Süzgece uyan elementleri sırasıyla ya da istatistikleriyle verir. |
| `FindAsync(symbol)` | Tek elementi veritabanından o anki haliyle okur; yoksa `null`. |
| `RandomAsync()` / `ManyAsync(symbols)` | Rastgele bir element ya da istenen sırayla birden çok element verir; bilinmeyen sembol düşer. |
| `NeighborsAsync(symbol)` / `RelatedAsync(symbol, count)` | Tablo komşularını ya da aynı kategorideki en yakın elementleri verir; sembol yoksa `null`. |
| `HistoryAsync(symbol, limit)` | En yeni fiyat noktalarını verir; bilinmeyen sembolde boş liste. |
| `CategoriesAsync()` / `FindCategoryAsync(slug)` / `InCategoryAsync(category)` | Kategorileri, tek kategoriyi ve kategorinin elementlerini verir. |

### `Element.Services.Element.Core/Application/MarketQueries.cs`
Piyasa hakkındaki sorular: pano, hareket edenler, ticker.

| Fonksiyon | Ne yapar |
|---|---|
| `BoardAsync()` | Her element için bir `BoardRow` üretir; `updatedAt` fiyatların okunduğu andır. Element listesini ve başlangıç fiyatlarını aynı anda ister: veritabanı yavaşsa iki bekleme üst üste eklenmez. |
| `MoversAsync(limit)` | Değişimi bilinen satırları mutlak değişime göre sıralar. |
| `TickerAsync(symbol)` | Fiyatı ve stoğu canlı, 24 saatlik özeti paylaşılan görüntüden okuyup `Ticker` kurar; sembol yoksa `null`. |

### `Element.Services.Element.Core/Application/SettleHouseTrade.cs`
İş akışı: ev ile yapılan bir işlem elementin fiyatını bir kez iter. Sonuç `Settlement` ile söylenir: `PriceMoved`, `AlreadySettled`, `UnknownElement`.

| Fonksiyon | Ne yapar |
|---|---|
| `ExecuteAsync(trade)` | Elementi kilitler, işareti arar, işlem daha önce fiyatlanmadıysa fiyatı iter ve işareti, geçmişi, olayı aynı işlemde yazar. |

### `Element.Services.Element.Core/Application/TickMarket.cs`
İş akışı: simülatörün bir turu.

| Fonksiyon | Ne yapar |
|---|---|
| `ExecuteAsync()` | Bütün elementleri kilitler, her birini çapa fiyatı çevresinde oynatır, turun bütün değişimlerini tek zaman damgası ve tek olayla kaydeder. Kaç fiyatın oynadığını döner. |

### `Element.Services.Element.Core/Application/CopyStockLevels.cs`
İş akışı: inventory-service'in duyurduğu düzeyleri kopyaya alır.

| Fonksiyon | Ne yapar |
|---|---|
| `ExecuteAsync(levels)` | Adı geçen elementleri kilitler ve `StockCopy.Apply` uygular; kaç elementin değiştiğini döner. |

### `Element.Services.Element.Core/Application/CopyStockShelf.cs`
İş akışı: rafın tamamını okuyup kopyaya alır.

| Fonksiyon | Ne yapar |
|---|---|
| `ExecuteAsync()` | Rafı işlem açılmadan önce HTTP ile okur (hiçbir satır kilidi başka bir servisi beklemez), sonra bütün elementleri kilitleyip `StockCopy.ApplyShelf` uygular. |

### `Element.Services.Element.Core/Application/Ports/`
İş akışlarının dış dünyadan istedikleri. Altı küçük arayüz: `IElementStore` (işlem aç, elementi kilitle), `ITradeBook` (işlem işaretleri), `IPriceLedger` (geçmiş + olay, eski geçmişi sil), `IInventoryShelf` (rafı oku), `ILiveElements` (tek element, geçmiş), `ICatalogueSnapshot` (paylaşılan okumalar).

### `Element.Services.Element.Core/Domain/ElementAnalytics.cs`
Veritabanından bağımsız, yan etkisiz analiz fonksiyonları; birim testlerin ana hedefi.

| Fonksiyon | Ne yapar |
|---|---|
| `Query(source, filter)` | Filtreye uyan elementleri seçer, istenen anahtara göre sıralar, eşitlikte atom numarasına bakar. |
| `ComputeStatistics(elements)` | Sayı, ortalama ve medyan fiyat, en ucuz/pahalı/ağır/yüksek erime, toplam stok ve kategori/faz/blok sayımlarını hesaplar; boş listede sıfırlanmış sonuç döner. |
| `Compare(elements)` | Verilen kümede her metriğin kazananının sembolünü bulur. |
| `Neighbors(all, target)` | Aynı periyotta sağ/sol ve aynı grupta üst/alt hücreleri tekrarsız toplar. |
| `AddIfNew(candidate)` | (`Neighbors` içinde) Aday boş, hedefin kendisi veya zaten listede değilse ekler. |
| `FindCell(period, group)` | (`Neighbors` içinde) Verilen periyot/grup hücresindeki elementi bulur. |
| `Related(all, target, count)` | Aynı kategorideki elementleri atom numarası farkına göre sıralayıp ilk `count` kadarını alır. |
| `Median(sortedValues)` | Sıralı listenin medyanını bulur; çift sayıda ortadaki ikisinin ortalamasını 4 haneye yuvarlar. |
| `CountBy(elements, keySelector)` | Anahtara göre gruplayıp en kalabalık grup önde olacak şekilde sayar. |
| `ValueOrDefault(value, fallback)` | Boş metin yerine yedek değeri ("unknown", "?") koyar. |

### `Element.Services.Element.Core/Domain/ElementFilter.cs`
Sorgu tanımı: hangi elementin eşleştiği ve nasıl sıralanacağı.

| Fonksiyon | Ne yapar |
|---|---|
| `ElementSort` | Desteklenen sıralama anahtarları (atom no, ad, fiyat, kütle, yoğunluk, erime, kaynama, puan). |
| `ParseSort(value)` | `sort` metnini sıralama anahtarına çevirir; bilinmeyen değer atom numarası olur. |
| `Matches(element)` | Ayarlı tüm filtreleri (kategori, blok, faz, grup, periyot, fiyat aralığı, stokta, arama) sırayla kontrol eder. |
| `SortKey(element)` | Seçili sıralama anahtarının değerini verir; eksik ölçümler en küçük değer sayılır. |
| `MatchesSearch(element)` | Arama metnini ad, sembol, Türkçe ad ve atom numarasında arar; iki taraf da `SearchText.Fold` ile sadeleşir. Yalnız aksandan oluşan metin hiçbir şey bulmaz. |

### `shared-lib/Text/SearchText.cs`
Arama karşılaştırmasının ortak biçimi: küçük harf, `İ` ve `ı` yerine `i`, aksansız. compound-service de aynı dosyayı kullanır. `Core` hiçbir kitaplığa başvurmadığı için dosya onun içine derlenir (csproj'daki `Compile Include … Link` satırı) ve orada `internal`'dır.

| Fonksiyon | Ne yapar |
|---|---|
| `Fold(text)` | Metni sadeleştirir. Hiç hata vermez: geçersiz Unicode içeren metin (`?q=%EF%BF%BE`) olduğu gibi kalır ve hiçbir ada uymaz; önceden `500` dönüyordu. |

### `Element.Services.Element.Core/Domain/ElementStatistics.cs`
Sadece veri kayıtları: `ElementRef`, `ElementStatistics`, `ElementComparison`.

### `Element.Services.Element.Core/Domain/ElementSymbol.cs`
Element sembolü: bir ile üç Latin harfi. `au`, ` AU ` ve `Au` aynı semboldür.

| Fonksiyon | Ne yapar |
|---|---|
| `TryParse(text)` / `Parse(text)` | Metni sembole çevirir; sembol olamayacak metinde `false` döner ya da hata fırlatır. Harfler makinenin diline bakmadan küçültülür: Türkçe bir sunucuda `I` yoksa `ı` olur ve iyot bulunamazdı. |
| `Key` | Veritabanı aramalarının kullandığı küçük harfli biçim. |

### `Element.Services.Element.Core/Domain/HouseTrade.cs`
Müşteri ile ev arasında bitmiş bir işlem: kimlik, sembol, pozitif gram ve yön (`TradeSide.Buy` / `Sell`).

| Fonksiyon | Ne yapar |
|---|---|
| `ForCompletedOrder(orderId, symbol, grams)` | Tamamlanan sipariş; fiyatı yukarı iter. |
| `ForDeskSale(saleId, symbol, grams)` | Masa satışı; fiyatı aşağı iter. Satışın kendi kimliği olmadığı için kimlik mesaj kimliğidir. |

### `Element.Services.Element.Core/Domain/Spread.cs`
Evin yarım spread'i: alış teklifi `last`'ın bu oran kadar altında, satış teklifi üstündedir. Her zaman 0 ile 1 arasındadır.

| Fonksiyon | Ne yapar |
|---|---|
| `FromSetting(configured)` | 0 ya da eksi değer "ayarlanmamış" demektir ve 0,008 verir; 1 ve üstü hata fırlatır. |

### `Element.Services.Element.Core/Domain/PriceChanged.cs`
Alan olayı: bir elementin fiyatı şu anda şu değere geldi (`Symbol`, `Price`, `At`). Aggregate döner; geçmiş satırı ve `ElementPricesChangedEvent` bundan yazılır.

### `Element.Services.Element.Core/Domain/MarketMaker.cs`
Sanal piyasanın sayıları ve hesapları: etki katsayısı ve %3 tavan, tur başına oynama ve çekim, taban fiyat, 24 saatlik pencere, KREDI.

| Fonksiyon | Ne yapar |
|---|---|
| `NextLast(last, grams, depthGrams, side)` | İşlem büyüklüğünün piyasa derinliğine oranıyla fiyatı alışta yukarı, satışta aşağı iter; hareket en fazla %3, fiyat en az 0,0001. |
| `Quotes(last, spread)` | `last`'ın iki yanına bid ve ask koyar. |
| `ChangePct(last, first)` | İlk fiyata göre yüzde değişimi verir; ilk fiyat yok ya da sıfırsa `null`. |
| `RoundPrice(price)` | Fiyatın saklandığı ve gösterildiği biçim: 4 ondalık. |

### `Element.Services.Element.Core/Domain/BoardRow.cs`
Panonun bir satırı (JSON alanlarıyla birebir aynı).

| Fonksiyon | Ne yapar |
|---|---|
| `For(element, openPrice, spread, readAt)` | Bid/ask'i ve 24 saatlik değişimi hesaplar; başlangıç fiyatı yoksa değişim `null` olur. |

### `Element.Services.Element.Core/Domain/Ticker.cs`
Tek elementin fiyat etiketi (`Ticker`), arkasındaki günün özeti (`MarketDay`) ve tek fiyat noktası (`PricePoint`).

| Fonksiyon | Ne yapar |
|---|---|
| `For(element, day, spread, now)` | Etiketi kurar. Son fiyat yüksek ve düşük için her zaman hesaba katılır; geçmiş boş olsa da, özet fiyattan bir an önce okunmuş olsa da. |

### `Element.Services.Element.Core/Domain/AnchorPrices.cs`
Her elementin tohum fiyatı: simülatörün fiyatı geri çektiği çapa.

| Fonksiyon | Ne yapar |
|---|---|
| `Of(symbol)` | Çapa fiyatını verir; bilinmeyen sembolde `null` (çekim olmaz). |

### `Element.Services.Element.Core/Domain/StockLevel.cs`
`StockLevel` bir sembolün inventory-service'teki düzeyidir (stok, rezerv, satır sürümü); eksi değerle kurulamaz. `StockShelf` rafın tamamıdır: düzeyler ve satırı olmayan sembollerin varsayılan stoğu.

### `Element.Services.Element.Core/Domain/StockCopy.cs`
Katalogdaki stok kopyasını inventory-service ile aynı tutan saf kurallar.

| Fonksiyon | Ne yapar |
|---|---|
| `Apply(elements, levels)` | Duyurulan düzeyleri adını taşıdıkları elementlere uygular ve kaç elementin değiştiğini döner; listede olmayan sembolün düzeyi atlanır. |
| `ApplyShelf(elements, shelf)` | Rafın tamamını uygular: listedeki semboller kendi düzeyini, listede olmayan her element varsayılan stoğu sürüm 0 ile alır (yalnız hiç düzey almamış kopyanın yerine geçer). |

### `Element.Services.Element.Core/Entities/ChemicalElement.cs`
Aggregate kökü: elementin sabit bilgisi, fiyatı, piyasa derinliği ve stok kopyası. Bilgi alanları yalnız oluşturulurken yazılır; fiyat, stok ve metinler yalnız aşağıdaki metotlarla değişir.

| Fonksiyon | Ne yapar |
|---|---|
| `RecordTrade(trade, now)` | İşlemden sonra fiyatı `MarketMaker.NextLast` ile iter ve `PriceChanged` döner. Başka bir elementin işlemi hata fırlatır. |
| `Drift(anchorPrice, noise, now)` | Bir simülatör turu: gürültü (-1 ile 1 arası, dışı hata) çarpı %0,4, artı çapaya çekim. Taban fiyata ulaşacak hareket yapılmaz ve `null` döner. |
| `ApplyStockLevel(level)` | Duyurulan düzeyi kopyaya yazar ve kopya değiştiyse `true` döner; sürümü kopyadakinden eski olan düzeyi yok sayar. |
| `Describe(description)` | Türkçe ad, özet, görsel ve mağaza bilgisini (`ElementDescription`) yazar, bloğu saklar. |
| `ResolveBlock()` | Grup, atom numarası ve kategoriden s/p/d/f bloğunu çıkarır (H ve He her zaman s). |
| `Is(symbol)` / `AvailableStock` | Sembolün bu elementi gösterip göstermediği; satılabilir gram (stok eksi rezerv). |

### `Element.Services.Element.Core/Entities/TradeMarker.cs`
"Bu işlem fiyatı itti" notu; fiyatın en çok bir kez itilmesini sağlar. Tablonun adı servisin stok tuttuğu günlerden kalma `StockReservations`'tır, sütunları ve değerleri değişmedi.

| Fonksiyon | Ne yapar |
|---|---|
| `For(trade, element, now)` | İşlemin işaretini kurar: sipariş `Priced`, masa satışı `SoldPriced`. |
| `IsPriced` | Durum `Priced`, `SoldPriced` ya da eski `Fulfilled` ise `true`. |
| `MarkPriced()` | Eski bir `Reserved`/`Released` satırını `Priced` yapar; zaten fiyatlanmışsa hata fırlatır. |
| `TradeMarkerStatus` | Beş durum; veritabanında adlarıyla metin olarak durur. |

### `Element.Services.Element.Core/Entities/ElementCategory.cs`
Sadece veri sınıfı: kategori (id, ad, slug, açıklama).

### `Element.Services.Element.Core/Entities/ElementPriceHistory.cs`
Bir elementin belli bir andaki fiyatı; yazıldıktan sonra değişmez.

| Fonksiyon | Ne yapar |
|---|---|
| `Of(change)` | `PriceChanged` olgusundan geçmiş satırı üretir; tek üretim yolu budur. |

### `Element.Services.Element.Infrastructure/CatalogueServices.cs`
Sorguları ve iş akışlarını portlarını karşılayan uyarlamalarla birleştirir.

| Fonksiyon | Ne yapar |
|---|---|
| `AddCatalogue(services)` | DbContext, mesaj yolu, `Spread` ve raf okuması dışında her şeyi kaydeder; onlar yapılandırmaya bağlı olduğu için `Program.cs`'tedir. |

### `Element.Services.Element.Infrastructure/Caching/SharedValue.cs`
Eskiyene kadar bütün okuyucuların paylaştığı tek değer. `IMemoryCache.GetOrCreateAsync` süre dolduğunda gelen her isteğe kendi okumasını yaptırıyordu. Sınırların nedeni "Veritabanı cevap vermezse" bölümündedir.

| Fonksiyon | Ne yapar |
|---|---|
| `SharedValue(name, load, timeToLive, oldestServed, clock, logger)` | Okumayı, değerin ne zaman yeniden okunacağını (`timeToLive`) ve okunamadığında en çok ne kadar eskisinin verileceğini (`oldestServed`) alır. |
| `GetAsync(ct)` | Değer tazeyse onu verir. Eskiyse süren tek okumayı en çok 1 saniye bekler, sonra eski değeri verir. Değer yoksa ya da `oldestServed`'dan eskiyse okumayı sonuna kadar bekler ve hatasını iletir. Vazgeçen istek yalnız kendi beklemesini keser. |
| `LoadAsync(startedAt)` | Okumayı 5 saniyelik sınırla çalıştırır. Başarısız okumayı bir kez `Warning` olarak loglar; süre aşımını `TimeoutException` ile bildirir. |

### `Element.Services.Element.Infrastructure/Caching/CatalogueSnapshot.cs`
`ICatalogueSnapshot` uyarlaması: paylaşılan okumalar ve süreleri. Her okuma kendi DbContext'iyle çalışır.

| Fonksiyon | Ne yapar |
|---|---|
| `ElementsAsync()` / `OpenPricesAsync()` | Element listesi (5 sn) ve 24 saat önceki fiyatlar (10 sn; tur aralığından kısa). Kesintide en çok 1 dakikalık. |
| `DayOfAsync(symbol)` / `CategoriesAsync()` | Bir elementin günlük özeti (5 sn, kesintide 1 dakika) ve kategoriler (1 saat, kesintide 1 gün). |

### `Element.Services.Element.Infrastructure/Persistence/EfElementStore.cs`
`IElementStore` uyarlaması: değiştirilecek elementler, işlem bitene kadar kilitli.

| Fonksiyon | Ne yapar |
|---|---|
| `InTransactionAsync(work)` | İşi tek işlemde çalıştırır, kaydeder ve onaylar. Açık bir işlem varsa (tüketicide MassTransit açar) ona katılır ve onayı ona bırakır. |
| `LockAsync(symbol)` / `LockAsync(symbols)` / `LockAllAsync()` | Satırları `SELECT … FOR UPDATE` ile okur; birden çok satır her zaman `Id` sırasıyla kilitlenir. İşlem yoksa hata fırlatır, çünkü PostgreSQL kilidi hemen bırakırdı. |

### `Element.Services.Element.Infrastructure/Persistence/EfTradeBook.cs`
`ITradeBook` uyarlaması: `StockReservations` tablosundaki işaretleri bulur ve ekler. İkinci bir işareti birincil anahtar imkânsız kılar.

### `Element.Services.Element.Infrastructure/Persistence/EfElementRepository.cs`
Salt okunur sorgular; hiçbir sonuç izlenmez. `ILiveElements` olarak tek elementi doğrudan okur; geri kalanı yalnız `CatalogueSnapshot` çağırır.

| Fonksiyon | Ne yapar |
|---|---|
| `FindAsync(symbol)` / `NewestPricesAsync(symbol, limit)` | Tek elementi ve en yeni fiyat noktalarını okur. |
| `AllAsync()` / `CategoriesAsync()` | Bütün elementleri atom numarasına, kategorileri kimliğe göre okur. |
| `OpenPricesAsync(since)` | Her element için verilen andan sonraki ilk fiyatı tek indeks aramasıyla bulur. |
| `DayAsync(symbol, since)` | Açılış, yüksek, düşük (SQL'de toplanır), işlem hacmi ve son 24 noktayı okur. |
| `VolumeAsync(symbol, since)` | İşaretlerdeki gramları toplar: siparişler, masa satışları ve eski `Fulfilled` satırları. `IX_StockReservations_lower_ElementSymbol_CreatedAt` indeksini kullanır. |

### `Element.Services.Element.Infrastructure/Persistence/ElementDbContext.cs`
EF Core bağlamı: tablo ayarları ve MassTransit'in inbox/outbox tabloları. Tohumda duran 119. elementi sorgu filtresi gizler.

| Fonksiyon | Ne yapar |
|---|---|
| `OnModelCreating(modelBuilder)` | Anahtarları, uzunlukları, `numeric(18,4)` tiplerini ve indeksleri tanımlar. Npgsql ile `InboxState` satırına eşzamanlılık belirteci olarak `xmin` bağlar: MassTransit'in kendi `RowVersion` sütunu PostgreSQL'de hiç değişmez, bu yüzden ilk teslimle çakışan bir yeniden teslim fark edilmiyordu. |

### `Element.Services.Element.Infrastructure/Persistence/ElementSeed.cs`
15 kategori ve 119 element satırının tohumu.

| Fonksiyon | Ne yapar |
|---|---|
| `Anchors()` | Tohum fiyatlarını simülatörün çapası (`AnchorPrices`) olarak verir. |

### `Element.Services.Element.Infrastructure/Persistence/ElementDetailSeeder.cs`
Açılışta, görseli boş olan elementlere Türkçe ad, özet, görsel ve mağaza bilgisi verir.

| Fonksiyon | Ne yapar |
|---|---|
| `StartAsync(ct)` | `ImageUrl` boş olan elementleri bulur, `ChemicalElement.Describe` ile doldurur ve bir kez kaydeder. |
| `DescriptionOf(element)` | Bir elementin metinlerini, satıcısını, puanını ve rozetini kategori ve atom numarasından üretir. |
| `PickBadge` / `ImageSlug` / `PhaseLabel` / `ColorOrCategory` / `CategoryUses` / `CategorySeller` / `ParseTurkishNames` | Metin parçalarını seçen küçük yardımcılar. |

### `Element.Services.Element.Infrastructure/Persistence/ElementPropertyCatalog.cs`
`element-properties.json` referans değerleri; bir kez, açılışta okunur.

| Fonksiyon | Ne yapar |
|---|---|
| `Get(symbol)` | Sembolün referans değerlerini, yoksa `null` döner. |
| `LoadReference()` | Dosyayı okur; dosya yoksa ya da boşsa hata fırlatır ve servis açılmaz. |

### `Element.Services.Element.Infrastructure/Messaging/PriceLedger.cs`
`IPriceLedger` uyarlaması: fiyat değişimlerini geçmişe yazar ve duyurur.

| Fonksiyon | Ne yapar |
|---|---|
| `RecordAsync(changes)` | Geçmiş satırlarını ekler ve hepsini tek `ElementPricesChangedEvent` olarak outbox'a koyar. |
| `DeleteBeforeAsync(cutoff)` | Verilen andan eski geçmişi siler. |

### `Element.Services.Element.Infrastructure/Messaging/Consumers/OrderCompletedConsumer.cs`
Tamamlanan siparişi `HouseTrade`'e çevirir ve `SettleHouseTrade`'i çağırır.

| Fonksiyon | Ne yapar |
|---|---|
| `Consume(context)` | Miktar pozitif değilse durur. Katalogda olmayan sembolde uyarı loglar, fiyat oynamaz. |

### `Element.Services.Element.Infrastructure/Messaging/Consumers/ElementSoldConsumer.cs`
Masa satışını `HouseTrade`'e çevirir ve `SettleHouseTrade`'i çağırır.

| Fonksiyon | Ne yapar |
|---|---|
| `Consume(context)` | Gram pozitif değilse durur; mesaj kimliği yoksa uyarı loglayıp atlar, çünkü tekrarı ayırt edilemezdi. |

### `Element.Services.Element.Infrastructure/Messaging/Consumers/StockLevelsChangedConsumer.cs`
Duyurulan stok düzeylerini çevirir ve `CopyStockLevels`'i çağırır. Fiyata dokunmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `Consume(context)` | Sembol olamayacak kalemleri atlar, kalanları kopyaya verir. |

### `Element.Services.Element.Infrastructure/Inventory/InventoryStockClient.cs`
`IInventoryShelf` uyarlaması: inventory-service'in `GET /api/v1/stock` ucunu çağıran HTTP istemcisi.

| Fonksiyon | Ne yapar |
|---|---|
| `ReadAsync(ct)` | Rafın tamamını okur; servise ulaşılamazsa, hata yanıtı gelirse ya da gövdede `items` yoksa hata fırlatır. |

### `Element.Services.Element.Infrastructure/Inventory/StockLevelTranslator.cs`
inventory-service'in kelimelerini (`StockLevelItem`) katalogun tipine çevirir; hem olay hem raf okuması buradan geçer.

| Fonksiyon | Ne yapar |
|---|---|
| `Translate(items)` | Element sembolü olamayacak kalemleri atlar, kalanları `StockLevel` yapar. |

### `Element.Services.Element.Infrastructure/Services/PriceSimulator.cs`
Sanal piyasanın saati: 15 saniyede bir `TickMarket`, saatte bir geçmiş temizliği.

| Fonksiyon | Ne yapar |
|---|---|
| `ExecuteAsync(stoppingToken)` | Servis durana kadar tur çalıştırır; başarısız tur loglanır ve döngü sürer. |
| `PruneHistoryIfDueAsync(ledger)` | Saatte en fazla bir kez, 2 günden (`HistoryRetention`) eski fiyat geçmişini siler. |

### `Element.Services.Element.Infrastructure/Services/StockShelfSync.cs`
`CopyStockShelf`'i açılışta bir kez, sonra 5 dakikada bir çağırır; açılışı bekletmez.

| Fonksiyon | Ne yapar |
|---|---|
| `ExecuteAsync(stoppingToken)` | Okuma başarısız olursa 15 sn sonra yeniden dener; kesintiyi yalnız ilk seferde `Warning`, düzelmeyi ve değişen satır sayısını `Information` olarak loglar. |

Veri dosyası `Infrastructure/Data/element-properties.json` (kaynaklı fiziksel değerler) derlemede `Data/` klasörüne kopyalanır.

`Persistence/Migrations/` klasöründeki migration'ların önemlileri elle yazılmış SQL'dir ve var olan bir veritabanında tekrar çalışsa da bozulmaz:

- `20261001000000_PriceHistoryRetentionIndex`: 2 günden eski fiyat geçmişini bir kez siler ve geçmiş sorgularının kullandığı `IX_PriceHistories_lower_ElementSymbol_Timestamp` indeksini ekler.
- `20261022144840_AddMassTransitOutbox`: outbox/inbox tablolarını ve fiyat, miktar, durum CHECK kısıtlarını ekler. EF'in önerdiği 119 `UpdateData` canlı element bilgisini ezeceği için alınmadı.
- `20261130090146_InboxStateXminConcurrencyToken`: yalnız modeli günceller; `xmin` zaten her satırda bulunan bir sistem sütunudur.
- `20261130092654_InventoryStockCopy`: `MarketDepthGrams` ve `StockVersion` sütunlarını ekler, derinliği o andaki stoktan bir kez kopyalar.
- `20261223000000_PriceAndStockRules`: ticker hacminin indeksini ve üç yeni CHECK kısıtını ekler. Eksi bir stok kopyası varsa önce sıfırlar; bir sonraki raf okuması doğru sayıyı getirir. Eski geçmiş satırlarına dokunmaz. `ALTER TABLE` tablo kilidini en çok 2 saniye bekler (`SET LOCAL lock_timeout`): uzun süren bir okuma (örneğin `pg_dump`) varken kilidi bekleyen `ALTER`, ardından gelen bütün sorguları da sıraya sokar. Süre dolunca migration geri alınır, okuyanlar devam eder ve açılış onu yeniden dener.

`Element.Services.Element.API/Dockerfile` önce yalnız proje dosyalarıyla `restore`, sonra `publish` yapar; konteyner root olmayan `$APP_UID` kullanıcısıyla çalışır.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | `Host=localhost;Database=element_market_db;Username=postgres;Password=<yerel-varsayılan>` | PostgreSQL bağlantısı; sağlık kontrolü de bunu kullanır. Havuz varsayılan olarak 30 bağlantıyla sınırlıdır; `Maximum Pool Size=…` eklenirse o geçerli olur. |
| `RabbitMQ__Host` | `localhost` | RabbitMQ sunucusu. |
| `RabbitMQ__Port` | `5672` | RabbitMQ portu. |
| `RabbitMQ__Username` | `guest` | RabbitMQ kullanıcı adı. |
| `RabbitMQ__Password` | `<yerel-varsayılan>`| RabbitMQ parolası. |
| `Market__SpreadPct` | `0.008` | Bid/ask için last fiyatın iki yanına konan oran; 0 veya negatifse 0,008 kullanılır, 1 ve üstünde servis açılmaz. |
| `Market__StreamMaxConnections` | `500` | Bir kopyanın aynı anda tuttuğu canlı fiyat akışı bağlantısı; dolunca yeni istek `503` + `Retry-After: 30` alır ve web uygulaması yoklamaya döner. |
| `PriceSimulator__Enabled` | `true` | `false` olursa 15 saniyelik fiyat simülatörü hiç başlamaz (testlerde kapatılır). |
| `Inventory__BaseUrl` | `http://localhost:5008` (Docker'da `http://inventory-service:8080`) | Rafın tamamının okunduğu inventory-service adresi. Boş bırakılırsa okuma yapılmaz; stok kopyası yalnız olaylarla güncellenir (testlerde boştur). |
| `PUBLIC_API_BASE` | yok (Docker'da `http://localhost:5000`) | Yanıtlardaki bağlantıların dış adresi; boşsa istek başlıklarından hesaplanır (`shared-lib/Http/PublicBaseUrl.cs`). |
| `ASPNETCORE_ENVIRONMENT` | `Production` (Docker'da `Development`) | Ortam adı; `/info` içinde görünür ve üretim kontrollerini açar. |
| `INTERNAL_API_KEY`, `JwtSettings__Secret` | yok | Bu servis kullanmaz; yalnız üretimde tanımlıysa ortak kütüphane zayıf/dev değerleri reddeder. |

## Tasarım ilkeleri

Katmanlar [ADR 0003](../adr/0003-service-layering-outbox-tdd.md)'ü izler. Bağımlılık içeri doğrudur: `API` ve `Infrastructure` `Core`'u tanır, `Core` hiçbir pakete ve projeye başvurmaz (tek ortak dosyası `SearchText.cs`'i kendi içine derler). Kural koduna EF Core, MassTransit ya da ASP.NET sızması bu yüzden derleme hatasıdır.

**1. Sınırlı bağlam.** Bu servis iki soruya cevap verir: katalogda hangi elementler var, ve evin sanal piyasasında gramı şu an kaç KREDI? Fiyatın, fiyat geçmişinin ve piyasa derinliğinin tek sahibidir. Stoğun (inventory-service), siparişin (order-service), KREDI bakiyesinin (wallet-service), ürünlerin (compound-service) ve bilimsel kaydın (science-service) sahibi değildir. Stok sütunları yalnız gösterim için tutulan bir kopyadır.

| Terim | Anlamı | Koddaki tip |
|---|---|---|
| Element | Katalog kaydı, fiyatı ve stok kopyasıyla | `ChemicalElement` |
| Sembol | Elementin bir ile üç harfli adı | `ElementSymbol` |
| Son fiyat (`last`) | 1 gramın o anki KREDI fiyatı | `ChemicalElement.PricePerGram` |
| Spread, alış ve satış teklifi | Evin `last`'ın iki yanına koyduğu pay | `Spread`, `MarketMaker.Quotes` |
| Ev işlemi | Tamamlanan sipariş ya da masa satışı | `HouseTrade`, `TradeSide` |
| İşlem işareti | "Bu işlem fiyatı itti" notu | `TradeMarker` |
| Piyasa derinliği | İşlemin fiyatı ne kadar iteceğini belirleyen gram | `ChemicalElement.MarketDepthGrams` |
| Çapa | Simülatörün fiyatı geri çektiği tohum fiyatı | `AnchorPrices` |
| Tur | Simülatörün bütün fiyatları bir kez oynatması | `TickMarket` |
| Stok düzeyi, raf | Bir sembolün ya da bütün sembollerin inventory'deki stoğu | `StockLevel`, `StockShelf` |

Bağlam haritası:

| Karşı taraf | Yön | Ortak dil | Çeviri nerede |
|---|---|---|---|
| order-service | yukarı akış (olay), aşağı akış (ticker okur) | `OrderCompletedEvent`; ticker JSON'u | `OrderCompletedConsumer`: olay → `HouseTrade`; `TickerResponseDto` |
| wallet-service | yukarı akış (olay), aşağı akış (ticker okur) | `ElementSoldEvent`; ticker JSON'u | `ElementSoldConsumer`: olay → `HouseTrade` |
| inventory-service | yukarı akış | `StockLevelsChangedEvent`, `GET /api/v1/stock` | `StockLevelTranslator`: ikisi de aynı yerden `StockLevel`'a |
| notification-service | aşağı akış | `ElementPricesChangedEvent` | `PriceLedger`: `PriceChanged` → olay |
| tarayıcı ve API müşterileri | aşağı akış | `/api/v1` JSON'u ve SSE akışı | `ElementDtoMapper`, `TickerResponseDto`, `PriceStreamFrame` |

**2. DDD.** Tek aggregate kökü `ChemicalElement`'tir. Fiyat, derinlik ve stok kopyası aynı satırda durur ve aynı kilitle korunur. `TradeMarker` ayrı bir kayıttır, elemente sembolüyle bağlanır; fiyatla aynı işlemde yazılmasının nedeni "bir işlem fiyatı bir kez iter" kuralının ikisine birden ait olmasıdır. `ElementPriceHistory` değişmeyen bir günlük satırıdır. Değer nesneleri `ElementSymbol`, `Spread`, `HouseTrade`, `StockLevel`, `StockShelf`, `Ticker`, `BoardRow` ve `MarketDay`'dir; ilk dördünün geçersiz hali kurulamaz. Tek alan olayı `PriceChanged`'dir: aggregate onu döner, `PriceLedger` geçmiş satırına ve sözleşme olayına çevirir. Kategoriler, istatistik ve karşılaştırma için aggregate yoktur, çünkü yalnız okunurlar.

| Kural | Kodda | Veritabanında |
|---|---|---|
| Fiyat hep pozitiftir | `ChemicalElement` oluşturulurken; `Drift` tabana inmez, `MarketMaker.NextLast` tabanda durur | `CK_ChemicalElements_PricePerGram_Positive`, `CK_PriceHistories_Price_Positive` |
| Tek işlem fiyatı en çok %3 iter | `MarketMaker.ImpactCap` | yok (tek satırdan anlaşılmaz) |
| Bir işlem fiyatı en çok bir kez iter | `SettleHouseTrade` kilitten sonra işarete bakar; `TradeMarker.MarkPriced` ikinci kez hata verir | `StockReservations` birincil anahtarı (`OrderId`) |
| İşlemin gramı pozitiftir | `HouseTrade` | `CK_StockReservations_Quantity_Positive` |
| İşaretin beş durumu vardır | `TradeMarkerStatus` | `CK_StockReservations_Status` |
| Eski düzey yeni stok kopyasını ezmez | `ChemicalElement.ApplyStockLevel` sürüme bakar | yok; satır kilidi yarışı kapatır |
| Stok, rezerv, sürüm ve derinlik eksi olmaz | `StockLevel`, `ChemicalElement` | `CK_ChemicalElements_StockCopy_NotNegative`, `CK_ChemicalElements_MarketDepthGrams_NotNegative` |
| Alış teklifi pozitiftir | `Spread` 1'den küçüktür | yok; ayar veritabanında değildir |
| Sembol tektir | `ElementSymbol` harf büyüklüğünü eler | unique `IX_ChemicalElements_Symbol` |

**3. SOLID ve OOP.**

- Tek sorumluluk: tüketici mesajı çevirir (`OrderCompletedConsumer`), iş akışı sırayı bilir (`SettleHouseTrade`), aggregate karar verir (`ChemicalElement`), `PriceSimulator` yalnız saattir. Sipariş ve masa satışının ayrı ayrı yazılmış iki akışı tek `SettleHouseTrade` oldu.
- Açık/kapalı: yön ve durum metin ya da `bool` değil, kapalı kümedir (`TradeSide`, `TradeMarkerStatus`, `Settlement`); `MarketMaker.NextLast` bilinmeyen yönü reddeder.
- Yerine geçebilirlik: testlerdeki `InMemoryMarket` gerçek uyarlama gibi davranır, işlem dışında kilit vermez. Kalıtım yalnız çatının istediği yerdedir (`ControllerBase`, `BackgroundService`, `DbContext`).
- Arayüz ayrımı: altı portun en büyüğü dört metotludur. Okuyan kod (`ILiveElements`, `ICatalogueSnapshot`) yazamaz, yazan kod (`IElementStore`) arama yapmaz.
- Bağımlılığın tersine çevrilmesi: portları `Core/Application/Ports` tanımlar, `Infrastructure` uygular. Saat `TimeProvider`, rastgelelik `Random` olarak dışarıdan gelir; aggregate ikisini de bilmez, anı ve gürültüyü parametre olarak alır. İş akışlarının kendi arayüzü yoktur, çünkü tek uygulamaları vardır ve dış dünya değildirler. `ITradeBook` iki satırlık sorguları sarar ama gereklidir: `Core` EF Core'u tanımaz ve iş akışı testleri onun yerine bellek içi işaretleri koyar.

| Port | Uyarlama | Dış dünya |
|---|---|---|
| `IElementStore` | `EfElementStore` | PostgreSQL, satır kilidi, işlem |
| `ITradeBook` | `EfTradeBook` | PostgreSQL |
| `IPriceLedger` | `PriceLedger` | PostgreSQL ve MassTransit outbox'ı |
| `IInventoryShelf` | `InventoryStockClient` | inventory-service (HTTP) |
| `ILiveElements` | `EfElementRepository` | PostgreSQL, anlık okuma |
| `ICatalogueSnapshot` | `CatalogueSnapshot` | bellek, süresi dolunca PostgreSQL |

**4. ACID.** Hiçbir işlemin içinde ağ çağrısı yoktur. Yalıtım her yerde `ReadCommitted`'dır; okuyup sonra yazan her akış satırı önce `FOR UPDATE` ile kilitlediği için bu yeterlidir. Birden çok satır her zaman `Id` sırasıyla kilitlenir, bu yüzden bir tur ile bir stok kopyası birbirini bekler ama kilitlenmez.

| İş akışı | İşlem sınırı | Kilit | Tekrar anahtarı |
|---|---|---|---|
| `SettleHouseTrade` (sipariş, masa satışı) | MassTransit'in tüketici için açtığı işlem: inbox, fiyat, geçmiş, işaret ve outbox birlikte | element satırı | sipariş kimliği ya da mesaj kimliği (`TradeMarker`), ayrıca inbox |
| `TickMarket` (tur) | kendi işlemi: en çok 118 fiyat, her biri için bir geçmiş satırı, tek olay | bütün element satırları | yok; her tur yeni bir olgudur |
| `CopyStockLevels` (duyurulan düzey) | MassTransit'in işlemi | adı geçen satırlar | düzeyin sürümü, ayrıca inbox |
| `CopyStockShelf` (rafın tamamı) | HTTP okumasından sonra açılan kendi işlemi | bütün element satırları | düzeyin sürümü |
| Geçmiş temizliği | tek `DELETE` cümlesi | silinen satırlar | yok; tekrarı zararsızdır |
| Açılış metinleri (`ElementDetailSeeder`) | tek `SaveChanges` | yok | `ImageUrl` boşsa yazar |
| Sorgular | işlem yok | yok | gerekmez |

Bir sipariş fiyatı iterken servis çökerse:

1. Mesaj alındı, işlem onaylanmadı: fiyat, geçmiş, işaret ve olay birlikte geri alınır. Geriye en çok `Consumed` değeri boş bir `InboxState` satırı kalır; MassTransit onu mesajı ilk gördüğünde ayrıca yazar. RabbitMQ mesajı yeniden verir ve akış baştan çalışır.
2. İşlem onaylandı, olay henüz gönderilmedi: olay `OutboxMessage` tablosundadır. Mesaj yeniden gelir, inbox onu işlenmiş bulur, fiyat oynamaz; bekleyen olay gönderilir.
3. Olay gönderildi, mesaj onaylanmadan çökme oldu: olay en kötü durumda aynı `messageId` ile iki kez gider. Canlı akış aynı fiyatı iki kez gösterir; notification-service olayları element başına en yeni fiyatta birleştirir.

Tüketici bir hatayla düşerse aynı mesaj 5 saniye arayla 3 kez yeniden denenir, sonra hata kuyruğuna gider; sebep veritabanı kesintisiyse kendi kuyruğuna döner. Inbox kayıtları bir süre sonra silinir; aynı sipariş aylar sonra yeni bir mesaj kimliğiyle gelse bile işaret satırı fiyatın ikinci kez oynamasını önler. Aynı mesajın iki teslimi çakışırsa bayat inbox satırı `xmin` belirteci yüzünden yazılamaz ve deneme baştan başlar.

Servisler arasında ortak işlem yoktur. Stok kopyası inventory'yi normalde bir saniye içinde izler, pano en çok birkaç saniye, veritabanı kesintisinde en çok bir dakika eskidir. Para söz konusu olduğunda okunan yer ticker'dır ve onun fiyatı her istekte veritabanından gelir.

**5. TDD.**

| Katman | Dosyalar | Test | Ne kanıtlar |
|---|---|---|---|
| Alan | `ChemicalElementTests`, `MarketMakerTests`, `TradeTests`, `StockCopyTests`, `ElementAnalyticsTests` | 74 | fiyat, stok, sembol, spread ve süzme kuralları; milisaniyeler, G/Ç yok |
| İş akışı ve sorgu | `MarketUseCaseTests`, `QueryTests`, `SharedValueTests` (`Fakes.cs` ile) | 35 | tekrar, bilinmeyen element, tek olay, raf okuması sırası, tek okuma, takılan ve başarısız okuma |
| Uyarlama (bellek içi) | `EfElementRepositoryTests`, `ElementDbContextTests`, `PriceStreamTests` | 26 | günlük özet, 24 saatlik pencere, hacme giren işaretler, modelin migration'larla uyumu, akış karesi, sırası ve hub sınırı |
| Mimari | `CatalogArchitectureTests` | 4 | `Core` yalnız temel kitaplığı görür; controller ve tüketici veritabanına uzanmaz; fiyatın açık `set`'i yoktur |
| Gerçek PostgreSQL ve RabbitMQ | `Catalog*IntegrationTests` | 74 | kilit, geri alma, CHECK kısıtları, HTTP sözleşmesi, akış, cevap vermeyen veritabanı |

Hangi kuralı hangi test korur (her biri kural bilerek bozularak denendi ve kırmızıya döndü):

| Bozulan kural | Kırmızıya dönen test |
|---|---|
| İşlem satırı kilitlemeden okur | `TicksTradesAndStockCopies_ThatOverlap_LoseNoUpdate_AndDoNotDeadlock` |
| Tur satırları kilitlemeden ya da başka sırayla okur | aynı test |
| Raf, kilit alındıktan sonra okunur | `ALevelAnnouncedWhileTheShelfIsBeingRead_IsNotUndoneByTheOlderRead` |
| Olay outbox'ı atlayıp doğrudan gönderilir | `AConsumerThatFailsHalfWay_LeavesNothingBehind_AndTheRetrySettlesTheOrderOnce` |
| Bağlantı sınırı kalkar | `ACrowdArrivingAtOnce_IsAnswered_ForAtMostAFewQueries` |
| İşarete bakılmaz | `TheSameTradeAgain_ChangesNothing` |
| Eski düzey yeniyi ezer | `AStockLevelOlderThanTheCopy_IsIgnored` |
| Her okuyucu kendi okumasını yapar | `ReadersThatArriveTogether_WaitForOneLoad` |
| Okumanın süre sınırı kalkar | `WithoutAnEarlierValue_ALoadThatHangs_IsGivenUpAfterFiveSeconds_AndTheNextReaderStartsANewOne` ve `ADatabaseThatHangs_CostsTheVisitorsASecond_AndAfterAMinuteTheyAreToldTheTruth` |
| Eski değer sınırsız verilir ya da hiç verilmez | `AValueFromBefore_IsServedForAMinute_AndThenTheFailureIsShown` |
| Kesintide mesaj park edilir | `ADatabaseThatDoesNotAnswer_DelaysOrdersSalesAndStockLevels_AndParksNone` |
| Geçersiz mesaj boşuna yeniden denenir | `AStockLevelThatCannotExist_IsParkedAtOnce` |
| Geç gelen fiyat akışa konur | `AnEventThatArrivesAfterANewerOne_DoesNotBringTheOldPriceBack` |
| Pencere 24 saatten farklıdır | `TheFiguresOfADay_CoverTheLast24Hours_ToTheMinute` |
| Yalnız ayrılmış gram hacme girer | `ADaysVolume_CountsGramsThatWereTraded_NotGramsThatWereOnlyReserved` |
| Migration kilidi süresiz bekler | `RulesMigration_BehindALongReader_LetsTheOtherReadersThrough_AndEndsWhenTheReaderDoes` |
| Hub sınırı kilitsiz sayılır | `Hub_ConnectionsArrivingAtTheSameInstant_NeverExceedTheCap` |
| Spread 1 kabul edilir | `ASpreadOfOneOrMore_IsRefused_BecauseTheBidWouldBeZeroOrNegative` |

Yeni bir kural önce testle yazılır. Sembol kuralı böyle geldi: Türkçe kültürle açılan bir sunucuda `GET /api/v1/elements/I` 404 dönüyordu, çünkü `I` küçültülünce `ı` oluyor ve iyot bulunamıyordu.

1. `CatalogHttpContractIntegrationTests`'e `SymbolsAndSlugs_AreRead_WhateverTheServerCultureOrTheText` yazıldı ve eski kodda kırmızı olduğu görüldü: 200 beklendi, 404 geldi.
2. Kural `ElementSymbol`'e kondu, çünkü bir metnin sembol olup olmadığını o bilir. Aynı kural `TradeTests.ASymbol_IsReadTheSameOnATurkishServer` ile veritabanı olmadan da sınanır.
3. Sorgular ve tüketiciler metni `ElementSymbol`'e çevirerek içeri alır. Kural tek yerde kaldığı için controller'lar değişmedi.

**6. Bilinen sınırlar ve bilinçli tercihler.**

- Bellekteki görüntü kopya başınadır. Birden çok kopya çalışırsa iki istek 5 saniye içinde farklı bir pano görebilir. Kopya sayısı artarsa ortak bir önbellek düşünülmelidir.
- Veritabanı kesintisinde liste, pano ve istatistik bir dakikaya kadar eski sayıları gösterir. Yanıt bunu ayrıca söylemez; panodaki `updatedAt` fiyatların okunduğu andır.
- Akıştaki sıra olayın `changedAt` değerine göredir ve bu değeri fiyatı değiştiren kopyanın saati yazar. Birden çok kopyada saatler ayrışırsa bir fiyat en çok o fark kadar geç görünür; bir sonraki tur düzeltir.
- Simülatör her kopyada çalışır; iki kopya iki kat sık tur demektir. Bugün tek kopya çalıştığı için kilitli bir lider seçimi eklenmedi.
- Fiyatlar 4 ondalıktır. Ucuz elementte küçük bir işlem ya da tur fiyatı değiştirmeyebilir (0,009 KREDI'lik bakırda bir turun oynaması yuvarlanıp kaybolur); geçmiş satırı ve olay yine yazılır.
- İşlem işaretleri silinmez: tekrar koruması ve ticker hacmi onlara dayanır. Tablo sipariş sayısıyla büyür; hacim sorgusu indeks kullandığı için ticker bundan yavaşlamaz.
- CHECK kısıtları `NOT VALID`'dir: yeni ve değişen satırları denetler, eskileri denetlemez.
- Inventory veritabanı sıfırdan kurulursa sürümler geri gider ve kopya kendiliğinden düzelmez; "Stok kopyası" bölümündeki `UPDATE` gerekir.
- Bağlantı havuzu 30'dur, çünkü 100 bağlantılı tek PostgreSQL bütün servislere hizmet eder. Çok kopyayla çalışırken `Maximum Pool Size` küçültülmelidir.
- Elementin kategorisi kimlikle değil adıyla tutulur (ilk sürümden kalma); eşleştirme metinledir.

## Testler

Birim testler `deploy/tests/Element.Services.UnitTests/Element/` klasöründedir (148 test, Docker gerekmez):

- `ChemicalElementTests.cs`: alış yukarı, satış aşağı iter; derinlikten büyük işlem %3'te kalır; stok kopyası fiyat hareketini değiştirmez; başka elementin işlemi ya da stoğu reddedilir; anlamsız fiyat ya da stokla element kurulamaz. Tur: gürültü en çok %0,4, çapaya çekim iki yönde eşit, taban fiyata inen hareket yapılmaz. Stok: yeni sürüm alınır, eski yok sayılır, sürüm 0 yalnız hiç düzey almamış kopyayı değiştirir. s/p/d/f blokları ve helyum istisnası.
- `TradeTests.cs`: sembolün yazımı ve Türkçe sunucu kültürü, sembol olamayacak metin, gramsız işlem, işaretin iki türü ve ikinci kez fiyatlanamaması.
- `MarketMakerTests.cs`: bid/ask, spread'in varsayılanı ve üst sınırı, %3 tavan, taban fiyat, geçmiş yoksa `null` değişim.
- `StockCopyTests.cs`: düzeylerin doğru elemente gitmesi, sırasız gelen düzeylerden yenisinin kalması, rafın varsayılanı, eski raf okumasının yeni olayı geri almaması.
- `ElementAnalyticsTests.cs`: istatistik, süzme, sıralama, Türkçe karaktersiz arama, hiçbir adda bulunmayan metin, karşılaştırma, komşular, ilgili elementler.
- `MarketUseCaseTests.cs`: dört iş akışı, `Fakes.cs`'teki bellek içi piyasa ve elle ilerletilen saatle. Aynı işlem ikinci kez hiçbir şeyi değiştirmez; bir tur tek olaydır; raf, elementler kilitlenmeden önce okunur; inventory kapalıyken kopya olduğu gibi kalır.
- `QueryTests.cs`: ticker fiyatının paylaşılan görüntüden değil canlı satırdan gelmesi, panonun iki okumayı aynı anda istemesi, hareket edenler, karşılaştırma sırası, kategori ve sayfalama.
- `SharedValueTests.cs`: aynı anda gelenler tek okumayı bekler; süre dolunca yeniden okunur; hata saklanmaz; vazgeçen istek ötekilerin okumasını durdurmaz. Takılan okuma 5 saniyede bırakılır, bekleyenler 1 saniye sonra eski değeri alır; okumalar başarısızken kimse beklemez; bir dakikadan eski değer verilmez.
- `PriceStreamTests.cs`: akış karesinin alanları ve JSON'u; hub'ın dağıtımı, kesin sınırı ve yer boşaltması; geç gelen eski fiyatın gönderilmemesi; `ready`, `prices`, `ping` olayları.
- `EfElementRepositoryTests.cs`, `ElementDbContextTests.cs`: paylaşılan görüntü, günlük özet, pencerenin dakikası dakikasına 24 saat olması, hacme hangi işaretlerin girdiği; `Migrations_MatchTheModel`; çapa fiyatları ve tohum derinliği.
- `CatalogArchitectureTests.cs`: katmanların yönü.

Arama metninin sadeleşmesi ortak kitaplıkla birlikte `UnitTests/Shared/SearchTextTests.cs`'te sınanır.

Entegrasyon testleri `deploy/tests/Element.Services.IntegrationTests/` projesindeki yedi `Catalog*IntegrationTests.cs` dosyasıdır (74 test, `Category=Integration`, Docker gerekir):

- `CatalogHttpContractIntegrationTests.cs`: v1 yanıtlarının harfi harfine hali, durum kodları, `Cache-Control` ve sayfalama; yeniden düzenlemeden önce yazıldı ve eski kodda yeşildi. Türkçe sunucu kültüründe `I`, `IN` gibi semboller ve boş karakter ya da geçersiz Unicode içeren metin de burada denenir.
- `CatalogConcurrencyIntegrationTests.cs`: üst üste binen turlar, işlemler ve stok kopyaları; yarıda düşen tüketici; işlem dışında kilit isteyen kod; aynı anda gelen 300 ziyaretçi.
- `CatalogDatabaseRulesIntegrationTests.cs`: kuralı çiğneyen satırları veritabanının reddetmesi; `PriceAndStockRules` migration'ının bozuk satırlı bir veritabanında çalışması ve uzun bir okumanın arkasında ötekileri bekletmemesi; ticker hacminin indeks kullanması.
- `CatalogOutageIntegrationTests.cs`: tablo kilidiyle cevap vermez hale getirilen PostgreSQL. 60 ziyaretçi eski yanıtı alır, takılan sorgu sunucuda da iptal edilir, bir dakika sonra hata gelir, kilit kalkınca yeni fiyat görünür. Bu sırada gelen sipariş, satış ve stok düzeyi park edilmez, sonra işlenir; eksi stok taşıyan bir düzey 4 saniyeden kısa sürede park edilir.
- `CatalogOutboxIntegrationTests.cs`: 12 sipariş, her biri iki mesaj kimliğiyle; fiyat tam 12 kez oynar. Yeniden teslim, bayat inbox satırı, fiyat ile olayın birlikte onaylanması.
- `CatalogStockCopyIntegrationTests.cs`: duyurulan düzeyin satıra ve ticker'a ulaşması, geç gelen eski düzey, açılıştaki raf okuması, migration'ın tekrarı.
- `CatalogPriceStreamIntegrationTests.cs`: bir turun tek olay olması, akışın `ready` ile açılıp onaylanmış fiyatı göndermesi, dolu kopyanın `503` + `Retry-After` vermesi.

`SagaFlowIntegrationTests.cs` bu servisi gerçek order ve shipment servisleriyle birlikte çalıştırır; inventory ve wallet adına test cevap verir.

```bash
# Bu servisin birim testleri
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Element.Services.UnitTests.Element."

# Bu servisin entegrasyon testleri (Docker gerekir)
dotnet test deploy/tests/Element.Services.IntegrationTests/Element.Services.IntegrationTests.csproj --filter "FullyQualifiedName~IntegrationTests.Catalog"
```
