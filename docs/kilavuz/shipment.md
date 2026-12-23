# Kargo servisi (shipment-service)

> Ödemesi alınan siparişe sahte bir kargo kaydı açar, takip numarası üretir ve sonucu sipariş akışına geri bildirir.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10, ASP.NET Core, EF Core (Npgsql), MassTransit + RabbitMQ |
| Port | `127.0.0.1:5004` (Docker Compose, yalnız bu makineden; konteyner içi `8080`) · yerel `dotnet run`: `5155` |
| Klasör | `shipment-service/` (üç proje: `Core` kurallar ve iş akışı, `Infrastructure` veritabanı ve kuyruklar, `API` REST ve başlangıç) |
| Veri | PostgreSQL `element_shipment_db`: `Shipments` (`OrderId` ve `TrackingNumber` üzerinde unique index, durum, miktar ve sonuç CHECK kısıtları) ve MassTransit `InboxState` / `OutboxMessage` / `OutboxState` tabloları |
| Mesajlaşma | yayınlar: ShipmentDispatchedEvent, ShipmentFailedEvent · dinler: ShipmentRequestedEvent, UserDeletedEvent |

## Ne işe yarar?

Sipariş akışının (order-service saga) son adımıdır. Stok ayrılıp KREDI çekildikten sonra order-service `ShipmentRequestedEvent` yayınlar. Bu servis olayı `shipment-requested-queue` kuyruğundan alır, siparişin kargosunu açar ve `TRK-0123456789ABCDEF` biçiminde (`TRK-` + 16 büyük harf hex, 64 bit rastgele; tahmin edilemez) bir takip numarası üretir. Ardından `ShipmentDispatchedEvent` yayınlar; saga bu yanıtla siparişi Completed durumuna taşır.

İsteğe bağlı bir "taşıyıcı limiti" vardır. `Shipment:FailQuantityGte` sıfırdan büyükse ve sipariş miktarı (gram) bu değere eşit ya da büyükse kargo `Failed` olarak yazılır ve `ShipmentFailedEvent` yayınlanır. Varsayılan değer `0` olduğu için limit kapalıdır. Bu ayar hata senaryolarını denemek içindir.

Taşıyıcı bir sipariş hakkında bir kez karar verir (`OrderShipment.Open`): kargo ya gönderilmiştir (takip numarası ve gönderim zamanı vardır) ya da reddedilmiştir (ikisi de yoktur). Karar sonradan değişmez. Aynı sipariş için istek yeniden gelirse yeni kargo açılmaz, kayıtlı sonuç (aynı takip numarası ya da "Shipment previously failed") yeniden yayınlanır. Bunun yeniden teslimde, eşzamanlı kopyada ve çökmede nasıl korunduğu [Tasarım ilkeleri](shipment.md#tasarım-ilkeleri) bölümünde anlatılır.

İstek ödenmiş bir siparişi anlatmıyorsa (müşteri kimliği GUID değil, miktar sıfır ya da eksi, simge boş) kargo açılmaz: böyle bir istek beş saniye sonra da geçerli olmayacağı için yeniden denenmez, mesaj hemen `shipment-requested-queue_error` kuyruğuna bırakılır ve orada bir insanı bekler. Saga yanıt alamadığı için kendi süresi dolunca siparişi iptal edip KREDI'yi iade eder. Kontrol yalnız yeni kargo açılırken yapılır: siparişin kargosu zaten varsa istek ne taşırsa taşısın kayıtlı karar yayınlanır.

PostgreSQL'e ulaşılamıyorsa mesajda bir sorun yoktur, bu yüzden mesaj park edilmez. 5 saniye arayla 3 deneme de veritabanı yüzünden başarısız olursa mesaj kendi kuyruğuna döner ve veritabanı cevap verene kadar bu tekrarlanır (`shared-lib/Messaging/DatabaseOutageRequeue.cs`, catalog-service ile ortak; wallet-service de aynı ayrımı yapar). Park edilseydi ödenmiş bir sipariş ya da silinen bir hesabın verisi, biri fark edip mesajı elle taşıyana kadar beklerdi.

REST tarafı yalnız okur: kayıtları arar, tek kaydı getirir ve takip numarasıyla sorgular. Her uç `INTERNAL_API_KEY` başlığı ister. Anahtar yoksa, yanlışsa ya da serviste hiç tanımlanmamışsa 401 döner. Gateway bunlardan yalnız takip sorgusunu dışarı açar. Müşterinin `X-API-Key` anahtarını doğrular, `X-User-Id` ve `INTERNAL_API_KEY` başlıklarını kendisi yazar.

Hesap silinince kargo kayıtları da gider. identity-service silmeyi `UserDeletedEvent` ile duyurur; bu servis olayı `shipment-user-deleted` kuyruğundan alır ve o müşterinin bütün kayıtlarını siler. Duyuru iki kez gelir (silme anında ve yaklaşık yarım saat sonra), çünkü silme sırasında süren bir sipariş kaydını ilk duyurudan sonra açmış olabilir. Gerekçe: [ADR 0006](../adr/0006-account-deletion-reaches-every-service.md).

Bu servis gerçek bir kargo firmasıyla konuşmaz ve adrese bir şey göndermez. Ödeme almaz (wallet-service), stok düşmez (inventory-service), bildirim göndermez (notification-service).

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/api/v1/shipments` | `INTERNAL_API_KEY` başlığı (gateway yayınlamaz) | `orderId`, `tracking`, `status`, `q`, `page`, `pageSize` ile kayıtları arar; en yeniden eskiye, sayfalı `{ count, page, pageSize, results }` döner. `page` 1'den küçükse 1, `pageSize` 1 ile 100 arasında değilse 20 kullanılır; son sayfanın ötesi boş sayfadır. Anahtar yoksa/yanlışsa 401. |
| GET | `/api/v1/shipments/{id}` | `INTERNAL_API_KEY` başlığı (gateway yayınlamaz) | GUID ile tek kaydı döner; yoksa 404, anahtar yoksa/yanlışsa 401. |
| GET | `/api/v1/shipments/track/{trackingNumber}` | API anahtarı (gateway `X-API-Key` doğrular, `X-User-Id` ve `INTERNAL_API_KEY` ekler) | Kaydı takip numarası ve sahibi birlikte arayarak bulur; yalnız sahibine döner. `X-User-Id` GUID değilse, numara bilinmiyorsa veya başkasınınsa aynı 404. Anahtar yoksa/yanlışsa 401. |
| GET | `/` | Herkese açık | `/info` adresine yönlendirir. |
| GET | `/info` | Herkese açık | Servis adı, sürümü, ortamı ve `shipments` bağlantısını döner. |
| GET | `/health/live` | Herkese açık | Süreç ayakta mı (bağımlılık kontrolü yok). |
| GET | `/health/ready` | Herkese açık | PostgreSQL erişilebilir mi ve MassTransit'in `masstransit-bus` kontrolü (alıcı uçlar RabbitMQ'ya bağlı mı; bağlanana kadar 503). |
| GET | `/health` | Herkese açık | `/health/ready` ile aynı. |

Bir kargo kaydının JSON'u: `id`, `orderId`, `customerId`, `elementSymbol`, `quantity` (gram), `status` (`Shipped` / `Failed`), `trackingNumber`, `createdAt`, `dispatchedAt`, `isShipped` (`status` `Shipped` ise true; saklanmaz, hesaplanır). Üç uç da aynı biçimi döner, arama sonuçlarının satırları da öyle; sözleşme `ShipmentView` türüdür. Reddedilen kargoda `trackingNumber` ve `dispatchedAt` `null` olur.

## Mesajlar

| Yön | Olay | Ne zaman | Ne yapar |
|---|---|---|---|
| Dinler | `ShipmentRequestedEvent` | Order saga ödemeyi aldıktan sonra (`shipment-requested-queue`; hata olursa 5 sn arayla 3 yeniden deneme, sonra `shipment-requested-queue_error`; geçersiz istek hemen oraya; veritabanı kapalıysa kuyrukta kalır) | Siparişin kargosunu açar veya kayıtlı sonucu tekrar yayınlar. |
| Dinler | `UserDeletedEvent` | identity-service bir hesabı sildiğinde ve yaklaşık yarım saat sonra bir kez daha (`shipment-user-deleted`; hata olursa 5 sn arayla 3 yeniden deneme, sonra `shipment-user-deleted_error`; veritabanı kapalıysa kuyrukta kalır) | O müşterinin kargo kayıtlarını siler. |
| Yayınlar | `ShipmentDispatchedEvent` | Siparişin kargosu `Shipped` ise: yeni açıldığında ve istek her tekrarlandığında (outbox'tan, işlem onaylandıktan sonra; zarf `messageId` / `messageType[0]` aynı kalır) | Saga'ya takip numarasını iletir; sipariş Completed olur. |
| Yayınlar | `ShipmentFailedEvent` | Siparişin kargosu `Failed` ise: taşıyıcı limiti aşıldığında (nedeni limittir) ve istek tekrarlandığında (neden "Shipment previously failed") | Saga'ya hata nedenini iletir; sipariş Failed olur. |

## Kod haritası

`Data/Migrations/` klasörü burada fonksiyon fonksiyon listelenmez. İçinde `InitialCreate`, `AddShipmentIndexes`, `AddMassTransitOutbox`, `InboxStateXminConcurrencyToken`, `ShipmentInvariants` ve model anlık görüntüsü vardır.

- `AddShipmentIndexes` önce aynı siparişe ait yinelenen satırlardan en eskisini bırakıp diğerlerini siler, sonra `OrderId` için unique ve `TrackingNumber` için normal index ekler.
- `AddMassTransitOutbox` inbox/outbox tablolarını ve indekslerini `IF NOT EXISTS` ile, iki CHECK kısıtını yalnız yoksa ve `NOT VALID` olarak ekler.
- `InboxStateXminConcurrencyToken` yalnız modeli günceller: `xmin` her satırda zaten bulunan bir sistem sütunudur, çalıştırılacak SQL yoktur.
- `ShipmentInvariants` alan kurallarını tabloya yazar: miktar sıfırdan büyüktür; takip numarası ve gönderim zamanı yalnız ve her zaman `Shipped` satırında vardır (ikisi de `NOT VALID`, eski satırlar denetlenmez); takip numarası tektir. Tabloda yinelenen numara varsa index unique yapılmaz, veritabanı uyarı loglar ve servis yine açılır. Tablo kilidini 2 saniyede alamazsa vazgeçer ve açılış yeniden dener; böylece uzun bir okumanın arkasında diğer okurlar beklemez.

Hepsi elle yazılmıştır ve var olan bir veritabanında çalışır. Model anlık görüntüsünün modelle uyumunu `Migrations_MatchTheModel`, eski bir veritabanının yükseltilmesini `ExistingDatabase_IsUpgraded_WhateverItHolds` testi denetler.

### `shipment-service/Element.Services.Shipment.Core/Domain/OrderShipment.cs`
Bir siparişin kargosu: servisin kök nesnesi (aggregate).

| Fonksiyon | Ne yapar |
|---|---|
| `Open(order, limit, now)` | Kargoyu açar ve kararı verir: limit siparişi reddediyorsa nedenli `Failed`, etmiyorsa yeni takip numarası ve `now` ile `Shipped`. Yeni kargonun tek yolu budur. |
| `Id` / `Order` / `OpenedAt` / `Outcome` | Kimlik, sipariş, açılış anı ve sonuç; yalnız okunur. |

### `shipment-service/Element.Services.Shipment.Core/Domain/ShipmentOutcome.cs`
Taşıyıcının verebileceği iki karar; başka alt türü olamaz (kurucu metot özeldir).

| Fonksiyon | Ne yapar |
|---|---|
| `Shipped(TrackingNumber, DispatchedAt)` | Sipariş yola çıktı. `Name` = `Shipped`. |
| `Failed(Reason)` | Taşıyıcı reddetti; neden müşteriye söylenen metindir. `Name` = `Failed`. |
| `Failed.Earlier` | Tekrarlanan isteğin aldığı neden ("Shipment previously failed"): ilk neden saklanmaz. |
| `Match(shipped, failed)` | İki kararı da işletir; çağıran birini unutamaz. |
| `Status` | Kararın saklanan ve API'nin döndüğü tek kelimelik adı. |

### `shipment-service/Element.Services.Shipment.Core/Domain/PaidOrder.cs`
Taşıyıcıya verilen, ödemesi alınmış sipariş (değer nesnesi).

| Fonksiyon | Ne yapar |
|---|---|
| `PaidOrder(id, customerId, elementSymbol, grams)` | Sipariş kimliği, sahibi, simgesi ve sıfırdan büyük gramı yoksa `ArgumentException` fırlatır; yani geçersiz bir sipariş nesnesi var olamaz. |

### `shipment-service/Element.Services.Shipment.Core/Domain/TrackingNumber.cs`
Müşterinin kargoyu izlediği numara (değer nesnesi).

| Fonksiyon | Ne yapar |
|---|---|
| `Generate()` | 8 kriptografik rastgele bayttan `TRK-` + 16 büyük harf hex üretir. |
| `Issued(value)` | Daha önce verilmiş numarayı olduğu gibi alır; biçim ileride değişse de eskiler geçerli kalır. |

### `shipment-service/Element.Services.Shipment.Core/Domain/CarrierLimit.cs`
Taşıyıcının siparişi reddettiği ağırlık.

| Fonksiyon | Ne yapar |
|---|---|
| `Refuses(order)` | Limit sıfırdan büyükse ve gram limite eşit ya da büyükse true. |

### `shipment-service/Element.Services.Shipment.Core/Application/ShipmentService.cs`
Sipariş gönderme iş akışı.

| Fonksiyon | Ne yapar |
|---|---|
| `ShipmentService(shipments, carrierLimit, clock)` | Kargo deposunu (port), limiti ve saati alır. |
| `ShipAsync(request, ct)` | Sipariş hakkında karar varsa onu döner, yoksa isteği `PaidOrder`'a çevirir, `OrderShipment.Open` ile açıp saklar ve kararı döner. |

### `shipment-service/Element.Services.Shipment.Core/Application/ShipmentRequest.cs`
Saga'nın isteği, geldiği gibi. Yalnız yeni kargo açılacaksa denetlenir.

| Fonksiyon | Ne yapar |
|---|---|
| `ToPaidOrder()` | İçindeki siparişi verir; metin müşteri kimliği hesap kimliği (GUID) değilse ya da gram, simge eksikse `ArgumentException` fırlatır. |

### `shipment-service/Element.Services.Shipment.Core/Application/IShipmentRepository.cs`
Yazma tarafının portu.

| Fonksiyon | Ne yapar |
|---|---|
| `FindOutcomeAsync(orderId, ct)` | Sipariş hakkında verilmiş karar ya da `null`. Yalnız karar: eski sürümün yazdığı satırdaki sipariş bugün açılamayacak olsa da kararı geçerlidir. |
| `AddAsync(shipment, ct)` | Yeni kargoyu saklar; siparişin kargosu ya da takip numarası zaten varsa hata fırlatır. |
| `DeleteForCustomerAsync(customerId, ct)` | Bir hesabın bütün kargolarını siler, sayısını döner. |

### `shipment-service/Element.Services.Shipment.Core/Application/IShipmentQueries.cs`
Okuma tarafının portu ve cevap biçimleri. Aggregate kurmaz: okumak karar vermek değildir ve eski sürümün yazdığı satır da gösterilebilmelidir.

| Fonksiyon | Ne yapar |
|---|---|
| `SearchAsync(search, ct)` | Aramanın bir sayfası. |
| `FindAsync(id, ct)` | Kimliğiyle tek kargo ya da `null`. |
| `FindOwnAsync(trackingNumber, customerId, ct)` | Numara bu müşterininse kargo; bilinmeyen ve başkasına ait numarada aynı `null`. |
| `ShipmentView` / `ShipmentPage` | API'nin döndüğü JSON'un sözleşmesi: alan adları ve sırası burada belirlenir. |

### `shipment-service/Element.Services.Shipment.Core/Application/ShipmentSearch.cs`
Arama isteği; kendini geçerli hale getirir.

| Fonksiyon | Ne yapar |
|---|---|
| `ShipmentSearch(orderId, trackingNumber, status, text, page, pageSize)` | Boş süzgeci yok sayar, `page` < 1 ise 1, `pageSize` 1–100 dışındaysa 20 yapar. |
| `Offset` | Atlanacak satır sayısı; çok uzak bir sayfada `int` sınırında durur (taşıp eksiye dönmez). |

### `shipment-service/Element.Services.Shipment.Infrastructure/Consumers/ShipmentRequestedConsumer.cs`
Saga'nın isteğini iş akışına çevirir ve kararı yayınlar.

| Fonksiyon | Ne yapar |
|---|---|
| `QueueName` | Kuyruğun adı (`shipment-requested-queue`). Değişirse yükseltme sırasında bekleyen istekler eski kuyrukta kalır; testle sabitlenmiştir. |
| `Consume(context)` | Mesajı `ShipmentRequest`'e çevirir, `ShipAsync`'i çağırır, karara göre `ShipmentDispatchedEvent` ya da `ShipmentFailedEvent` yayınlar. |

### `shipment-service/Element.Services.Shipment.Infrastructure/Consumers/UserDeletedConsumer.cs`
Silinen hesabın kargolarını kaldırır; kuyruk adı `QueueName` sabitidir (`shipment-user-deleted`).

| Fonksiyon | Ne yapar |
|---|---|
| `Consume(context)` | `DeleteForCustomerAsync`'i çağırır ve silinen kayıt sayısını loglar; kimliği loglamaz, çünkü unutulması istenen odur. |

### `shipment-service/Element.Services.Shipment.Infrastructure/Data/EfShipmentRepository.cs`
`IShipmentRepository`'nin PostgreSQL uyarlaması; aggregate'i satıra çevirir.

| Fonksiyon | Ne yapar |
|---|---|
| `FindOutcomeAsync(orderId, ct)` | Satırı izlemeden okur ve `Status` sütunundan kararı çıkarır. Aggregate kurmaz. |
| `AddAsync(shipment, ct)` | Satırı ekler; unique index ihlali `DbUpdateException` olarak çıkar. |
| `DeleteForCustomerAsync(customerId, ct)` | Tek `DELETE` cümlesi çalıştırır (kimliğin harf büyüklüğüne bakmaz); aynı anda çalışan ikinci bir silme hata üretmez. |
| `ToRow(shipment)` | Aggregate → satır. |

### `shipment-service/Element.Services.Shipment.Infrastructure/Data/EfShipmentQueries.cs`
`IShipmentQueries`'in PostgreSQL uyarlaması.

| Fonksiyon | Ne yapar |
|---|---|
| `SearchAsync(search, ct)` | Süzgeçleri uygular, sayar, `CreatedAt` azalan ve eşitlikte `Id` sırasıyla sayfayı okur; böylece bir satır sayfalar arasında yer değiştirmez. |
| `FindAsync(id, ct)` / `FindOwnAsync(trackingNumber, customerId, ct)` | Tek satır; ikincisi sahibi de sorguya katar. |

### `shipment-service/Element.Services.Shipment.Infrastructure/Data/ShipmentDbContext.cs`
EF Core veritabanı bağlamı.

| Fonksiyon | Ne yapar |
|---|---|
| `Shipments` | `Shipments` tablosu. |
| `OnModelCreating(modelBuilder)` | `Id` birincil anahtarını, `OrderId` ve `TrackingNumber` için unique indexleri ve MassTransit inbox/outbox tablolarını tanımlar. Npgsql'de `InboxState` satırına eşzamanlılık belirteci olarak `xmin` sistem sütununu bağlar: MassTransit'in kendi `RowVersion` sütunu PostgreSQL'de hiç değişmediği için, ilk teslimle çakışan bir yeniden teslim fark edilmiyor ve tüketici iki kez çalışıyordu. |

### `shipment-service/Element.Services.Shipment.Infrastructure/Entities/ShipmentRecord.cs`
`Shipments` tablosunun bir satırı. Kuralı yoktur; yalnız `EfShipmentRepository` yazar.

### `shipment-service/Element.Services.Shipment.API/Program.cs`
Servisi ayağa kaldıran başlangıç kodu.

| Fonksiyon | Ne yapar |
|---|---|
| Üst düzey başlangıç kodu | Serilog konsol logunu açar, `ShipmentDbContext`'i Npgsql ile, taşıyıcı limitini, portların uyarlamalarını ve `ShipmentService`'i kaydeder. MassTransit EF Core outbox'ını Postgres kilitleriyle, `ReadCommitted` yalıtımla ve 1 sn sorgu aralığıyla açar. `ShipmentRequestedConsumer`'ı inbox/outbox süzgeciyle, `UserDeletedConsumer`'ı inbox'sız bağlar (ikisi de 5 sn arayla 3 yeniden deneme, her deneme yeni bir işlem; `ArgumentException` yeniden denenmez; veritabanı kapalıyken mesaj kuyrukta kalır). PostgreSQL sağlık kontrolünü ekler, controller'ları ve `/info` + `/health` uçlarını haritalar. Migration'ları `try` içinde uygular: veritabanı hiç açılmazsa `Fatal` loglar ve çıkış kodu 1 ile kapanır (restart politikası devralır). |

### `shipment-service/Element.Services.Shipment.API/ShipmentHttpApi.cs`
REST katmanının kaydı.

| Fonksiyon | Ne yapar |
|---|---|
| `AddShipmentHttpApi(services)` | Controller'ları anahtar kontrolüyle birlikte kaydeder; biri olmadan öteki kurulamaz. |

### `shipment-service/Element.Services.Shipment.API/Security/InternalKeyFilter.cs`
Servisler arası anahtarı denetleyen tek yer; bütün controller'lara uygulanır, yani yeni bir uç da kapalı doğar.

| Fonksiyon | Ne yapar |
|---|---|
| `OnAuthorization(context)` | Anahtar geçerli değilse isteği 401 ile bitirir; parametreler daha bağlanmamıştır. |
| `IsInternalKey(presented)` | Başlığı yapılandırmadakiyle sabit zamanlı karşılaştırır; yapılandırmada anahtar yoksa her zaman false. |

### `shipment-service/Element.Services.Shipment.API/Controllers/ShipmentsController.cs`
Yalnız iç ağa açık okuma API'si. Yalnız `IShipmentQueries`'i tanır.

| Fonksiyon | Ne yapar |
|---|---|
| `Search(orderId, tracking, status, q, page, pageSize, ct)` | Sorgu parametrelerini `ShipmentSearch`'e çevirir, sayfayı döner. |
| `GetById(id, ct)` | Kaydı döner, yoksa 404. |
| `Track(trackingNumber, ct)` | `X-User-Id` GUID değilse 404; değilse kaydı sahibiyle birlikte arar. |

### `shipment-service/Element.Services.Shipment.API/ShipmentApiMarker.cs`
Entegrasyon testlerinin `WebApplicationFactory<ShipmentApiMarker>` ile bu API'yi başlatabilmesi için boş işaret sınıfı.

### `shipment-service/Element.Services.Shipment.API/appsettings.json`
Yalnızca log seviyelerini ve `AllowedHosts` değerini tutar; `appsettings.Development.json` aynı log ayarlarına ek olarak geliştirme `INTERNAL_API_KEY` değerini (`<yerel-varsayılan>`) içerir.

### `shipment-service/Element.Services.Shipment.API/Properties/launchSettings.json`
Yerel çalıştırma profilleri: `http://localhost:5155` ve `https://localhost:7090`, ortam `Development`.

### `shipment-service/Dockerfile`
Önce yalnız proje dosyalarıyla `restore`, sonra kaynakla tek adımda `publish` yapar; `aspnet:10.0` imajında root olmayan `$APP_UID` kullanıcısıyla 8080 portundan çalıştırır; sağlık kontrolü için `curl` kurar. Servise yeni bir proje eklenirse `restore` adımından önce kopyalanan listeye de eklenmelidir.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `ConnectionStrings:DefaultConnection` (`ConnectionStrings__DefaultConnection`) | `Host=localhost;Port=5432;Database=element_shipment_db;Username=element_shipment;Password=<yerel-varsayılan>` | PostgreSQL bağlantısı; sağlık kontrolü de bunu kullanır. Docker'da `Timeout=5` ve `Command Timeout=4` taşır: kapanan ya da donan bir veritabanında çağıran saniyeler içinde 503 alır. |
| `RabbitMQ:Host` (`RabbitMQ__Host`) | `localhost` | RabbitMQ sunucusu. |
| `RabbitMQ:Port` | `5672` | RabbitMQ portu. |
| `RabbitMQ:Username` | `guest` | RabbitMQ kullanıcı adı. |
| `RabbitMQ:Password` | `<yerel-varsayılan>`| RabbitMQ parolası. |
| `Shipment:FailQuantityGte` (`Shipment__FailQuantityGte`) | `0` (kapalı) | Bu gram değerine eşit veya büyük siparişleri reddeder; hata senaryosu denemek için. Sayı değilse servis açılmaz. |
| `INTERNAL_API_KEY` | kodda yok (tanımsızsa her REST isteği 401), `appsettings.Development.json`'da ve Compose'ta `<yerel-varsayılan>` | REST uçlarının istediği servisler arası anahtar; gateway'deki değerle aynı olmalı. |
| `ASPNETCORE_ENVIRONMENT` | `Production` (Compose'ta `${ASPNETCORE_ENVIRONMENT:-Development}`) | `Production` ise ortak koruma, tanımlıysa `INTERNAL_API_KEY` / `JwtSettings:Secret` için geliştirme değerlerini reddeder. |
| `ASPNETCORE_URLS` | ASP.NET varsayılanı (Compose'ta `http://+:8080`) | Dinlenecek adres. |

## Tasarım ilkeleri

Katmanlar [ADR 0003](../adr/0003-service-layering-outbox-tdd.md)'ü izler. Bağımlılık içeri doğrudur: `API` ve `Infrastructure` `Core`'u tanır, `Core` hiçbir pakete ve projeye başvurmaz. Bu yüzden kural koduna EF Core, MassTransit ya da ASP.NET sızması derleme hatasıdır.

**1. Sınırlı bağlam.** Bu servis tek bir soruya cevap verir: ödenmiş sipariş yola çıktı mı, çıktıysa hangi numarayla? Siparişin durumunu (order-service), KREDI iadesini (wallet-service), stoğu (inventory-service) ve müşterinin kim olduğunu (identity-service) bilmez ve saklamaz; sipariş ve müşteri burada yalnız kimlikleriyle durur.

| Terim | Anlamı | Koddaki tip |
|---|---|---|
| Ödenmiş sipariş | Taşıyıcıdan göndermesi istenen, sahibi ve gramı belli sipariş | `PaidOrder` |
| Kargo | Bir siparişin tek gönderimi ve hakkındaki karar | `OrderShipment` |
| Sonuç | Taşıyıcının kararı: gönderildi ya da reddedildi | `ShipmentOutcome.Shipped` / `ShipmentOutcome.Failed` |
| Takip numarası | Müşterinin kargoyu izlediği numara | `TrackingNumber` |
| Taşıyıcı limiti | Bu gramdan itibaren taşıyıcı siparişi almaz | `CarrierLimit` |

Bağlam haritası:

| Karşı taraf | Yön | Ortak dil | Çeviri nerede |
|---|---|---|---|
| order-service (saga) | yukarı akış: ister; aşağı akış: cevabı işler | `ShipmentRequestedEvent`, `ShipmentDispatchedEvent`, `ShipmentFailedEvent` (`shared-lib/Events/ShipmentEvents.cs`) | `ShipmentRequestedConsumer`: olay → `ShipmentRequest`, karar → olay |
| identity-service | yukarı akış | `UserDeletedEvent` | `UserDeletedConsumer`: olay → müşteri kimliği |
| gateway ve iç ağdaki çağıranlar | aşağı akış | REST JSON'u (`ShipmentView`, `ShipmentPage`) | `ShipmentsController`, `EfShipmentQueries` |

Olay tipleri `Core`'a girmez. Tel üzerindeki müşteri kimliği metindir, içeride `Guid`'dir; çeviri `ShipmentRequest.ToPaidOrder`'dadır.

**2. DDD.** Tek aggregate vardır: `OrderShipment`. Açıldığı anda karar verilir ve bir daha değişmez. Durum geçişi olmadığı için değiştiren metodu da yoktur; yeni kargonun tek yolu `Open`'dır. Saklanan bir kargoya hiçbir şey yapılmadığı için aggregate veritabanından geri kurulmaz; tekrarlanan istek için kararı (`ShipmentOutcome`) okumak yeter. Değer nesneleri `PaidOrder`, `CarrierLimit` ve `TrackingNumber`'dır: değişmezler, geçersiz halleri kurulamaz ve değerleriyle karşılaştırılırlar. Ayrı alan olayı (domain event) sınıfı yoktur, çünkü tek olgu kararın kendisidir: `ShipmentOutcome` aggregate'ten çıkar, tüketici onu sözleşme olayına çevirip outbox'a yazar.

| Kural | Kodda | Veritabanında |
|---|---|---|
| Bir siparişin en çok bir kargosu olur | `ShipmentService.ShipAsync` önce arar | unique `IX_Shipments_OrderId` (asıl garanti budur) |
| Takip numarası ve gönderim zamanı yalnız ve her zaman gönderilen kargoda vardır | `ShipmentOutcome.Shipped` ikisini de ister, `Failed`'de alan yoktur | `CK_Shipments_OutcomeComplete`, `CK_Shipments_ShippedHasTrackingNumber` |
| Sonuç yalnız iki şeyden biridir | `ShipmentOutcome` kapalı bir türdür | `CK_Shipments_Status` |
| Miktar sıfırdan büyüktür | `PaidOrder` | `CK_Shipments_QuantityPositive` |
| Kargonun siparişi, sahibi ve simgesi vardır | `PaidOrder` | `NOT NULL` |
| İki kargo aynı numarayı taşımaz | `TrackingNumber.Generate` (64 bit rastgele) | unique `IX_Shipments_TrackingNumber` |
| Karar değişmez | `OrderShipment` yalnız okunur | yok; servis bu tabloda `UPDATE` çalıştırmaz |

**3. SOLID ve OOP.**

- Tek sorumluluk: tüketici mesajı çevirir (`ShipmentRequestedConsumer`), iş akışı sırayı bilir (`ShipmentService`), aggregate karar verir (`OrderShipment`), uyarlama saklar (`EfShipmentRepository`), süzgeç anahtarı denetler (`InternalKeyFilter`).
- Açık/kapalı: sonuç metin karşılaştırmasıyla değil `ShipmentOutcome.Match` ile işlenir. Üçüncü bir sonuç eklenirse `Match`'in imzası değişir ve onu çağıran her yer derlenmez, yani unutulamaz.
- Yerine geçebilirlik: `Shipped` ve `Failed` `Status`'tan başka bir şeyi ezmez; testlerdeki `FakeShipments` da gerçek depo gibi ikinci kargoyu reddeder.
- Arayüz ayrımı: yazma (`IShipmentRepository`) ve okuma (`IShipmentQueries`) ayrı portlardır. Controller yazamaz, iş akışı arama yapmaz. Hesap silmede karar olmadığı için `UserDeletedConsumer` portu doğrudan kullanır; araya yalnız çağrıyı ileten bir iş akışı konmaz.
- Bağımlılığın tersine çevrilmesi: portları `Core/Application` tanımlar, `Infrastructure/Data` uygular. Saat `TimeProvider`'dır; `OrderShipment` saati bile bilmez, anı parametre olarak alır.
- Nesne tasarımı: kalıtım yalnız kapalı sonuç türündedir, gerisi bileşimdir; bütün alan tipleri değişmezdir. `ShipmentService`'in arayüzü yoktur, çünkü tek uygulaması vardır ve dış dünya değildir.

**4. ACID.** Taşıyıcı sahte olduğu için hiçbir işlemin içinde ağ çağrısı yoktur; karar bellekte verilir.

| İş akışı | İşlem sınırı | Eşzamanlılık | Tekrar anahtarı |
|---|---|---|---|
| Kargo aç (`ShipAsync`) | MassTransit EF outbox'ının açtığı tek işlem: inbox satırı, `Shipments` satırı ve giden yanıt birlikte onaylanır | `ReadCommitted`; yarışı unique index bitirir, kaybeden 5 sn sonra yeniden denenir | mesaj kimliği (`InboxState`) ve sipariş kimliği |
| Hesabı sil (`DeleteForCustomerAsync`) | tek `DELETE` cümlesi | satır kilitleri; üst üste gelen iki silme birbirini bozmaz | müşteri kimliği (olmayanı silmek bir şey yapmaz, bu yüzden inbox yok) |
| Oku (`IShipmentQueries`) | işlem yok, izlenmeyen sorgular | sayım ile sayfa arasında yeni kargo eklenebilir | gerekmez |

Kargo açarken servis çökerse:

1. Mesaj alındı, işlem onaylanmadı: veritabanında iz kalmaz. RabbitMQ onaylanmamış mesajı yeniden verir, kargo baştan açılır.
2. İşlem onaylandı, yanıt henüz gönderilmedi: yanıt `OutboxMessage` tablosundadır. Mesaj onaylanmadığı için yeniden gelir; inbox onu işlenmiş bulur, kargoyu yeniden açmadan bekleyen yanıtı gönderir.
3. Yanıt gönderildi, mesaj onaylanmadan çökme oldu: mesaj yeniden gelir, inbox atlar. Yanıt en kötü durumda aynı `messageId` ile iki kez gider ve order-service ikincisini `processed_messages` tablosuyla eler.

Aynı siparişin iki kopyası farklı mesaj kimlikleriyle aynı anda gelirse ikisi de kargo bulamaz ve ikisi de eklemeye çalışır. Unique index birini reddeder; kaybedenin işlemi, içindeki yanıtla birlikte geri alınır ve yeniden deneme kazananın takip numarasını yayınlar. Aynı mesaj ilk teslimi bitmeden yeniden gelirse bayat inbox satırı `xmin` belirteci yüzünden yazılamaz (`DbUpdateConcurrencyException`) ve deneme baştan başlar. Takip numarası çakışırsa (64 bitte beklenmez) ekleme de aynı yoldan reddedilir ve yeniden deneme yeni bir numara üretir.

Veritabanı yarıda kapanırsa açık işlem geri alınır, mesaj onaylanmaz ve kuyruğa döner. Ölçüm (gerçek PostgreSQL ve RabbitMQ): PostgreSQL 41 saniye kapalıyken saniyede yaklaşık 8 istek ve bir hesap silme geldiğinde, bu kural yokken 96 istek ve silme park ediliyordu. Şimdi aynı deneyde (42 saniye) 323 isteğin hepsi kargolandı, hesap silindi, hiçbir mesaj park edilmedi ve kuyruklar veritabanı döndükten 11 saniye sonra boştu.

Hesap silme ile gecikmiş bir istek yarışırsa kargo silmeden sonra açılabilir. Bunu kilit değil, yarım saat sonraki ikinci duyuru çözer (ADR 0006).

**5. TDD.**

| Katman | Dosyalar | Ne kanıtlar | Süre |
|---|---|---|---|
| Alan | `OrderShipmentTests`, `ShipmentSearchTests` | limit sınırı, sonuç alanları, geçersiz sipariş, sayfa hesabı | milisaniye, G/Ç yok |
| İş akışı | `ShipmentServiceTests` (`FakeShipments` ile) | tekrar aynı kararı döner, sahibi olmayan istek saklanmaz | milisaniye |
| Sözleşme | `ShipmentHttpContractTests` (gerçek HTTP), `ShipmentConsumersTests` (bellek içi MassTransit) | JSON'un harfi harfine hali, 401/404, yayınlanan olaylar | saniyenin altında |
| Mimari | `ShipmentArchitectureTests` | `Core` yalnız temel kitaplığı görür; controller ve tüketiciler depoya doğrudan uzanmaz | milisaniye |
| İşlem | `ShipmentOutboxIntegrationTests` (gerçek PostgreSQL ve RabbitMQ) | eşzamanlılık, atomik yanıt, kısıtlar, eski veritabanının yükseltilmesi, veritabanı kesintisi, kuyruk adları | Docker ile yaklaşık iki dakika |

Yeni bir kural önce testle yazılır. Örnek: "taşıyıcı 0,01 gramdan hafif siparişi almaz" kuralı istenseydi:

1. `OrderShipmentTests`'e `AnOrderTooLightForTheCarrier_IsRefused` eklenir: `OrderShipment.Open(Order(grams: 0.001m), NoLimit, Now).Outcome` `Failed` olmalıdır. Test çalıştırılır ve `Shipped` geldiği için kırmızı olduğu görülür.
2. Kural `CarrierLimit`'e yazılır, çünkü taşıyıcının ne aldığını o bilir. Test yeşile döner; tüketici, controller ve depo değişmez.
3. Kural veritabanında da durmalıysa yeni bir migration'da `NOT VALID` CHECK eklenir ve `Database_RejectsARowTheDomainCouldNotHaveMade` testine bir satır eklenir.

**6. Bilinen sınırlar ve bilinçli tercihler.**

- Taşıyıcı sahtedir. Gerçek bir firma bağlanırsa onun çağrısı bu işlemin içine konamaz: kargo önce "istendi" olarak yazılmalı, firma işlem dışında çağrılmalı, sonuç ikinci bir işlemde kaydedilmelidir. Bu, üçüncü bir `ShipmentOutcome` ve ona göre değişen bir aggregate demektir.
- Veritabanı kesintisi saga'nın kargo süresinden (varsayılan 180 sn) uzun sürerse order-service siparişi iptal edip KREDI'yi iade eder. Kuyrukta bekleyen istek veritabanı dönünce yine işlenir ve o sipariş için kargo açılır; saga geç gelen yanıtı yok sayar. Servisin kendisi o kadar süre kapalı kaldığında da aynısı olur. Taşıyıcı sahte olduğu için zararsızdır; gerçek bir taşıyıcıda isteğin bir son tarihi olmalıdır.
- Reddetme nedeni saklanmaz; tekrarlanan istek "Shipment previously failed" alır. Saga ilk yanıtı işlediği için pratikte fark edilmez.
- `CustomerId` sütunu metindir (ilk sürümden kalma). Yeni satırlar küçük harfli GUID yazar; eski satırlar için karşılaştırmalar harf büyüklüğüne bakmaz.
- CHECK kısıtları `NOT VALID`'dir: yeni ve değişen satırları denetler, eskileri denetlemez.
- Serbest metin araması (`q`) `LIKE '%…%'` ile çalışır ve index kullanmaz. İç ağdaki seyrek kullanım için yeterlidir.

## Testler

Birim testleri `deploy/tests/Element.Services.UnitTests/Shipment/` klasöründedir ve Docker istemez:

- `OrderShipmentTests.cs`: limit altındaki siparişin biçimi doğru bir numarayla hemen gönderildiği, limitte ve üstünde nedenli reddedildiği, limit 0 iken her siparişin gönderildiği, neden metninin her kültürde aynı okunduğu, eksik siparişin kurulamadığı.
- `ShipmentServiceTests.cs`: yeni siparişin kargosu saklanır; aynı sipariş limit arada değişse bile ilk kararı alır; sahibi olmayan istek reddedilir ve hiçbir şey saklanmaz.
- `ShipmentSearchTests.cs`: sayfa değerlerinin varsayılana dönmesi, uzak sayfada kaydırmanın eksiye düşmemesi, boş süzgeçler.
- `ShipmentConsumersTests.cs` (bellek içi MassTransit): yeni istek, tekrarlanan istek (bugün açılamayacak eski bir sipariş için de), limit üstü istek ve ödenmiş sipariş olmayan istek; hesap silme; `Migrations_MatchTheModel` elle yazılan migration'ların modelle uyumu.
- `ShipmentHttpContractTests.cs` (gerçek HTTP, bellek içi veritabanı): JSON'un harfi harfine hali, sayfalama, aynı andaki kargoların sayfalar arasında yer değiştirmemesi, her uçta anahtarsız ve yanlış anahtarla 401, anahtar tanımsızken herkese 401, başkasının numarası ile bilinmeyen numaranın aynı 404'ü.
- `ShipmentArchitectureTests.cs`: katmanların yönü.

Entegrasyon testleri `deploy/tests/Element.Services.IntegrationTests/ShipmentOutboxIntegrationTests.cs` dosyasındadır (`Category=Integration`, Docker gerekir):

- `ConcurrentAndRedeliveredRequests_OpenOneShipment_AndEveryReplyHasItsTrackingNumber`: aynı sipariş için 5 farklı mesaj kimliğiyle eşzamanlı istek ve birinin aynı kimlikle yeniden teslimi gönderilir; tabloda tek satır kalır, tam 5 yanıt gelir ve hepsi aynı takip numarasını, `messageId` ve `messageType[0]` URN'ini taşır.
- `InboxRow_ChangedByARedelivery_RejectsTheStaleCopy`: bayat inbox satırı `DbUpdateConcurrencyException` ile reddedilir; `xmin` eşlemesi kaldırılınca kırmızıya döner.
- `ShipmentAndReply_CommitTogether_OrNotAtAll`: yanıt yazılamıyorsa kargo da yazılmaz; engel kalkınca ikisi birlikte gelir.
- `Database_RejectsARowTheDomainCouldNotHaveMade` ve `Database_RejectsATrackingNumberThatIsAlreadyInUse`: alan kurallarını çiğneyen satırları veritabanı da reddeder.
- `ExistingDatabase_IsUpgraded_WhateverItHolds`: eski şemadaki veritabanı, içinde yinelenen takip numarası olsa da olmasa da yükseltilir ve servis açılır.
- `ADatabaseOutage_DelaysRequestsAndDeletions_AndParksNone`: veritabanı bağlantısı 30 saniye kesilir; istek ve hesap silme park edilmez, bağlantı dönünce ikisi de işlenir ve yanıt gelir.
- `ARequestThatCanNeverWork_IsParkedAtOnce`: ödenmiş sipariş olmayan istek 4 saniyeden kısa sürede `_error` kuyruğundadır.
- `ADecisionFromBeforeTheConstraints_StillStands` ve `ARepeatedRequest_ForAShipmentThatCouldNotBeOpenedToday_GetsItsTrackingNumber`: eski sürümlerin yazdığı, bugünkü kurallara uymayan satırların kararı geçerlidir.
- `MessagesThatWaitedForAnUpgrade_AreTakenFromTheQueuesTheyWaitIn`: iki kuyruğun adı sabittir. Önceki sürümün kuyruğunda bekleyen mesajları yeni sürüm alır; kuyruk adı değişirse test kırmızıya döner.
- `ReadApi_OnPostgres_FiltersPagesAndKeepsTheKeyCheck`: süzgeçler, uzak sayfa ve anahtar kontrolü gerçek PostgreSQL üzerinde.
- `DeletedAccount_LosesItsShipments_AndNobodyElseDoes`, `ShipmentOpenedAfterTheFirstAnnouncement_GoesWithTheSecond` ve `Erasure_ThatOverlapsAnotherOne_LeavesNothingBehind_AndDoesNotFail`: hesap silme (müşteri kimliği büyük harfle yazılmış eski satırlar dahil), geç açılan kargo ve üst üste binen iki silme.

`SagaFlowIntegrationTests.cs` ve `IdentityAccountErasureIntegrationTests.cs` bu servisi gerçek order, catalog ve identity servisleriyle birlikte çalıştırır.

```bash
# Bu servisin birim testleri
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Element.Services.UnitTests.Shipment"

# Bu servisin entegrasyon testleri (Docker gerekir)
dotnet test deploy/tests/Element.Services.IntegrationTests/Element.Services.IntegrationTests.csproj --filter "FullyQualifiedName~ShipmentOutbox"
```
