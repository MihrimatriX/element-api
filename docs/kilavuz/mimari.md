# Mimari kılavuzu

> Sistemin parçalarını, bir isteğin ve bir siparişin bu parçalardan nasıl geçtiğini ve bir parça bozulunca ne olduğunu anlatır. Koda dokunmadan önce okunacak sayfa budur.

| Özellik | Değer |
|---|---|
| Biçim | Mikroservis: bir site, bir API kapısı, dokuz iş servisi ve bir bildirim servisi |
| Dışarıya açık olan | Yalnız site ve API kapısı (gateway) |
| Servisler arası yol | Anında cevap gerekiyorsa HTTP, gerekmiyorsa RabbitMQ üzerinden olay |
| Veri | Servis başına ayrı PostgreSQL veritabanı; kimse başkasının tablosunu okumaz |
| Tutarlılık | Servisin içinde veritabanı işlemi, servisler arasında saga, outbox ve telafi |
| Kararlar | Gerekçeler `docs/adr` klasöründe, on bir kayıt |

## Bir bakışta

Repoda iki ürün vardır. **Atlas** element ve bileşik bilgisini gösterir ve açık bir API sunar; tek servisle (`science-service`) çalışır, veritabanı istemez. **Tam platform** buna hesap, piyasa, mağaza, cüzdan ve kargodan oluşan bir ticaret demosu ekler. Para birimi KREDI'dir ve gerçek değildir. Demo, dağıtık bir sistemin zor kısımlarını (yarıda kalan sipariş, iki kez gelen mesaj, kapanan servis) gerçek kodla göstermek için vardır.

```mermaid
flowchart LR
  client["Tarayıcı veya API istemcisi"]
  web["web-app · 6241"]
  gateway["gateway · 5000"]
  redis[("Redis")]
  rabbit{{"RabbitMQ"}}
  postgres[("PostgreSQL")]

  client -->|sayfa| web
  client -->|"/api/v1 · /api/v2"| gateway
  gateway -.->|anahtar kotası ve kaydı| redis
  identity -.->|iptal işareti| redis
  gateway --> science["science · 5009"]
  gateway --> identity["identity · 5001"]
  gateway --> catalog["catalog · 5002"]
  gateway --> compound["compound · 5007"]
  gateway --> order["order · 5003"]
  gateway --> wallet["wallet · 5005"]
  gateway --> inventory["inventory · 5008"]
  gateway --> shipment["shipment · 5004"]
  order <-->|saga olayları| rabbit
  rabbit <--> inventory
  rabbit <--> wallet
  rabbit <--> shipment
  rabbit <--> catalog
  rabbit --> notification["notification · 5006"]
  identity -->|hesap silme duyurusu| rabbit
  identity & catalog & compound & order & wallet & inventory & shipment --> postgres
```

Servisleri bölen soru "hangi kuralı kim korur?" sorusudur. Bakiyenin eksiye düşmemesi cüzdanın, aynı gramın iki kez satılmaması stoğun, siparişin adımlarını sırayla geçmesi sipariş servisinin işidir. Bir kuralın tek sahibi olduğu için onu bozmanın da tek yeri vardır.

| Servis | Koruduğu kural |
|---|---|
| [gateway](gateway.md) | Kimliği belli olmayan hiçbir istek içeri girmez |
| [identity](identity.md) | Hesaba, oturuma ve anahtara kimin girebileceği |
| [science](science.md) | Bilimsel kayıtlar tamdır; kimya hesapları atomu ve yükü korur |
| [catalog](catalog.md) | Bir alışveriş fiyatı yalnız bir kez oynatır |
| [compound](compound.md) | Satılan ürünler geçerlidir |
| [order](order.md) | Sipariş adımlarını sırayla geçer, yarıda kalan geri sarılır |
| [wallet](wallet.md) | Bakiye eksiye düşmez, bir sipariş bir kez ödenir ve en çok bir kez iade edilir |
| [inventory](inventory.md) | Olmayan stok satılmaz |
| [shipment](shipment.md) | Bir siparişin tek bir kargo kararı vardır |
| [notification](notification.md) | Bildirim yalnız izin verilen adrese gider |

## Bir isteğin yolu

Tarayıcı sayfayı web-app'ten alır, bütün API isteklerini ise tek kapıdan, gateway'den yapar.

1. İstek gateway'e gelir ve bir `X-Request-Id` alır. Bu numara her servisin günlüğünde durur; bir hatanın izi onunla sürülür.
2. Gateway hız sınırına bakar. Sınır dolduysa istek servislere hiç ulaşmaz, `429` döner.
3. Başka bir siteden gelen değişiklik isteği `403` alır.
4. Yol kimlik istiyorsa gateway API anahtarını ya da oturum çerezini doğrular. Anahtarı identity'ye sorar ve cevabı Redis'te 30 saniye hatırlar. Çerezdeki imzalı token'ı kendisi doğrular.
5. İstemcinin yazdığı kimlik başlıkları silinir. Yerine gateway'in doğruladığı kullanıcı numarası (`X-User-Id`) ve ortak iç anahtar (`INTERNAL_API_KEY`) konur. Servisler yalnız bu ikisine güvenir.
6. İstek yoluna göre doğru servise gider. `/api/v2/**` science-service'e, `/api/v1/**` altındaki her yol kendi servisine.

Servisler birbirine de aynı iç anahtarla sorar. Örneğin sipariş servisi fiyatı katalogdan, satılabilir gramı stoktan doğrudan alır; gateway'den geçmez.

## Veri kimde durur?

| Veri | Sahibi | Başka nerede bulunur? |
|---|---|---|
| Element ve bileşik kayıtları | science (imajdaki iki JSON dosyası) | Site, API'ye ulaşamazsa gösterdiği bir kopya taşır |
| Fiyat ve fiyat geçmişi | catalog | Yok |
| Stok | inventory | catalog'da ekranda göstermek için bir kopya; siparişte karar inventory'nindir ([ADR 0004](../adr/0004-stock-single-source.md)) |
| Bakiye, hareket defteri, sahip olunan gramlar | wallet | Yok |
| Sipariş ve hangi adımda olduğu | order | Yok |
| Kargo kaydı | shipment | Takip numarası siparişte de yazar |
| Hesap, oturum, API anahtarı, webhook adresi, öğrenme ilerlemesi | identity | Doğrulanan anahtarın özeti 30 saniye Redis'te |
| Mağaza ürünleri | compound | Yok |
| Oturum kapandı ve anahtar iptal edildi işaretleri, saniyelik kotalar | Redis | Yok; kaybolursa yeniden oluşur |

Her servisin kendi veritabanı kullanıcısı vardır ve başka veritabanına bağlanamaz. Bu kural sözde kalmaz: `deploy/scripts/test-db-roles.mjs` her kullanıcıyla öteki veritabanlarına girmeyi dener ve reddedilmesini bekler.

## Servisler nasıl konuşur?

**HTTP**, cevap o anda gerekiyorsa kullanılır: "altının fiyatı ne?", "bu anahtar kimin?". **Olay**, bir şey olup bittiyse ve başkalarının haberi olması gerekiyorsa kullanılır: "sipariş açıldı", "hesap silindi". Olayı yayınlayan kimin dinlediğini bilmez.

| Olay | Yayınlayan | Dinleyen ve yaptığı |
|---|---|---|
| `OrderSubmittedEvent` | order | inventory stoğu ayırır |
| `StockReservedEvent`, `StockReservationFailedEvent` | inventory | order ödeme ister ya da siparişi bitirir |
| `PaymentRequestedEvent` | order | wallet KREDI'yi çeker |
| `PaymentProcessedEvent`, `PaymentFailedEvent` | wallet | order kargo ister ya da siparişi bitirir |
| `ShipmentRequestedEvent` | order | shipment kargo kaydı açar |
| `ShipmentDispatchedEvent`, `ShipmentFailedEvent` | shipment | order siparişi tamamlar ya da bitirir |
| `AssetsCreditedEvent` | order | wallet alınan gramı hesaba yazar |
| `OrderCompletedEvent` | order | inventory stoğu kesin düşer, catalog fiyatı biraz yükseltir |
| `OrderStockReleaseEvent`, `PaymentRefundRequestedEvent` | order | inventory stoğu bırakır, wallet parayı iade eder (telafi) |
| `UpdateOrderStatusEvent` | order | notification müşterinin adresine bildirim yollar |
| `ElementSoldEvent` | wallet | inventory gramı stoğa ekler, catalog fiyatı biraz düşürür |
| `StockLevelsChangedEvent` | inventory | catalog stok kopyasını tazeler |
| `ElementPricesChangedEvent` | catalog | catalog canlı akışa, notification webhook'lara yazar |
| `UserDeletedEvent` | identity | order, wallet ve shipment o kullanıcının verisini siler |

Bir mesaj kaybolabilir ya da iki kez gelebilir. İkisine karşı da birer kalıp vardır:

- **Outbox (giden kutusu).** Servis olayı doğrudan yayınlamaz. Önce kendi veritabanına, iş verisiyle aynı işlemde yazar; ayrı bir döngü oradan RabbitMQ'ya taşır. Böylece "para çekildi ama haberi gitmedi" durumu oluşamaz: ya ikisi de yazılır ya hiçbiri.
- **Tekrara dayanıklılık.** Dinleyen servis işlediği mesajın numarasını kaydeder. Aynı mesaj ikinci kez gelirse bir şey yapmaz. Para ve stokta buna ek olarak sipariş başına tekillik kuralı vardır; farklı numarayla gelen aynı istek de ikinci kez işlemez.

İşlenemeyen mesaj sessizce kaybolmaz. Birkaç denemeden sonra adı `_failed` ya da `_error` ile biten bir kuyruğa ayrılır ve `GET /api/v1/status/messages` bunu haber verir. Neden veritabanı kesintisiyse mesaj ayrılmaz, kendi kuyruğunda bekler.

## Sipariş saga'sı

Saga, birden çok servise yayılan bir işi adım adım yürüten ve bir adım tutmazsa öncekileri geri saran akıştır. Burada yöneticisi order-service'tir. Parayı ve stoğu kendisi tutmaz, sırayı bilir.

1. Tarayıcı `POST /api/v1/orders` isteğini gateway'e yollar. Gateway kullanıcıyı doğrulayıp order-service'e iletir.
2. order-service isteği denetler. Katalogdan anlık alış fiyatını, stoktan satılabilir gramı, bileşikse compound'dan fiyat çarpanını alır. 50.000 KREDI'lik üst sınıra ve cüzdan bakiyesine bakar.
3. Sipariş, saga satırı ve ilk olaylar tek bir veritabanı işleminde yazılır. İstemci hemen `202 Accepted` alır. Durum: **Submitted**.
4. `OrderSubmittedEvent` çıkar. inventory stoğu ayırır ve `StockReservedEvent` gönderir. Durum: **StockReserved**.
5. order-service `PaymentRequestedEvent` yayınlar. wallet tutarı bakiyeden düşer ve `PaymentProcessedEvent` gönderir. Durum: **Shipping**.
6. order-service `ShipmentRequestedEvent` yayınlar. shipment sahte bir kargo kaydı açar, takip numarası üretir ve `ShipmentDispatchedEvent` gönderir.
7. Durum: **Completed**. `AssetsCreditedEvent` ile wallet gramları kullanıcının varlıklarına ekler, `OrderCompletedEvent` ile inventory ayrılan stoğu kesinleştirir ve catalog fiyatı biraz yukarı iter.
8. Her durum değişikliğinde `UpdateOrderStatusEvent` çıkar; notification müşterinin kayıtlı adresine imzalı `order.updated` bildirimi gönderir.

Bir adım başarısız olursa (stok yetmez, bakiye yetmez, kargo reddeder) ya da müşteri kargodan önce vazgeçerse durum **Failed** olur ve iki telafi olayı çıkar: stoğu bırak, çekildiyse parayı geri ver.

Hiçbir sipariş sonsuza dek beklemez. Submitted ve StockReserved durumunda 120 saniye, Shipping durumunda 180 saniye geçen sipariş Failed olur ve geri sarılır. Failed bir siparişe geç gelen iyi haber onu yeniden açmaz; yalnız telafi yeniden istenir. Bu yüzden müşteri ya gramı alır ya parasını geri alır, ikisi birden ya da hiçbiri olmaz.

## Hesap silinince

Hesap silme de bir olaydır, çünkü kullanıcının verisi dört servise dağılmıştır. identity hesabı siler ve `UserDeletedEvent` yayınlar. wallet cüzdanı ve defteri, shipment kargo kayıtlarını, order siparişleri siler. order bitmemiş siparişi önce durdurur.

Yaklaşık yarım saat sonra aynı duyuru bir kez daha yapılır. İkincisi, silme anında yolda olan bir siparişin sonradan yazdıklarını temizler ([ADR 0006](../adr/0006-account-deletion-reaches-every-service.md), [ADR 0008](../adr/0008-order-cancellation-is-a-failed-order.md)).

## Bir parça kapanırsa

Genel kural: **okunabilen okunur, yapılamayan iş "biraz sonra yeniden dene" der, hiçbir mesaj kaybolmaz.** Geçici bir kesintide servisler `503` ve `Retry-After` başlığı döner. `400` ise isteğin yanlış olduğunu söyler; yeniden göndermek işe yaramaz.

| Kapanan parça | Çalışmaya devam eden | Yanıt veremeyen ya da bekleyen |
|---|---|---|
| science | Giriş, fiyat, cüzdan, sipariş. Site element sayfalarını kendi içindeki kopyadan gösterir. | `/api/v2` `502` |
| identity | Açık oturumlar ve son 30 saniyede kullanılmış anahtarlar | Giriş ve hesap işlemleri `502`, tanınmayan anahtar `503` |
| catalog | Bilimsel veri, cüzdan, sipariş listesi, stok | Fiyat `502`; yeni sipariş ve satış `503`, çünkü ikisi de o anki fiyatı ister |
| compound | Saf element siparişi, geri kalan her şey | Ürün listesi `502`, bileşik siparişi `503` |
| inventory | Fiyat, cüzdan, sipariş listesi | Stok `502`, yeni sipariş `503`. Stok bekleyen sipariş 120 saniye sonra kapanır. |
| wallet | Fiyat, sipariş listesi. Yeni sipariş 5 saniye gecikmeyle alınır. | Cüzdan ve satış `502`. Ödeme bekleyen sipariş 120 saniye sonra kapanır, stok geri döner; sonradan çekilen para iade edilir. |
| shipment | Her şey; yeni sipariş de alınır | Kargo adımı bekler. 180 saniyeyi geçen sipariş kapanır ve para iade edilir. |
| notification | Her şey | Webhook bildirimleri kuyrukta bekler, `/api/v1/status/messages` `502` |
| order | Fiyat, cüzdan, satış, bilimsel veri | Siparişler `502`; yarım kalan siparişler servis dönünce sürer |
| RabbitMQ | Bütün okumalar, giriş, satış. Yeni sipariş alınır. | Siparişin sonraki adımları bekler, bağlantı dönünce sürer. Süresi bu arada işlemez. |
| Redis | Herkese açık uçlar ve giriş | Anahtar ya da oturum isteyen her yol `503`: hız sınırı sayılamadan kimse içeri alınmaz |
| PostgreSQL | `/api/v2`, ürün listesi ve site | Geri kalan her şey `503` |
| gateway | Site açılır ve element sayfalarını gösterir | API'ye ulaşılamaz; yayında Caddy onun yerine `502` verir |

`502` ve `503` yanıtlarının hepsi `Retry-After: 5` taşır ve en geç 6 saniyede gelir. Tablo, her parça tek tek durdurularak ölçüldü. Bir parça durmayıp donarsa bağlantıları açık kalır ve bunu anlamak daha uzun sürer: donan PostgreSQL'de yanıt en geç 10 saniyede, donan bir serviste gateway'in o servise tanıdığı sürede (30, catalog için 60 saniye) gelir. Donan RabbitMQ kalp atışından anlaşılır ve bağlantı yeniden kurulur.

Bir servis yeniden başladığında elle bir şey yapmak gerekmez: bağlantılar kendiliğinden kurulur, kuyrukta bekleyen mesajlar işlenir.

## Güvenlik

- **Site oturumu** iki `httpOnly` çerezdedir; sayfadaki betik onları okuyamaz. Erişim token'ı 15 dakikada bir yenilenir. Çalınıp yeniden kullanılan bir yenileme çerezi oturumu kapatır ([ADR 0009](../adr/0009-web-session-in-httponly-cookies.md)).
- **API anahtarı** veritabanında yalnız özet olarak durur ve bir kez gösterilir. İptal bir sonraki istekte geçerlidir ([ADR 0007](../adr/0007-api-key-cache-with-revoked-mark.md)).
- **Şifre denemesi**: 5 hatadan sonra hesap 15 dakika kilitlenir. Bilinmeyen adres ile yanlış şifre aynı cevabı alır.
- **İç uçlar** ortak anahtar ister ve gateway'de yolu yoktur. Bütün portlar yalnız `127.0.0.1`'e bağlıdır; sunucuda dışarıya yalnız Caddy açılır.
- **Webhook adresleri** yalnız herkese açık HTTPS sunucuları olabilir. İç ağdaki bir adrese çözülen isim bağlantı kurulurken reddedilir.
- **Üretimde** servisler örnek ya da kısa sırlarla açılmaz.

## Bir servisin içi

Klasörler içeriye doğru bağımlıdır; dıştaki içtekini bilir, tersi olmaz.

| Katman | İçinde ne var | Neyi bilmez |
|---|---|---|
| Alan (domain) | Kurallar: `Wallet`, `Order`, `StockItem`, para ve gram türleri | Veritabanı, HTTP, kuyruk |
| Uygulama (application) | Kullanım durumu başına bir metot; dış dünyanın arayüzleri (port) | Hangi veritabanı ya da çatı kullanıldığı |
| Adaptörler | HTTP uçları, kuyruk dinleyicileri, SQL | Başka bir adaptörün içi |

Bir kullanım durumu tek bir veritabanı işlemidir ve içinde ağ çağrısı yapılmaz. Bakmadan önce satır kilitlenir. Kuralı kod korur, veritabanı kısıtı (`CHECK`, `UNIQUE`) ikinci kez korur. Para ve gram ondalık sayıdır, `double` hiç kullanılmaz.

Değişmeyen veriyle çalışan servislerde (science, compound, gateway) bu katmanlar yoktur; korunacak durum olmayınca katman yalnız dosya kalabalığı olurdu. Hangi serviste neyin neden seçildiği o servisin sayfasındaki "Tasarım ilkeleri" bölümündedir; ortak kural [ADR 0011](../adr/0011-engineering-standard.md).

## Kurulum biçimleri

| Biçim | Ne çalışır | Nasıl açılır |
|---|---|---|
| Bağımsız atlas | Tek konteyner: science-service, site ve v2 birlikte | `docker-compose.science.yml` ya da `present-local.ps1` |
| Tam platform | On bir servis, site, PostgreSQL, Redis, RabbitMQ | `docker-compose.yml` ya da `present-platform.ps1` |
| Sunucu | Aynı platform; önünde HTTPS sertifikasını kendi alan Caddy, bütün iç portlar kapalı | `docker-compose.public.yml` eklenir; `docs/PUBLIC-HOST.md` |

Üçünde de aynı imajlar ve aynı kod çalışır. Ayrıntı: [altyapı sayfası](altyapi.md).

## Sınırlar

- Tek makine için kurulmuştur. PostgreSQL, Redis ve RabbitMQ birer tanedir; yedeklenirler ama eşleri yoktur.
- Compose dosyası servis başına bir kopya açar. İkinci kopya işi güvenle paylaşır, çünkü satırlar kilitlenir ve tekrarlar elenir: sipariş, cüzdan, stok, kargo, katalog ve bildirim ikişer kopyayla çalışırken beşi 90 siparişin ortasında aniden öldürüldü; para, gram, stok ve kargo yine tuttu. Kalıcı olarak ikinci kopya açacaksan PostgreSQL'in 100 bağlantısını kopyalara göre yeniden paylaştır (`docker-compose.yml` içindeki not).
- Ölçüm toplayan bir izleme yığını bilerek yoktur; elde sağlık uçları ve yapılandırılmış günlükler vardır ([ADR 0001](../adr/0001-observability-metrics.md)).
- Webhook teslimatının geçmişi tutulmaz. Alıcı uzun süre kapalı kalırsa o bildirimi kaçırır; doğrusu `GET /api/v1/orders/{id}` ile sormaktır.

## Neden böyle?

Her büyük kararın kısa bir kaydı vardır: ne seçildi, neden, hangi seçenekler elendi. Dizin `docs/README.md` içindedir. Kullanılan araçların gerekçesi [teknoloji kılavuzunda](teknoloji.md), sistemi kullanmak [kullanım kılavuzundadır](kullanim.md).
