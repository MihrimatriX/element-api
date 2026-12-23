# Stok servisi (inventory-service)

> Her element sembolü için rafta kaç gram olduğunu tutar. Siparişe stok ayırır, sipariş başarısız olunca bırakır, tamamlanınca kalıcı olarak düşer. Masadan satılan gramları stoğa geri koyar.

| Özellik | Değer |
|---|---|
| Teknoloji | Java 21, Spring Boot 4.1 (Web MVC, JDBC, AMQP, Actuator) |
| Port | `5008` (konteyner içinde `8080`) |
| Klasör | `inventory-service` |
| Veri | PostgreSQL `element_inventory_db` (tablolar: `stock_items`, `stock_reservations`, `processed_messages`, `outbox`) |
| Mesajlaşma | yayınlar: StockReservedEvent, StockReservationFailedEvent, StockLevelsChangedEvent · dinler: OrderSubmittedEvent, OrderStockReleaseEvent, OrderCompletedEvent, ElementSoldEvent |

## Ne işe yarar?

"Bu elementten şu an kaç gram satılabilir?" sorusunun cevabı bu servistedir. Her sembol için toplam stok (`stock_grams`) ve siparişlere ayrılmış miktar (`reserved_grams`) tutulur. Satılabilir miktar ikisinin farkıdır. Bir sembol ilk kez yazıldığında (ilk rezervasyon ya da masadan geri stoklama) simülasyon için varsayılan 100.000 g stok kendiliğinden yazılır. Herkese açık `GET` ucu yalnız okur: satır yazmaz, kilit almaz. Hiç görülmemiş bir sembol için varsayılan başlangıç stoğunu (rezerv 0) raporlar.

**Sipariş akışı.** Sipariş servisi `OrderSubmittedEvent` yayınlar. Stok yeterliyse bu servis miktarı ayırır ve `StockReservedEvent` yayınlar; yetmiyorsa `StockReservationFailedEvent` yayınlar. Sipariş başarısız olur ya da zaman aşımına uğrarsa `OrderStockReleaseEvent` gelir ve ayrılan miktar geri bırakılır. Sipariş tamamlanınca `OrderCompletedEvent` gelir. Bu durumda olayın taşıdığı değer değil, rezervasyon satırında kayıtlı sembol ve miktar hem rezervden hem toplam stoktan kalıcı olarak düşülür. Kullanıcı cüzdan servisinden masaya geri satış yaptığında `ElementSoldEvent` gelir ve gramlar stoğa geri eklenir.

**Rezervasyon.** `stock_reservations` tablosunda her sipariş için tek satır vardır. Durumu `Reserved` iken `Released` ya da `Fulfilled` olur, bir daha geri dönmez. Yani bir sipariş en fazla bir kez ayrılır, en fazla bir kez bırakılır ya da düşülür. Serbest bırakma isteği ayırmadan önce gelse bile 0 gramlık bir `Released` satırı (mezar taşı) yazılır; böylece geç gelen sipariş olayı stoğu sonsuza kadar kilitleyemez. Masadan satışlar da aynı tabloya `Sold` satırı olarak yazılır, bu yüzden aynı satış stoğa iki kez eklenmez.

**Düzey duyurusu.** Stok bilgisinin tek sahibi bu servistir; katalog yalnız kopyasını gösterir. Stok her değiştiğinde (ayırma, bırakma, düşme, geri stoklama, haftalık takviye) değişen sembolün yeni düzeyi `StockLevelsChangedEvent` ile duyurulur. Her stok satırının bir `version` sayacı vardır ve her değişimde bir artar; olay bu sayıyı taşır. Olaylar geç, iki kez ya da sırası karışık gelebilir, kopya tutan servis sürüme bakıp eski düzeyi atar. Olayı kaçıran ya da yeni açılan servis rafın tamamını `GET /api/v1/stock` ile okur. Karar ve elenen seçenekler: [ADR 0004](../adr/0004-stock-single-source.md).

Bu servis KREDI düşmez (wallet-service), sipariş durumunu yazmaz (order-service), fiyatı değiştirmez ve bilimsel element bilgisini tutmaz (catalog-service).

## Tasarım ilkeleri

**Sınırlı bağlam.** Bu servis "rafta ne var ve ne kadarı birine söz verildi?" sorusunun sahibidir. Stok, rezerv, bir siparişin ne tuttuğu ve her düzeyin sürümü buradadır. Siparişin durumu, fiyatı, sahibi ve elementin bilimsel bilgisi buraya ait değildir. Müşteri numarası bile saklanmaz, bu yüzden hesap silme duyurusunu dinlemez.

| Terim | Anlamı | Koddaki karşılığı |
|---|---|---|
| Raf (stok kalemi) | Bir sembolün toplam gramı ve ayrılmış kısmı | `StockItem` (`domain/`) |
| Satılabilir miktar | Stok eksi rezerv; hiç negatif olmaz | `StockItem.available()` |
| Gram | Negatif olamayan, dört ondalıklı miktar | `Grams` |
| Sembol | Rafın anahtarı; hep büyük harf. Element söylemeyen mesajda `?` | `Symbol`, `Symbol.UNKNOWN` |
| Rezervasyon | Bir siparişin tuttuğu gramlar | `Reservation`, durumu `RESERVED`, `RELEASED`, `FULFILLED` |
| Mezar taşı | Siparişinden önce gelen bırakma; 0 gram tutar ve siparişi kapatır | `Reservation.releasedBeforeReserve` |
| Satış kaydı | Masadan geri gelen gramların bir kez sayılmasını sağlayan satır | `Reservation.sale`, durumu `SOLD` |
| Düzey | Bir sembolün kaydedilmiş hâli ve sürümü | `StockLevel` |
| Takviye | Varsayılanın altına inen rafların haftalık doldurulması | `StockRepository.raiseTo`, `InventoryService.topUpStock` |
| Bozuk raf | Kısıttan eski, rezervi stoğundan büyük ya da negatif bir satır | `StockItem` yüklemeyi reddeder, takviye onarır |
| Kalıcı ret | Kayıtla çelişen ve beklemekle değişmeyecek olan istek; beklemeden park edilir | `PermanentRefusalException` |
| Teslimat (delivery) | Broker'ın bir mesajı getirmesi; tekrarında kimlik aynıdır | `Delivery` |

| Komşu | Yön | İlişki |
|---|---|---|
| order-service | iki yönlü (olay), stoğu sorar (HTTP) | Ayırma, bırakma ve düşmeyi ister; yanıtı `StockReservedEvent` ya da `StockReservationFailedEvent`'tir. |
| wallet-service | dinlenir (olay) | `ElementSoldEvent`: satılan gram rafa döner. |
| catalog-service | düzeyi izler (olay), rafın tamamını okur (HTTP) | Bu servisin verisinin kopyasını gösterir. |
| gateway | çağırır (HTTP) | Stok okumaları herkese açıktır. |

Dışarının biçimi `InventoryMessageTranslator`'da kalır: gelen olayı bu bağlamın komutuna (`InventoryCommand`) çevirir. Alan adları ve eksik alanlar içeri geçmez.

**DDD.** Aggregate root `StockItem`'dır. `Reservation`'ın durumunu yalnız o değiştirir (`close` paket içidir), gramlarla birlikte: biri değişip öbürü kalamaz. Bir `Reservation` sembolüyle başka bir rafa verilirse reddedilir. Raftaki rezerv, kapatılacak rezervasyonun tuttuğundan azsa bu da kalıcı bir rettir ve rezervasyon açık kalır. Olayın söylediği miktara güvenilmez; bırakma ve düşme rezervasyonun gerçekten tuttuğu miktarı kullanır.

| Rezervasyon | Yeni sipariş olayı | Bırakma | Tamamlanma |
|---|---|---|---|
| yok | stok yeterse ayrılır, yetmezse reddedilir | mezar taşı yazılır | bir şey yapılmaz |
| `Reserved` | yeniden onaylanır, bir daha ayrılmaz | gramlar bırakılır | gramlar raftan düşer |
| `Released` | sessizce geçilir | bir şey yapılmaz | bir şey yapılmaz |
| `Fulfilled` | sessizce geçilir | bir şey yapılmaz | bir şey yapılmaz |

Ayrı bir alan olayı sınıfı yoktur: kullanım durumu, aggregate'in kararından sonra giden olayı doğrudan outbox'a yazar. Kapalı kümeler `default`'suz `switch` ile işlenir (`InventoryCommand` `sealed`, `ReserveOutcome` enum); yeni bir değer eklenince eksik kalan yer derlenmez.

| Değişmez kural | Kodda | Veritabanında | Koruyan test |
|---|---|---|---|
| Rezerv stoktan büyük, stok sıfırdan küçük olamaz (fazla satış olmaz) | `Grams`, `StockItem` | `stock_items_never_oversold` | `StockItemTest`, `InventoryServiceIntegrationTest`, `InventorySchemaTest` |
| Bir sipariş en çok bir kez stok ayırır | `InventoryService.reserveForOrder` | `stock_reservations` birincil anahtarı | `InventoryServiceTest`, `InventoryConcurrencyTest` |
| Rezervasyon ya bırakılır ya düşülür, bir kez | `Reservation.close` | yok; satır kilidi altında karar verilir | `ReservationTest`, `StockItemTest`, `InventoryConcurrencyTest` |
| Bırakılmış sipariş geç gelen olayla stok tutamaz | `Reservation.releasedBeforeReserve` | aynı birincil anahtar | `InventoryServiceTest`, `InventoryConcurrencyTest` |
| Açık rezervasyon ve satış en az 0,0001 g'dır; yalnız mezar taşı 0 g olabilir | `Reservation.reserved`, `Reservation.sale` | `stock_reservations_hold_grams` | `ReservationTest`, `InventorySchemaTest` |
| Aynı satış rafa bir kez döner | `InventoryService.restock` | aynı birincil anahtar (satış kimliği) | `InventoryServiceTest`, `InventoryConcurrencyTest` |
| `au` ile `AU` aynı raftır | `Symbol` | `stock_items` birincil anahtarı | `SymbolTest` |
| Her değişiklik sürümü bir artırır ve duyurulur | `InventoryService.announce` | `version = version + 1` aynı `UPDATE`'te | `InventoryServiceIntegrationTest` |
| Takviye stoğu hiç azaltmaz, ayrılmış miktarın altında bırakmaz | `JdbcStockRepository.raiseTo` | `stock_items_never_oversold` | `InventoryServiceTest`, `InventoryServiceIntegrationTest`, `InventoryConcurrencyTest` |
| Bozuk bir raf diğerlerini durdurmaz | `StockRepository.raiseTo`, `StockLevel.available` | yok | `InventoryServiceIntegrationTest` (`aBrokenShelf…`), `InventoryMessagingIntegrationTest` |
| Raftaki rezerv açık rezervasyonların toplamıdır | iki yazım aynı işlemdedir | yok | `InventoryConcurrencyTest` (`afterAStorm…`) |

**SOLID ve OOP.** `domain` yalnız JDK'yı, `application` yalnız `domain`'i ve Spring'den tek bir tipi (`TransactionOperations`, işlemin başı ve sonu) içe aktarır. `ArchitectureTest` bunu her testte kaynak dosyaların `import` satırlarından denetler; gram hesabının `domain` dışında yapılmadığını da aynı test söyler.

- **Tek sorumluluk:** `InventoryListener` mesajı alır ve tek kullanım durumu çağırır; mesajı okumak `InventoryMessageTranslator`'ın, karar vermek `StockItem`'ın, saklamak `JdbcStockRepository`'nin işidir. Takviyenin zamanını `StockTopUp`, ne yaptığını `InventoryService` bilir.
- **Açık/kapalı:** yeni bir mesaj `InventoryCommand`'a kayıt, çevirmene satır ve bir kullanım durumu demektir. Bu tam olarak "kapalı" değildir, birkaç dosya değişir; `sealed` tip unutulan yeri derleme hatası yapar.
- **Yerine geçme:** `InMemoryStock` ile `JdbcStockRepository` aynı kullanım durumlarını çalıştırır.
- **Arayüz ayrımı:** kullanım durumlarının iki portu vardır (`StockRepository`, `Outbox`). Kilitleyen okuma (`lock`, `lockReservation`) ile kilitsiz okuma (`find`, `findAll`) adından ayrılır.
- **Bağımlılığın tersine çevrilmesi:** kullanım durumları portları tanır, hangi adaptörün takılacağını `config/InventoryWiring` ve Spring bilir.
- **Kapsülleme:** `Grams` ve `Symbol` geçersiz bir değerle kurulamaz; `StockItem`'ın rezervi stoğundan büyük bir hâli yoktur, veritabanından bile öyle yüklenemez. Takviye bu yüzden aggregate'ten geçmez, tek bir `UPDATE`'tir: `StockItem` bozuk satırı yüklemeyi reddeder ve tek bozuk raf bütün rafların takviyesini durdururdu.

| Port | Adaptör | Testte |
|---|---|---|
| `StockRepository` | `JdbcStockRepository` | `InMemoryStock`, ayrıca gerçek PostgreSQL |
| `Outbox` | `JdbcOutbox` | bellek içi liste, ayrıca gerçek PostgreSQL |
| `OutboxRelay.Publisher` | `RabbitOutboxPublisher` | yanıtı seçilen fonksiyon, ayrıca gerçek RabbitMQ |

Mesajlaşma sınıfları (`MassTransitMessage`, `OutboxRelay`, `RabbitOutboxPublisher` ve altısı daha) wallet-service'te birebir aynıdır. Ortak kütüphane yapılmadı: iki servis ayrı derlenip ayrı yayınlanır, ortak bir jar ikisini birbirine bağlardı. Kopyaların ayrışmasını `MessagingCopiesInStepTest` engeller.

**ACID.** Yalıtım düzeyi açıkça READ COMMITTED'dır (`InventoryWiring.transactions`), veritabanının varsayılanı ne olursa olsun. Her kullanım durumu önce satır kilidini bekler, sonra önceki sahibin yazdığını görmek zorundadır; REPEATABLE READ'de bu bekleyiş "could not serialize access" hatasıyla biterdi. Kilit sırası hep rezervasyon, sonra raftır; birden çok raf sembol sırasıyla kilitlenir. İki kullanım durumu bu yüzden birbirini kilitleyemez. Hiçbir işlemin içinde HTTP çağrısı yoktur.

| Kullanım durumu | İşlemde birlikte yazılanlar | Kilit | Tekrarı zararsız yapan |
|---|---|---|---|
| Ayırma (`reserveForOrder`) | mesaj kaydı, raf, düzey olayı, rezervasyon, saga yanıtı | rezervasyon, sonra raf | mesaj kimliği; ayrıca siparişin rezervasyon satırı |
| Bırakma (`releaseOrder`) | mesaj kaydı, raf, düzey olayı, durum (ya da mezar taşı) | rezervasyon, sonra raf | mesaj kimliği; kapalı rezervasyon bir daha kapanmaz |
| Düşme (`fulfillOrder`) | mesaj kaydı, raf, düzey olayı, durum | rezervasyon, sonra raf | aynı |
| Geri stoklama (`restock`) | mesaj kaydı, raf, düzey olayı, `Sold` satırı | satış satırı, sonra raf | mesaj kimliği; ayrıca satış kimliği |
| Takviye (`topUpStock`) | yükselen ve onarılan bütün raflar, tek düzey olayı | varsayılanın altındaki ve bozuk raflar, sembol sırasıyla | dolu raf yeniden seçilmez |
| Okuma (`stockOf`, `allStock`) | hiçbir şey | yok | yalnız okur |
| Outbox dağıtımı (`OutboxRelay`) | satır başına bir işlem: yayınla, işaretle | outbox satırı, `SKIP LOCKED` | alıcılar mesaj kimliğini (outbox satırının kimliği) tanır |

Aynı siparişin iki olayı aynı anda gelirse ikisi de henüz rezervasyon görmez. Kararı birincil anahtar verir: ikinci `INSERT` hata alır, işlemi bütünüyle geri alınır (ayırdığı gramlar dahil) ve bir saniye sonraki denemede ilkinin satırını bulur.

Süreç ayırmanın herhangi bir anında ölürse:

| Ölüm anı | Kalan durum | Nasıl toparlanır |
|---|---|---|
| `COMMIT`'ten önce | hiçbir şey yazılmamıştır, mesaj kaydı da yoktur | RabbitMQ mesajı yeniden verir, baştan işlenir. |
| `COMMIT`'ten sonra, `ack`'ten önce | gramlar ayrılmış, iki olay outbox'tadır | Yeniden gelen mesaj `processed_messages`'ta bulunur ve atlanır; olayları relay yollar. |
| Yanıt yayınlandı, işaretlenmedi | outbox satırı hâlâ bekliyor | Relay aynı mesaj kimliğiyle yeniden yollar; order-service tekrarı tanır, katalog sürüme bakar. |
| Ayırdıktan sonra saga hiç ilerlemezse | gramlar ayrılmış kalır | order-service'in zaman aşımı `OrderStockReleaseEvent` yollar. |

**TDD.** Kural en ucuz katmanda sınanır; veritabanı testleri yalnız veritabanının yaptığı işi (kilit, geri alma, kısıt) kanıtlar.

| Katman | Dosyalar | Test | Ne gerekir |
|---|---|---|---|
| Alan kuralları | `domain/*Test` | 26 | hiçbir şey |
| Kullanım durumları | `InventoryServiceTest` | 8 | bellek içi portlar |
| Adaptörler ve HTTP kenarı | `StockControllerTest`, `InventoryMessageTranslatorTest`, `InventoryListenerTest`, `MassTransitMessageTest` | 42 | hiçbir şey |
| Yapılandırma | `config/*` | 4 | hiçbir şey |
| Mimari | `ArchitectureTest`, `MessagingCopiesInStepTest` | 16 | hiçbir şey |
| İşlemler, yarışlar, şema | `InventoryServiceIntegrationTest`, `InventoryConcurrencyTest`, `InventorySchemaTest`, `OutboxRelayIntegrationTest` | 62 | Docker (PostgreSQL) |
| Bütün servis ve broker | `InventoryMessagingIntegrationTest` | 3 | Docker (PostgreSQL, RabbitMQ) |

Yeni bir kural önce kırmızı testle başlar. "Açık rezervasyon gram tutar" kuralı şöyle eklendi:

1. Veritabanının neyi reddetmesi gerektiğini yaz: 0 gramlık bir `Reserved` satırı (`InventorySchemaTest.theDatabaseRefusesStockAndReservationsTheDomainNeverWrites`).
2. Çalıştır ve doğru sebeple kırıldığını gör: satır kabul edildi, yani beklenen hata hiç fırlatılmadı.
3. Kuralı önce alana koy (`Reservation.reserved` ve `Reservation.sale` 0 gramı reddeder; örneği `ReservationTest`'te), sonra veritabanına (`stock_reservations_hold_grams`). Mezar taşı bilerek dışarıda kalır.
4. Eski veriyi unutma: kısıt `NOT VALID` eklenir ve `aDatabaseFromBeforeTheseRulesStartsAndKeepsItsRows` eski satırlı bir veritabanının açıldığını gösterir. Sonra bütün testleri koş.

```bash
cd inventory-service
mvn -B test -Dtest=ReservationTest   # tek sınıf, kırmızı → yeşil (Docker gerekmez)
mvn -B test                          # bütün testler (Docker yoksa konteynerli olanlar atlanır)
```

**Bilinen sınırlar ve bilinçli tercihler.**

- Order-service'in ön kontrolü söz değildir: iki istek arasında stok değişebilir. Asıl kararı ayırma verir.
- Stok simüledir. Müşterilerin geri satışı dışında rafı dolduran tek şey haftalık takviyedir.
- `stock_reservations` ile `stock_items` arasında yabancı anahtar yoktur: siparişinden önce gelen bırakma, henüz rafı olmayan bir sembolü ya da `?` yazabilir.
- Olaylar en az bir kez teslim edilir, tam bir kez değil. Relay ilk hatada durur: yayınlanamayan satır arkasındakileri bekletir, karşılığında sıra korunur. İki kopya birlikte çalışırsa sıra garanti değildir; düzey olaylarındaki `version` bunun içindir.
- Relay satırı, broker onaylayana kadar (en çok 5 sn) kendi işleminde kilitli tutar. "İşlem içinde ağ çağrısı olmaz" kuralının tek istisnası budur; o satırı `SKIP LOCKED` yüzünden kimse beklemez.
- Kısıtlar `NOT VALID` eklenir: yeni yazmaları denetler, eski satır açılışı durdurmaz. Öyle bozuk bir satır kalmışsa o sembolün olayları hemen park edilir ve `GET /api/v1/stock` satılabilir miktarını 0 gösterir; haftalık takviye satırı onarır (ayrılmış miktar korunur). Park edilen mesajlar bundan sonra kuyruğa geri taşınabilir.
- Rezervasyon satırları silinmez; geç ya da elle yeniden oynatılan bir olay onları bulmalıdır. Eski `processed_messages` (30 gün) ve yayınlanmış outbox satırları (7 gün) yalnız açılışta silinir.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/api/v1/stock/{symbol}` | Herkese açık | 1-3 harfli sembol için `{symbol, stockGrams, reservedGrams, availableGrams}` döner; salt okumadır, satır yazmaz ve kilit almaz. Sembol hiç yoksa varsayılan başlangıç stoğunu (rezerv 0) raporlar. Geçersiz sembolde 400 ve `application/problem+json` gövdesi döner. |
| GET | `/api/v1/stock` | Herkese açık | Rafın tamamını tek okumada döner: `{defaultStockGrams, items[]}`. `items` içinde stok satırı olan her sembol için `{symbol, stockGrams, reservedGrams, availableGrams, version}` vardır; listede olmayan her sembol `defaultStockGrams` düzeyindedir (rezerv 0). Salt okumadır. |
| GET | `/health` | Herkese açık | PostgreSQL ve RabbitMQ'yu yoklar; ikisi de ayaktaysa 200, değilse 503 döner. |
| GET | `/health/ready` | Herkese açık | `/health` ile aynıdır (hazır olma kontrolü). |
| GET | `/health/live` | Herkese açık | Sürecin ayakta olduğunu bağımlılık kontrolü yapmadan bildirir. |
| GET | `/info` | Herkese açık | Servis adı, sürümü ve bağlantıları döner. |
| GET | `/actuator/health`, `/actuator/info` | Herkese açık | Spring Boot Actuator'ın standart sağlık ve bilgi uçları. |

Kapı (gateway) `/api/v1/stock` ve `/api/v1/stock/**` isteklerini API anahtarı istemeden buraya iletir. Sipariş servisi sipariş öncesi ön kontrol için tek sembol ucunu, katalog servisi kopyasını tazelemek için rafın tamamını doğrudan çağırır. Gramlar yanıtta dört ondalıklı kesin sayılardır (`100000.0000`), `double`'dan geçmez.

## Mesajlar

| Yön | Olay | Ne zaman | Ne yapar |
|---|---|---|---|
| Dinler | `OrderSubmittedEvent` | Yeni bir sipariş oluşturulduğunda. | Stoğu ayırır; sonucu aşağıdaki iki olaydan biriyle bildirir. Sembolü ya da pozitif miktarı olmayan istek de yanıtlanır: reddedilir, yoksa saga boşuna beklerdi. |
| Yayınlar | `StockReservedEvent` | Stok ayrıldığında (ya da bu sipariş için zaten ayrılmışsa). | Sipariş servisinin ödeme adımına geçmesini sağlar (`{orderId}`). |
| Yayınlar | `StockReservationFailedEvent` | Miktar geçersizse ya da satılabilir stok yetmiyorsa. | Siparişin başarısız sayılmasını sağlar (`{orderId, reason}`; `Quantity must be positive.` ya da örneğin `Insufficient stock. Available: 12.5000g.`). |
| Dinler | `OrderStockReleaseEvent` | Sipariş başarısız olduğunda ya da zaman aşımına uğradığında. | Ayrılmış miktarı rezervden geri alır; ayırma henüz yoksa `Released` mezar taşı yazar. |
| Dinler | `OrderCompletedEvent` | Sevkiyat tamamlanıp sipariş `Completed` olduğunda. | Rezervasyon satırındaki sembol ve miktarı (olaydaki değerleri değil) toplam stoktan ve rezervden kalıcı olarak düşer, durumu `Fulfilled` yapar. |
| Dinler | `ElementSoldEvent` | Kullanıcı cüzdan servisinde masaya geri satış yaptığında. | Satılan gramları stoğa geri ekler; aynı satışı ikinci kez eklemez. |
| Yayınlar | `StockLevelsChangedEvent` | Bir sembolün stoğu ya da rezervi her değiştiğinde; haftalık takviyede yükselen bütün semboller tek olayda. | Kopya tutan servislere yeni düzeyi bildirir: `{items: [{symbol, stockGrams, reservedGrams, version}]}`. Reddedilen ya da tekrar gelen istek stoğu değiştirmediği için olay üretmez. |

Tüm olaylar MassTransit zarfıyla, `Element.Shared.Events:<OlayAdı>` adlı fanout exchange'ler üzerinden taşınır. Servis kendi `inventory-service` kuyruğunu dinlediği dört exchange'e bağlar. Başarısız bir teslimatın sonu nedenine bağlıdır:

| Neden | Ne olur |
|---|---|
| Mesaj okunamıyor (bozuk JSON, türü ya da siparişi yok, gram alanı sayı değil, gramsız ya da sembolsüz masa satışı) | Yeniden denenmez, doğrudan `inventory-service_failed` kuyruğuna park edilir; arkasındaki mesajları bekletmez ve kaybolmaz. |
| Kayıtla çelişiyor (rafın satırı bozuk ya da raf siparişin rezervini bilmiyor) | Aynı: yeniden denenmez, hemen park edilir. |
| İşlem hata veriyor (ör. aynı siparişin iki olayının çakışması) | 5 deneme (≈15 sn), sonra `inventory-service_failed`. |
| Veritabanına ulaşılamıyor | 5 denemeden sonra park edilmez, kuyruğa geri konur ve veritabanı dönünce işlenir. |
| Başka bir servisin olayı | Sessizce geçilir. |

`StockLevelsChangedEvent` exchange'ini bu servis kendisi tanımlar. Relay yayınlayamadığı satırda durur; exchange başka bir servis açılana kadar var olmasaydı bu olay arkasındaki saga yanıtlarını bekletirdi. Exchange'e bağlı kuyruk yoksa broker olayı atar; bu kayıp sayılmaz, çünkü kopya tutan servis açılışta rafın tamamını okur. Saga yanıtlarının exchange'lerini ise sipariş servisi tanımlar: o hiç bağlanmamışsa (boş broker) relay yanıtı atmaz, exchange oluşana kadar bekletir.

## Kod haritası

### `inventory-service/src/main/java/com/elementmarket/inventory/InventoryApplication.java`
Spring Boot uygulamasını başlatan giriş noktası.

| Fonksiyon | Ne yapar |
|---|---|
| `main(args)` | Stok servisini ayağa kaldırır. |

### `inventory-service/src/main/java/com/elementmarket/inventory/config/DatabaseOutage.java`
Veritabanına ulaşılamadığında ne olacağı. İstekte ya da mesajda bir sorun yoktur, veritabanı dönünce aynısı çalışır. Diğer Java servisindeki kopyasıyla birebir aynıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `tellTheCallerToComeBack(outage)` | Denetleyicilerden çıkan veritabanı kesintisini `503`, `Retry-After: 5` ve problem gövdesiyle yanıtlar; .NET servisleriyle aynı metin. Havuz bağlantı için en çok 5 saniye bekler (`spring.datasource.hikari.connection-timeout`), yani yanıt da en geç o kadar sürer. Kapanmayıp donan bir veritabanı bağlantıyı açık tutar ve susar; süren sorgu o zaman 10 saniyede bırakılır (`data-source-properties.socketTimeout`). |
| `caused(failure)` | Hata zincirinde veritabanına erişilemediğini ya da geçici bir veritabanı hatasını gösteren bir neden varsa true döner. `RabbitConfig` mesajı park etmekle kuyruğa geri koymak arasında buna göre seçer. |

### `inventory-service/src/main/java/com/elementmarket/inventory/config/RabbitConfig.java`
RabbitMQ kuyruklarını (`inventory-service`, `inventory-service_failed`), dinlenen exchange'leri, bağlamaları ve başarısız teslimatın sonunu tanımlar.

| Fonksiyon | Ne yapar |
|---|---|
| `inventoryQueue()` | Kalıcı `inventory-service` kuyruğunu oluşturur. |
| `inventoryFailedQueue()` | Park edilen mesajların bekletildiği kalıcı `inventory-service_failed` kuyruğunu oluşturur. |
| `hopelessMessagesAreNotRetried()` | `MalformedMessageException` ile `PermanentRefusalException`'ı yeniden denemelerin dışında tutar: okunamayan mesaj da kalıcı ret de beklemekle değişmez, kuyruğu 15 sn bekletmeden park edilir. |
| `inventoryFailedRecoverer(rabbitTemplate)` | Dinleyici yeniden denemeleri (`spring.rabbitmq.listener.simple.retry`) tükenince mesajı `inventory-service_failed` kuyruğuna yeniden yayınlar (wallet/order ile aynı `*_failed` düzeni). Hata veritabanına ulaşılamamasıysa park etmez, mesajı kuyruğa geri koyar: işleyiciler idempotent, park edilen bir serbest bırakma ise stoğu kalıcı ayrılmış bırakırdı. |
| `orderSubmittedEx()` | `OrderSubmittedEvent` için kalıcı fanout exchange tanımlar. |
| `stockReleaseEx()` | `OrderStockReleaseEvent` için kalıcı fanout exchange tanımlar. |
| `orderCompletedEx()` | `OrderCompletedEvent` için kalıcı fanout exchange tanımlar. |
| `elementSoldEx()` | `ElementSoldEvent` için kalıcı fanout exchange tanımlar. |
| `stockLevelsChangedEx()` | Yayınlanan `StockLevelsChangedEvent` için kalıcı fanout exchange tanımlar; dinlenmez, yalnız relay'in var olmayan exchange'e takılmaması için tanımlanır. |
| `bindSubmitted(inventoryQueue, orderSubmittedEx)` | Stok kuyruğunu sipariş oluşturma exchange'ine bağlar. |
| `bindRelease(inventoryQueue, stockReleaseEx)` | Stok kuyruğunu stok serbest bırakma exchange'ine bağlar. |
| `bindCompleted(inventoryQueue, orderCompletedEx)` | Stok kuyruğunu sipariş tamamlama exchange'ine bağlar. |
| `bindSold(inventoryQueue, elementSoldEx)` | Stok kuyruğunu masadan satış exchange'ine bağlar. |
| `keepListenerRetrying()` | Broker yeniden başlarken yeniden bağlanma kimlik doğrulama hatası gibi görünse de dinleyicinin kalıcı olarak durmasını engeller; bağlanmayı denemeye devam eder. |
| `durableFanout(eventTypeName)` | Olay adından MassTransit uyumlu, kalıcı ve otomatik silinmeyen bir fanout exchange üretir. |

### `inventory-service/src/main/java/com/elementmarket/inventory/config/InventoryWiring.java`
Kullanım durumlarını portlarından kuran ve relay zamanlayıcısını açan (`@EnableScheduling`) yer.

| Fonksiyon | Ne yapar |
|---|---|
| `transactions(transactionManager)` | Bütün kullanım durumlarının ve relay'in kullandığı işlem sınırı; yalıtımı açıkça READ COMMITTED yapar. |
| `inventoryService(stock, outbox, tx, defaultStockGrams)` | `InventoryService`'i portlarından ve `inventory.default-stock-grams` ayarından (`BigDecimal` olarak) kurar. |

Kod üç katmana ayrılır ve bağımlılıklar yalnız içe doğru gider (ayrıntı: [ADR 0003](../adr/0003-service-layering-outbox-tdd.md)):

- `domain/`: iş kuralları. Spring, SQL ve RabbitMQ bilmez; saf Java birim testleriyle sınanır.
- `application/`: kullanım durumları ve portlar (`StockRepository`, `Outbox`). Stoğu değiştiren her kullanım durumu tek bir veritabanı işlemidir.
- `infrastructure/`, `messaging/`, `web/`: portların JDBC ve RabbitMQ uygulamaları ile HTTP ve kuyruk girişleri.

### `inventory-service/src/main/java/com/elementmarket/inventory/domain/Grams.java`
Negatif olamayan, 4 haneli gram miktarı (value object). İki miktar değerleri aynıysa eşittir; eksi stok bu tiple ifade edilemez.

| Fonksiyon | Ne yapar |
|---|---|
| `Grams(value)` | Miktarı 4 haneye yuvarlar; boş ya da negatif miktarı reddeder. |
| `plus(other)` / `minus(other)` | Toplar ya da çıkarır; sonuç negatif olacaksa hata fırlatır. |

### `inventory-service/src/main/java/com/elementmarket/inventory/domain/Symbol.java`
Rafın anahtarı olan kimyasal sembol: boş olamaz, en çok 10 karakter, hep büyük harf. `UNKNOWN` (`?`) element söylemeyen bir mesajı yazılabilir kılar ama hiç rafı olmaz (`isKnown()`). Böyle bir elementin gerçekten var olup olmadığı kataloğun işidir.

### `inventory-service/src/main/java/com/elementmarket/inventory/domain/StockItem.java`
Stok bağlamının aggregate root'u: bir sembolün raftaki gramları ve bunun siparişlere ayrılmış kısmı. Stok ve rezerv yalnız bu metotlarla değişir.

| Fonksiyon | Ne yapar |
|---|---|
| `StockItem(symbol, stock, reserved)` | Rezervi stoktan büyük bir satırı reddeder. |
| `available()` | Satılabilir miktarı (stok − rezerv) döner. |
| `reserve(quantity)` | Miktar satılabilir miktara sığıyorsa (sınır dahil) rezerve ekler ve `RESERVED` döner; sığmıyorsa hiçbir şeyi değiştirmeden `INSUFFICIENT_STOCK` döner. 0 gram programlama hatasıdır. |
| `release(reservation)` | Rezervasyonun tuttuğu miktarı (olaydakini değil) rezervden geri alır, rezervasyonu `Released` yapar. |
| `fulfill(reservation)` | Rezervasyonun miktarını hem stoktan hem rezervden kalıcı olarak düşer, rezervasyonu `Fulfilled` yapar. |
| `restock(grams)` | Masadan geri satılan gramları stoğa ekler; 0 gramı reddeder. |
| `close(reservation, closedAs)` | Bırakma ve düşmenin ortak kapısı: başka sembolün ya da kapalı bir rezervasyonu reddeder, rezervin yettiğini denetler (yetmezse `PermanentRefusalException`) ve gramları rezervden çıkarır. |

### `inventory-service/src/main/java/com/elementmarket/inventory/domain/PermanentRefusalException.java`
Kayıtla çelişen ve yarın da çelişecek olan istek. `RabbitConfig` böyle bir olayı denemeden park eder; başka her hata denemelerini korur. Dosya wallet-service'tekiyle aynıdır.

### `inventory-service/src/main/java/com/elementmarket/inventory/domain/Reservation.java`
Bir siparişin tek `stock_reservations` satırı: `Reserved`, sonra `Released` ya da `Fulfilled`, geri dönüş yok. Kapalı satırlar silinmez, böylece geç ya da tekrar gelen olay onları bulur. Masadan satışlar satış kimliğiyle `Sold` satırı olarak saklanır. Durumu yalnız `StockItem` değiştirir, gramlarla birlikte.

| Fonksiyon | Ne yapar |
|---|---|
| `reserved(orderId, symbol, quantity)` | Yeni, açık (`Reserved`) rezervasyon üretir; 0 gramı reddeder. |
| `releasedBeforeReserve(orderId, symbol)` | Ayırmadan önce gelen bırakma için 0 gramlık kapalı `Released` satırı (mezar taşı) üretir. |
| `sale(saleId, symbol, grams)` | Masadan satış için kapalı `Sold` satırı üretir; 0 gramı reddeder. |
| `resubmitted()` | Aynı sipariş için ikinci `OrderSubmittedEvent`'in anlamını döner: açık rezervasyonda `ALREADY_RESERVED` (yeniden onaylanır), kapalıda `ALREADY_HANDLED` (sessiz kalınır). |
| `isActive()` | Durum `Reserved` ise doğru döner. |
| `Status.column()` | Durumun tablodaki yazımını (`Reserved`, `Released`, `Fulfilled`, `Sold`) döner. |

### `inventory-service/src/main/java/com/elementmarket/inventory/domain/ReserveOutcome.java`
Rezervasyon denemesinin sonucu: `RESERVED`, `ALREADY_RESERVED`, `ALREADY_HANDLED`, `INSUFFICIENT_STOCK`, `INVALID_QUANTITY`. Uygulama katmanı bunu `StockReservedEvent`, `StockReservationFailedEvent` ya da sessizliğe çevirir.

### `inventory-service/src/main/java/com/elementmarket/inventory/application/InventoryCommand.java`
Başka servislerin broker üzerinden isteyebildikleri, bu bağlamın kendi sözleriyle: `ReserveStock`, `ReleaseStock`, `FulfillOrder`, `RestockSale`. Küme kapalıdır (`sealed`).

### `inventory-service/src/main/java/com/elementmarket/inventory/application/InventoryService.java`
Stok kullanım durumları. Stoğu değiştiren her metot tek bir ACID işlemidir: teslimatı kaydeder, önce rezervasyon satırını sonra rafı kilitler, kararı `StockItem`'a bırakır, sonra yeni durumu ve giden olayları yazar. Hepsi birlikte commit edilir ya da hiçbiri edilmez.

| Fonksiyon | Ne yapar |
|---|---|
| `reserveForOrder(order)` | Sipariş için bir kez stok ayırır ve saga yanıtını (`StockReservedEvent` ya da `StockReservationFailedEvent`) outbox'a yazar; sembol yoksa ya da miktar 0,0001 g'dan küçükse `Quantity must be positive.` ile reddeder. Teslimat daha önce işlendiyse boş döner. |
| `releaseOrder(order)` | Açık rezervasyonu bir kez bırakır; rezervasyon yoksa `Released` mezar taşı yazar (sembol yoksa `?`). |
| `fulfillOrder(order)` | Açık rezervasyonun gramlarını stoktan kalıcı olarak düşer; olaydaki sembol ve miktar okunmaz bile. |
| `restock(sale)` | Masadan satılan gramları satış kimliği başına bir kez stoğa ekler. |
| `topUpStock()` | Varsayılan stoğun altına düşmüş her rafı tek işlemde varsayılana geri çıkarır, bozuk rafları onarır, değişen bütün düzeyleri tek olayda duyurur ve kaç raf değiştiğini döner. |
| `allStock()` | Satır yazmadan ve kilit almadan rafın tamamını döner: stok satırı olan her sembolün düzeyi ve diğerlerinin bulunduğu varsayılan stok. |
| `stockOf(symbol)` | Satır yazmadan ve kilit almadan stoğu döner; görülmemiş sembolde varsayılan stoğu ve 0 rezervi döner. |
| `closeOnce(reservation, move)` | Bırakma ile düşmenin ortak gövdesi: rezervasyon hâlâ açıksa rafı kilitler, hareketi yaptırır, ikisini yazar. |
| `announce(changed)` | Kaydedilen düzeyleri tek `StockLevelsChangedEvent` olarak outbox'a yazar; liste boşsa olay yazmaz. |
| `reply(orderId, outcome, available)` | Sonucu saga yanıtına çevirir; kapanmış siparişte sessiz kalır. |

### `inventory-service/src/main/java/com/elementmarket/inventory/application/StockLevel.java`
Bir sembolün kaydedilmiş düzeyi: stok, rezerv ve satırın sürümü. Yazımdan sonra veritabanının döndürdüğü değerdir; olay ve rafın tamamını dönen uç bunu taşır.

| Fonksiyon | Ne yapar |
|---|---|
| `available()` | Satılabilir miktarı (stok − rezerv) döner; bozuk bir satırda 0. Yoksa tek satır rafın tamamını okunamaz yapardı. |

### `inventory-service/src/main/java/com/elementmarket/inventory/application/StockOverview.java`
Rafın tamamı: stok satırı olan sembollerin düzeyleri ve geri kalan her sembolün bulunduğu varsayılan stok.

### `inventory-service/src/main/java/com/elementmarket/inventory/application/StockRepository.java`
Stok aggregate'inin ve rezervasyonların kalıcılık portu. Arayüz uygulama katmanına aittir, JDBC sınıfı onu uygular; böylece iş kuralları SQL'e bağımlı olmaz. Her metot çağıranın işlemine katılır.

| Fonksiyon | Ne yapar |
|---|---|
| `markDelivered(delivery)` | Teslimatı bir kez kaydeder; daha önce işlendiyse `false` döner. |
| `createIfMissing(symbol, defaultStock)` / `lock(symbol)` | Rafı varsayılan stokla açar; işlem sonuna kadar kilitleyerek okur. |
| `raiseTo(minimum)` | `minimum`'dan az stoğu olan rafları ona, ayrılmış miktar daha fazlaysa ayrılmış miktara çıkarır ve yeni düzeyleri döner; hiçbirini azaltmaz. Bozuk satırları da onarır. |
| `lockReservation(id)` / `add(reservation)` / `save(reservation)` | Rezervasyonu kilitleyerek okur, ekler, durumunu yazar. Aynı kimlikle eşzamanlı ikinci ekleme üzerine yazmaz, hata verir. |
| `save(item)` | Rafı yazar, sürümünü artırır ve kaydedilen düzeyi döner. |
| `find(symbol)` / `findAll()` | Kilitsiz okur. |

### `inventory-service/src/main/java/com/elementmarket/inventory/application/Outbox.java`
Giden olaylar için port. Uygulaması çağıranın işlemine yazar: olay, ona yol açan değişiklik commit edildiyse vardır.

### `inventory-service/src/main/java/com/elementmarket/inventory/application/Delivery.java`
Bir broker tesliminin kimliği (`messageId`, olay türü, sipariş). `processed_messages`'a etkileriyle aynı işlemde bir kez yazılır.

### `inventory-service/src/main/java/com/elementmarket/inventory/infrastructure/JdbcStockRepository.java`
`StockRepository`'nin JDBC uygulaması; iş kuralı içermez. Stok yazımı aynı SQL cümlesinde `version`'ı bir artırır ve yeni satırı `RETURNING` ile geri okur; sürüm bu yüzden kilit altında, veritabanında artar. `raiseTo` tek bir `UPDATE`'tir; rafları önce sembol sırasıyla kilitler ki aynı dakikada çalışan kopyalar karşılıklı kilitlenmesin. Beklediği bir raf bu sırada dolduysa onu atlar, çünkü PostgreSQL koşula kilidi aldıktan sonra yeniden bakar. `StockItem`'ın yüklemeyi reddettiği bir satır `PermanentRefusalException` olur.

### `inventory-service/src/main/java/com/elementmarket/inventory/infrastructure/JdbcOutbox.java`
Olayı JSON olarak `outbox` tablosuna, çağıranın işlemi içinde yazar.

### `inventory-service/src/main/java/com/elementmarket/inventory/infrastructure/OutboxRelay.java`
Commit edilmiş outbox satırlarını en eskiden başlayarak yayınlar; her satır kendi işleminde, `FOR UPDATE SKIP LOCKED` ile kilitlenir (ikinci bir kopya sıradakini alır).

| Fonksiyon | Ne yapar |
|---|---|
| `poll()` | `inventory.outbox.poll-ms` aralığıyla çalışır; hata olursa uyarı loglar ve bir sonraki turda tekrar dener. |
| `publishPending()` | Bekleyen satırları tek tek yayınlar (tur başına en fazla 100) ve ilk hatada durur; yayınlanamayan satır beklemede kalır. |

### `inventory-service/src/main/java/com/elementmarket/inventory/infrastructure/StockTopUp.java`
Haftalık stok takviyesi: `inventory.restock-cron` zamanında (varsayılan pazartesi 04:00) `InventoryService.topUpStock()`'u çağırır ve kaç elementin tamamlandığını loglar. Simüle stoğu müşterilerin geri satışı dışında yenileyen tek şey budur; olmasa birkaç hesap ucuz bir elementi tüketip herkese "stokta yok" gösterebilir. `STOCK_RESTOCK_CRON=-` ile kapanır.

### `inventory-service/src/main/java/com/elementmarket/inventory/infrastructure/RabbitOutboxPublisher.java`
Bir outbox satırını olay adıyla aynı isimli fanout exchange'e, satır kimliğini `messageId` yaparak yollar ve broker onayını (`waitForConfirmsOrDie`, 5 sn) bekler.

### `inventory-service/src/main/java/com/elementmarket/inventory/messaging/MassTransitMessage.java`
.NET ve Node servisleriyle aynı MassTransit zarf biçimini okuyup yazan yardımcı sınıf; alan adlarını hem camelCase hem PascalCase kabul eder (cüzdan servisindekiyle aynıdır).

| Fonksiyon | Ne yapar |
|---|---|
| `typeOf(body, mapper)` | Zarftaki `messageType` URN'inden kısa olay adını çıkarır; yoksa null döner. |
| `messageOf(body, mapper)` | Zarftaki `message` gövdesini, zarf yoksa tüm belgeyi döner. |
| `messageIdOf(body, mapper)` | Zarftaki `messageId` değerini döner; yoksa null döner. |
| `text(message, camelName, pascalName)` | Metin alanını iki yazımdan biriyle okur; bulunamazsa null döner. |
| `decimal(message, camelName, pascalName)` | Sayı alanını `double`'a hiç çevirmeden `BigDecimal` olarak okur; metin olarak yazılmış sayıyı da kabul eder, çünkü MassTransit C# `decimal`'ini öyle yazar. Alan yoksa 0 döner; alan var ama sayı değilse mesaj okunamaz sayılır (`MalformedMessageException`), hiçbir zaman 0 değil. |
| `publishBody(mapper, typeName, payload, messageId)` | Yükü verilen `messageId` ve yeni bir `conversationId` ile MassTransit zarfına sarar; outbox satır kimliğini verir, böylece yeniden yollanan satır aynı kimliği taşır. |
| `headers(typeName)` | MassTransit tüketicilerinin beklediği `MT-Message-Type` ve `Content-Type` başlıklarını üretir. |
| `exchange(typeName)` | Olay adına karşılık gelen exchange adını (`Element.Shared.Events:<Ad>`) döner. |
| `findField(message, camelName, pascalName)` | İki yazımdan ilk dolu (null olmayan) alanı bulur. |

### `inventory-service/src/main/java/com/elementmarket/inventory/messaging/InventoryMessageTranslator.java`
Gelen zarfı bu bağlamın komutuna çeviren sınır (anti-corruption layer). Veritabanı ya da broker bilmez, bu yüzden bütün garip mesajlar burada saf birim testiyle sınanır.

| Fonksiyon | Ne yapar |
|---|---|
| `translate(body)` | Bilinen dört olayı komuta çevirir, başka olayda boş döner. Bizim olayımız okunamıyorsa `MalformedMessageException` fırlatır. |
| `sale(body, eventType, event)` | Masadan satışın sipariş numarası yoktur; satışı zarfın mesaj kimliği tanır. Kimliksiz, gramsız ya da sembolsüz satışı reddeder. |
| `ofOrder(body, eventType, event)` | Sipariş numarasını şart koşar ve teslimatı kurar. |
| `delivery(messageId, eventType, subject, orderId)` | Zarftaki `messageId`'yi kullanır; yoksa olay türü ve konusundan sabit bir kimlik türetir. |
| `quantity(event)` / `symbolOrUnknown(event)` | Eksik ya da negatif miktarı 0, eksik sembolü `?` yapar: bu da bir istektir ve saga'ya ret yanıtı gider. |

### `inventory-service/src/main/java/com/elementmarket/inventory/messaging/MalformedMessageException.java`
Bu servise gönderilmiş ama komuta çevrilemeyen mesaj. Yeniden denemek işe yaramayacağı için doğrudan `inventory-service_failed` kuyruğuna gider.

### `inventory-service/src/main/java/com/elementmarket/inventory/messaging/InventoryListener.java`
`inventory-service` kuyruğunun giriş adaptörü: mesajı çevirtir ve istediği tek kullanım durumunu çağırır. İşlem ve tekrar koruması kullanım durumundadır.

| Fonksiyon | Ne yapar |
|---|---|
| `onMessage(message)` | Gövdeyi `InventoryMessageTranslator`'a verir; komut çıkarsa `handle`'a geçirir. |
| `handle(command)` | Komutun türüne göre `reserveForOrder`, `releaseOrder`, `fulfillOrder` ya da `restock`'u çağırır. |

### `inventory-service/src/main/java/com/elementmarket/inventory/web/HealthController.java`
Diğer servislerle aynı biçimde sağlık ve bilgi uçlarını sunar.

| Fonksiyon | Ne yapar |
|---|---|
| `health()` | PostgreSQL ve RabbitMQ'yu yoklar, süreleriyle birlikte `Healthy`/`Unhealthy` döner (200/503). |
| `live()` | Bağımlılık kontrolü yapmadan `Healthy` döner. |
| `info()` | Servis adını, sürümünü ve bağlantılarını döner. |
| `pingPostgres()` | `SELECT 1` çalıştırıp veritabanının cevap verip vermediğini söyler. |
| `pingRabbit()` | RabbitMQ bağlantısı açıp açık olup olmadığını söyler. |
| `elapsedMillis(startNanos)` | Başlangıçtan bu yana geçen süreyi milisaniye olarak hesaplar. |
| `check(name, ok, elapsedMs)` | Tek bir kontrolün `{name, ok, ms}` sonucunu sıralı bir harita olarak üretir. |

### `inventory-service/src/main/java/com/elementmarket/inventory/web/StockController.java`
Herkese açık stok sorgulama uçlarının HTTP adaptörü: girdi doğrulama ve JSON biçimi burada; okuma `InventoryService`'te.

| Fonksiyon | Ne yapar |
|---|---|
| `stock(symbol)` | Sembolü 1-3 harf olarak doğrular ve stok bilgisini (salt okuma) `{symbol, stockGrams, reservedGrams, availableGrams}` olarak döner; geçersizse 400 problem yanıtı döner (`title`, `status`, `detail`; cümle eski istemciler için `error` alanında da durur). |
| `allStock()` | Rafın tamamını `{defaultStockGrams, items[]}` olarak döner; gramlar tam ondalık yazılır. |
| `wireLevel(level)` | Bir düzeyi yanıttaki alan sırasıyla (`symbol`, `stockGrams`, `reservedGrams`, `availableGrams`, `version`) haritaya çevirir. |

### `inventory-service/src/main/resources/application.yml`
Port, veritabanı, RabbitMQ, varsayılan stok, outbox ve Actuator ayarlarını ortam değişkenlerine bağlayan yapılandırma dosyası. Ayrıca: JSON sayıları `BigDecimal` olarak okunur (`use-big-decimal-for-floats`), relay için broker onayı açıktır (`publisher-confirm-type: simple`), şema hatasında açılış durur (`continue-on-error: false`), kapanış adımı başına 4 sn sınır (`timeout-per-shutdown-phase`), dinleyici için 5 denemeli yeniden deneme (1 sn başlangıç, ×2 artış), çerçevenin kendi ürettiği hatalar (bilinmeyen yol, yanlış metot) da problem+json döner (`spring.mvc.problemdetails.enabled`).

### `inventory-service/src/main/resources/schema.sql`
Her açılışta çalışan, yalnız ekleyen şema: `stock_items` (her değişimde bir artan `version` sütunuyla; var olan veritabanına 0 olarak eklenir), `stock_reservations`, `processed_messages` ve `outbox` tabloları ile kod yanlış olsa bile veritabanının uyguladığı CHECK kısıtları (rezerv 0 ile stok arasındadır; rezervasyonun durumu dört değerden biridir; yalnız `Released` satırı 0 gram olabilir). Kısıtlar `NOT VALID` eklenir: her yeni yazımı denetler ama eski satırları taramaz, böylece eski bir satır açılışı yeniden başlatma döngüsüne sokamaz. Her biri tek cümlede kaldırılıp yeniden eklenir; iki cümle olsaydı arada başka bir kopya yasak bir satır yazabilirdi. Yayınlanmış outbox satırları 7 gün, tekrar işaretleri 30 gün sonra silinir.

### `inventory-service/Dockerfile` ve `inventory-service/pom.xml`
Maven ile derleyip JRE 21 Alpine imajında `app.jar` olarak çalıştıran Docker tarifi ve bağımlılık listesi. İmaj `nobody` kullanıcısıyla çalışır ve JVM bellek bitince (`-XX:+ExitOnOutOfMemoryError`) kapanır ki Docker yeniden başlatsın. `pom.xml` Testcontainers sürümünü sabitlemez, Spring Boot'un getirdiği sürüm kullanılır (aşağıdaki Testler bölümüne bakın).

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `SPRING_DATASOURCE_URL` | `jdbc:postgresql://localhost:5434/element_inventory_db` | Stok veritabanının adresi. |
| `SPRING_DATASOURCE_USERNAME` | `element_inventory` | Veritabanı kullanıcı adı: servisin kendi rolü, yalnız `element_inventory_db`'ye girebilir. |
| `SPRING_DATASOURCE_PASSWORD` | `<yerel-varsayılan>` | Veritabanı parolası (yalnızca yerel geliştirme varsayılanı). |
| `RABBITMQ_HOST` | `localhost` | RabbitMQ sunucusu. |
| `RABBITMQ_PORT` | `5672` | RabbitMQ portu. |
| `RABBITMQ_USERNAME` | `guest` | RabbitMQ kullanıcı adı. |
| `RABBITMQ_PASSWORD` | `<yerel-varsayılan>`| RabbitMQ parolası. |
| `DEFAULT_STOCK_GRAMS` | `100000` | Bir sembol ilk kez yazıldığında (ör. ilk rezervasyonda) kaydedilen ve görülmemiş sembol için `GET` ucunda raporlanan başlangıç stoğu (`inventory.default-stock-grams`). |
| `STOCK_RESTOCK_CRON` | `0 0 4 * * MON` | Haftalık stok takviyesinin zamanı (Spring cron; `inventory.restock-cron`). `-` takviyeyi kapatır. |
| `OUTBOX_POLL_MS` | `500` | `OutboxRelay`'in bekleyen olaylara bakma aralığı (milisaniye). |

## Testler

Katmanlar, sayıları ve hangi testin hangi kuralı koruduğu yukarıda, Tasarım ilkeleri bölümündedir. Dosyalar `inventory-service/src/test/java/com/elementmarket/inventory` altındadır.

- `domain/`: `StockItemTest` satılabilir miktarı, sınırın dahil olmasını, fazla satışın hiçbir şeyi değiştirmeden reddedilmesini, bırakma ile düşmenin rezervasyonun miktarını kullanmasını ve rafın bilmediği bir rezervasyonun kalıcı olarak reddedilmesini sınar. `ReservationTest` durumların tek yönlü olduğunu ve yalnız mezar taşının 0 gram olabildiğini, `GramsTest` ile `SymbolTest` değerlerin sınırlarını gösterir.
- `application/InventoryServiceTest.java`: kullanım durumlarının tamamı bellek içi depoyla (`InMemoryStock`): hangi adım hangi olayı hangi sırayla yazar, ret cümleleri, tekrarların etkisizliği.
- `application/InventoryServiceIntegrationTest.java`: gerçek PostgreSQL'e karşı işlem garantileri. 100 g stoğa eşzamanlı 20 adet 10 g'lık siparişten tam 10'u ayrılır; outbox yazımı başarısız olursa stok, rezervasyon ve mesaj kaydı birlikte geri alınır; her değişim kaydedilen düzeyi bir sonraki sürümle duyurur; bozuk bir raf ne diğerlerinin takviyesini ne de rafın okunmasını durdurur; herkese açık okuma satır yazmaz.
- `application/InventoryConcurrencyTest.java`: gerçek yarışlar. Aynı siparişin iki olayı, ayırma ile bırakma, bırakma ile tamamlanma, aynı satışın iki kopyası, takviyenin beklediği raf; varsayılan yalıtımı REPEATABLE READ olan bir veritabanı; ve rastgele bir yükten sonra raftaki rezervin açık rezervasyonların toplamına eşit olması.
- `infrastructure/InventorySchemaTest.java`: tabloların neyi reddettiği, betik yeniden çalışırken kuralların bir an bile kalkmadığı, eski bir veritabanının açılabildiği.
- `infrastructure/OutboxRelayIntegrationTest.java`: iki kopyanın satırları paylaştığı, onay ile işaret arasında ölen relay'in aynı kimlikle yeniden yolladığı, reddedilen satırın arkasındakileri beklettiği.
- `messaging/InventoryMessageTranslatorTest.java`, `messaging/InventoryListenerTest.java`, `MassTransitMessageTest.java`: hangi mesajın hangi komuta dönüştüğü, hangisinin okunamaz sayıldığı ve komutun doğru kullanım durumuna gittiği.
- `messaging/InventoryMessagingIntegrationTest.java`: bütün servis gerçek RabbitMQ ve PostgreSQL ile. Sipariş yanıtlanır ve düzey duyurulur; okunamayan ya da kalıcı olarak reddedilen mesaj hemen park edilir ve sonrakini bekletmez.
- `web/StockControllerTest.java`: yanıtların biçimi, gramların kesin ondalık yazıldığı ve hataların `application/problem+json` olduğu. Yalnız web katmanı açılır.
- `config/`: `SilentNeighbourSettingsTest` susan veritabanı ve susan broker için konan sınırların gerçekten bağlandığını, `ListenerRetryConfigTest` yeniden deneme ayarının gerçekten bağlandığını (Spring Boot 4 eski `max-attempts` anahtarını hata vermeden yok sayar), `RabbitConfigTest` veritabanı kesintisinde mesajın kuyruğa döndüğünü ve düzey olayının exchange'inin burada tanımlandığını gösterir.
- `ArchitectureTest.java`, `MessagingCopiesInStepTest.java`: katman kuralı ve wallet-service'teki kopyalarla eşitlik. İkincisi, kardeş klasör yoksa (ör. Docker imajı derlenirken) atlanır.

Uçtan uca akış (sipariş, stok ayırma, saga, masadan satış) `deploy/scripts/test-smoke.ps1` ile sınanır.

Çalıştırma (Maven kuruluysa, `inventory-service` klasöründe):

```powershell
mvn -q -B test
```

Maven kurulu değilse Docker ile (PowerShell, `inventory-service` klasöründe):

```powershell
docker run --rm -v "${PWD}:/build" -v element-m2:/root/.m2 -v /var/run/docker.sock:/var/run/docker.sock `
  -e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal -e TESTCONTAINERS_RYUK_DISABLED=true `
  -w /build maven:3.9-eclipse-temurin-21 mvn -q -B test
```

Docker soketi bağlanmazsa entegrasyon testleri hata vermeden atlanır; sonuçta `Skipped` sayısına bakın. Spring Boot 4.1.2, Docker Engine 29 ile uyumlu Testcontainers 2'yi kendisi getirir; `pom.xml`'de ayrı bir sürüm sabitlemesi yoktur.
