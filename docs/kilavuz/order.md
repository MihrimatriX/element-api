# Sipariş servisi (order-service)

> Müşterinin alış emrini doğrular, fiyatlar ve kaydeder. Sonra stok → ödeme → kargo adımlarını bir saga ile sırayla yürütür.

| Özellik | Değer |
|---|---|
| Teknoloji | Node.js 22, TypeScript (ESM), Express 4, pg, amqplib, zod, pino |
| Port | 5003 (host) → 8080 (konteyner, `PORT`) |
| Klasör | `order-service` |
| Veri | PostgreSQL `element_order_db`; tablolar: `orders`, `saga_state`, `outbox_messages`, `processed_messages`, `deleted_customers` |
| Mesajlaşma | yayınlar: OrderSubmittedEvent, UpdateOrderStatusEvent, PaymentRequestedEvent, ShipmentRequestedEvent, AssetsCreditedEvent, OrderCompletedEvent, OrderStockReleaseEvent, PaymentRefundRequestedEvent · dinler: StockReservedEvent, StockReservationFailedEvent, PaymentProcessedEvent, PaymentFailedEvent, ShipmentDispatchedEvent, ShipmentFailedEvent, UserDeletedEvent |

## Ne işe yarar?

Element Market'te "satın al" düğmesine basınca bu servis çalışır. Müşteri bir elementi (ör. 10 g Fe) ya da bir bileşiğini (ör. NaCl) almak istediğinde siparişi bu servis alır, fiyatını hesaplar ve kaydeder. Sonra diğer servislerin adımlarını sırayla başlatır. Paranın (KREDI) defteri wallet-service'te, stok inventory-service'te tutulur. Bu servis yalnızca emir verir ve durumu izler.

Bir istek şöyle akar. Gateway `X-API-Key` anahtarını doğrular ve isteğe `INTERNAL_API_KEY` ile `X-User-Id` başlıklarını ekler. `POST /api/v1/orders` gövdeyi doğrular; `Idempotency-Key` başlığı varsa UUID olmasını ister ve onu sipariş numarası olarak kullanır. Önce kendi veritabanına bakar: bu numarayla kayıtlı bir sipariş varsa hiçbir kardeş servise gitmeden onu döner, böylece catalog ya da inventory kapalıyken de tekrar deneme çalışır. Yoksa catalog-service'ten anlık ask fiyatını, inventory-service'ten satılabilir gramı, compound-service'ten bileşiğin fiyat çarpanını (`priceMult`) aynı anda sorar. Bunlardan birine sorulamıyorsa hiçbir şey yazmadan 503 döner; aynı istek aynı anahtarla biraz sonra yeniden gönderilebilir. Toplamın kredi tavanını (`CREDIT_LIMIT`, varsayılan 50.000 KREDI) aşmadığını ve wallet bakiyesinin yettiğini kontrol eder. Sonra tek bir veritabanı işleminde (transaction) siparişi, saga satırını ve iki olayı (outbox) yazar ve 202 Accepted döner.

Gerisi arka planda olur. Outbox dağıtıcısı olayları RabbitMQ'ya basar. Inventory stoğu ayırır (`StockReservedEvent`), bu servis wallet'tan ödeme ister (`PaymentRequestedEvent`), wallet parayı çeker (`PaymentProcessedEvent`), bu servis kargo ister (`ShipmentRequestedEvent`), shipment gönderir (`ShipmentDispatchedEvent`) ve sipariş Completed olur. Durum sırası Submitted → StockReserved → Shipping → Completed şeklindedir. Herhangi bir adımda hata olursa sipariş Failed olur ve telafi olayları (stoğu bırak, parayı iade et) gönderilir.

Failed bir siparişe geç gelen olay siparişi geri açmaz. Geç `StockReservedEvent` stoğu geri bıraktırır, geç `PaymentProcessedEvent` (ör. zaman aşımından sonra çekilen para) iadeyi yeniden ister. Bir durumda fazla kalan siparişi zaman aşımı süpürücüsü (timeout sweeper) Failed yapar.

Müşteri siparişini iptal edebilir: `POST /api/v1/orders/{id}/cancel`. İptal yeni bir durum değildir; sipariş "Cancelled by customer" sebebiyle Failed olur ve her hatadaki telafi bir kez yollanır. İptal yalnızca kargo istenmeden önce, yani Submitted ve StockReserved durumlarında yapılabilir. Shipping ya da Completed siparişte yanıt 409'dur (`ORDER_NOT_CANCELLABLE`), çünkü shipment-service yola çıkan gönderiyi geri çağıramaz. Sağlıklı bir sipariş bu iki durumu bir saniyeden kısa sürede geçer; iptal asıl olarak bir servis kapalıyken bekleyen siparişler içindir (yoksa durum başına 120 sn'lik zaman aşımı beklenirdi). Gerekçe: [ADR 0008](../adr/0008-order-cancellation-is-a-failed-order.md).

Hesap silinince siparişler de silinir. identity-service silmeyi `UserDeletedEvent` ile duyurur. Bu servis önce hesabı `deleted_customers` tablosuna not eder, sonra o müşterinin bitmemiş siparişlerini durdurur: Submitted, StockReserved ve Shipping siparişler "Account deleted" sebebiyle Failed olur ve telafileri yollanır (müşterinin iptal edemediği Shipping de durdurulur, çünkü gramı teslim alacak hesap kalmamıştır). Silmeyi arka plandaki hesap silici yapar: not edilen hesabın her siparişini, nasıl bitmiş olursa olsun, bütün izleriyle birlikte siler. Bunun için hem duyurunun işlenmesinden hem siparişin bitmesinden 10 dakika geçmesini bekler, çünkü Failed bir siparişe geç gelen stok ya da ödeme yanıtı telafiyi ancak sipariş satırı duruyorsa başlatabilir. Not, silinecek sipariş kalmayınca silinir. Bu yüzden duyurunun ne zaman, kaç kez ya da ne kadar arayla geldiği fark etmez; identity-service'in yarım saat sonraki ikinci duyurusu bu servis için yalnızca yedektir. Neyin ne kadar tutulduğu aşağıdaki tabloda ("Silinen hesap"). Gerekçe: [ADR 0006](../adr/0006-account-deletion-reaches-every-service.md).

PostgreSQL, RabbitMQ ya da bir komşu servis kapanınca servis ayakta kalır: yapabildiğini yapar, yapamadığına 503 ve `Retry-After: 5` döner, bağlantıları kendisi yeniden kurar. Hangi kesintide ne olduğu aşağıda, "Kesintiler" tablosundadır. `docker stop` (SIGTERM/SIGINT) gelince yeni saga mesajı almayı ve yeni arka plan turu başlatmayı bırakır, elindekileri bitirir (kesinti yüzünden bekleyen mesajı denenmiş saymadan kuyruğa geri verir), sonra HTTP sunucusunu, RabbitMQ'yu ve veritabanı havuzunu sırayla kapatır. 8 sn içinde bitmezse zorla çıkar.

Bu servisin yapmadıkları: gerçek tahsilat, KREDI defteri ve holdings (wallet), stok ayırma (inventory), bildirim gönderme (notification), katalog fiyatı üretme (catalog). Sağlık ve bilgi uçları (`/health*`, `/info`, `/api/v1`) gateway üzerinden yayınlanmaz; gateway bu servise yalnızca `/api/v1/orders/**` yolunu yönlendirir.

## Tasarım ilkeleri

**Sınırlı bağlam.** Bu servis "bir alış emri şu anda nerede ve sıradaki adım ne?" sorusunun sahibidir. Siparişin kendisi, durumu, takip numarası ve verildiği andaki fiyatı buradadır. Bakiye, stok, kargo kaydı, katalog fiyatı ve bileşik tarifi buraya ait değildir: başka servisten sorulur, saklanmaz (siparişe yazılan tutar ve formül o anın kaydıdır, sonra değişmez).

| Terim | Anlamı | Koddaki karşılığı |
|---|---|---|
| Sipariş | Bir müşterinin tek ürün için alış emri | `Order` (`src/domain/order.ts`) |
| Durum | Siparişin beklediği adım ya da son hâli | `OrderStatus` = `WaitingStatus` (Submitted, StockReserved, Shipping) ya da `FinishedStatus` (Completed, Failed) |
| Saga olayı | Başka bir servisin satın alma sırasında verdiği yanıt | `SagaEvent` (olay türüne göre ayrılan birleşim tipi) |
| Telafi | Başarısız siparişin geri alınması: stoğu bırak, parayı iade et | `StockReleaseRequested`, `RefundRequested` |
| Gram, KREDI | Dört ondalıklı kesin miktarlar; birbirinin yerine geçemez | `Grams`, `Kredi` (`src/domain/amounts.ts`) |
| Ürün | Elementin kendisi ya da onun bir bileşiği, fiyat çarpanıyla | `Product`, `Compound` (`src/domain/product.ts`) |
| Teklif | Ask ve son fiyat ile satılabilir gram; yalnız o istek için geçerlidir | `Quote` (`src/application/ports.ts`) |
| Teslimat | Broker'ın bir mesajı bir kez getirmesi; tekrarında kimlik aynıdır | `Delivery` |
| Numara ve kodlar | Doğrulanmış metinler; sipariş numarası müşteri numarası yerine verilemez | `OrderId`, `CustomerId`, `ElementSymbol`, `CompoundSlug` (`src/domain/ids.ts`) |

| Komşu | Yön | İlişki |
|---|---|---|
| gateway | çağırır (HTTP) | Müşteriyi tanıtır: `INTERNAL_API_KEY` ve `X-User-Id`. |
| catalog, inventory, compound, wallet | bu servis sorar (HTTP) | Fiyat, satılabilir gram, çarpan ve bakiye. `src/services/siblingServices.ts` yanıtı bu bağlamın tiplerine çevirir; dışarının JSON'u içeri girmez. |
| inventory, wallet, shipment | iki yönlü (olay) | Saga'nın adımları. İstek ve telafi buradan çıkar, yanıtlar `order-service-saga` kuyruğuna gelir. |
| catalog, notification | dinler (olay) | Sipariş ve durum olaylarını izler; bu servis onları beklemez. |
| identity | duyurur (olay) | `UserDeletedEvent`. |

Olayların ortak dili `shared-lib/Events` içindeki C# kayıtlarıdır. `src/contracts/integrationEvents.ts` bu servisin yayınladıklarını TypeScript tipi olarak yazar; `integrationEvents.test.ts` yayınlanan her alanı ve dinlenen olaylardan okunan alanları C# dosyasında arar, yani bir taraf tek başına değişirse test kırılır.

**DDD.** Tek aggregate vardır: `Order`. Durumu dışarıdan atanamaz (`#status` özel alandır); yalnızca `place`, `apply`, `cancel` ve `expire` değiştirir. Hangi olayın hangi durumda ne yaptırdığı tek tablodadır: `REACTIONS` (`src/domain/sagaTransitions.ts`). Tabloda olmayan her çift "geç, tekrar ya da sırasız" sayılır ve yok sayılır. Aggregate her kararında bir alan olayı (domain event) kaydeder; `integrationEventsOf` bunları diğer servislerin beklediği mesajlara çevirir. Böylece mesaj biçimi alan kurallarına karışmaz.

| Durum | Olay | Sonuç |
|---|---|---|
| Submitted | StockReservedEvent | StockReserved olur, ödeme ister (tutar bugünkü tavanı aşıyorsa Failed olur) |
| Submitted | StockReservationFailedEvent | Failed olur, telafi yollar |
| StockReserved | PaymentProcessedEvent | Shipping olur, kargo ister |
| StockReserved | PaymentFailedEvent | Failed olur, telafi yollar |
| Shipping | ShipmentDispatchedEvent | Completed olur, takip numarasını yazar, gramı müşteriye yazdırır |
| Shipping | ShipmentFailedEvent | Failed olur, telafi yollar |
| Failed | StockReservedEvent | Durum değişmez, stoğu bıraktırır |
| Failed | PaymentProcessedEvent | Durum değişmez, iadeyi yeniden ister |

Değer nesneleri `Decimal`, `Grams` ve `Kredi`dir. Para ve gram hiçbir yerde ikili kayan nokta (double) ile hesaplanmaz: 31,1169 × 0,7 × 65 double ile 1415,8189 çıkar, doğrusu 1415,819'dur. Tutar `ask × çarpan × gram` olarak tam hesaplanır ve yalnızca en sonda, wallet-service'in `Money` sınıfı gibi HALF_UP ile dört ondalığa yuvarlanır.

| Değişmez kural | Kodda | Veritabanında | Koruyan test |
|---|---|---|---|
| Gram sıfırdan büyük, en fazla 1.000.000, en fazla 4 ondalık | `parseOrderQuantity`, `Order.place` | `orders_valid` (sıfırdan büyük), `NUMERIC(18,4)` | `order.test.ts`, `app.test.ts` |
| Tutar sıfırdan büyük ve en fazla `CREDIT_LIMIT` (varsayılan 50.000 KREDI) | `isOrderTotalAllowed`; ödeme istenmeden `Order` yeniden bakar | `orders_valid` yalnız sıfırdan büyüğü denetler (tavan için bkz. sınırlar) | `order.test.ts`, `placeOrder.test.ts`, `config.test.ts` |
| Yalnız izinli geçişler; Completed ve Failed son durumdur | `REACTIONS`, `Order.apply` | `orders_valid`, `saga_state_valid` (bilinen beş durum) | `sagaTransitions.test.ts`, `order.test.ts` |
| Telafi Failed'a geçişte bir kez yollanır | `Order` içinde Failed'a giden tek yol | sipariş satırının kilidi | `order.test.ts`, `saga.integration.test.ts` |
| Bir `Idempotency-Key` en çok bir sipariş açar | `PlaceOrder`, `replay` | `orders` birincil anahtarı + `ON CONFLICT DO NOTHING` | `placeOrder.test.ts`, `orders.contract.test.ts` |
| Bir mesaj en çok bir kez etki eder | `OrderSaga.applyEvent` | `processed_messages` birincil anahtarı | `orderSaga.test.ts`, `saga.integration.test.ts` |
| Durum ile olay birlikte yazılır ya da hiç yazılmaz | `OrderStore.inTransaction` | olaylar aynı veritabanında (`outbox_messages`) | `saga.integration.test.ts` |
| Saga satırı siparişsiz kalmaz, onunla silinir | `eraseDeletedAccounts` | `saga_state_order` yabancı anahtarı (`ON DELETE CASCADE`) | `saga.integration.test.ts` |
| Silinen hesabın her siparişi er geç silinir, ama geç bir yanıt ona hâlâ gerek duyabilecekken değil | `OrderSaga.closeAccount`, `eraseDeletedAccounts` | `deleted_customers` (birincil anahtar: müşteri) | `saga.integration.test.ts`, `OrderServiceIntegrationTests` |
| Bileşik yalnızca kendi ana elementinin fiyatıyla satılır | `compoundOf` | yok (yazılmadan reddedilir) | `product.test.ts`, `placeOrder.test.ts` |
| Müşteri yalnızca kendi siparişini görür ve iptal eder | `OrderQueries.find`, `OrderSaga.cancel` | yok | `orderQueries.test.ts`, `orders.contract.test.ts` |

**SOLID ve OOP.** Katmanlar içe doğru bağlıdır: `domain` hiçbir şeyi, `application` yalnızca `domain`i, `contracts` (kablodaki biçim) yalnızca `domain`i içe aktarır; `db`, `messaging`, `services`, `routes` ve `saga` dıştadır. `db`, `messaging`, `services` ve `routes` birbirini içe aktarmaz: örneğin outbox'ı okuyan `src/db`, broker'a yazan işlevi `src/index.ts`ten parametre olarak alır. `saga` ise kuyruk tüketicisinin arayüzünü (`src/messaging/sagaConsumer.ts`) bilir. `src/architecture.test.ts` bunları her testte içe aktarma satırlarından, istisnasız denetler.

- **Tek sorumluluk:** `routes/orders.ts` yalnız HTTP bilir (isteği oku, tek kullanım durumu çağır, sonucu durum koduna çevir); karar `application` ve `domain` içindedir.
- **Açık/kapalı:** yeni bir saga adımı `REACTIONS` tablosuna satır eklemektir. Yeni bir tepki ya da sonuç türü ise birkaç dosyayı değiştirir; `satisfies never` ile biten `switch`ler eksik kalan yeri derleme hatası yapar.
- **Yerine geçme:** kalıtım yalnızca `Amount` → `Grams`/`Kredi` arasındadır ve alt sınıflar davranışı değiştirmez. `OrderStore` için testteki bellek içi sürüm ile PostgreSQL sürümü aynı kullanım durumlarını çalıştırır.
- **Arayüz ayrımı:** yazan kullanım durumları `OrderStore`u, müşteri sayfaları `OrderReader`ı görür; fiyat (`Market`) ile bakiye (`Wallets`) ayrı kapılardır.
- **Bağımlılığın tersine çevrilmesi:** kullanım durumları kapıları (port) tanır, adaptörleri tanımaz. Hangisinin takılacağını yalnızca `src/index.ts` bilir. Ayarlar da oradan geçer: alan kodu ortam değişkeni okumaz, kredi tavanını parametre olarak alır.
- **Kapsülleme:** `Order`ın alanlarını değiştiren bir atama yoktur; kararlar metottur, sonuç `events` ve `status` ile okunur.

| Kapı (port) | Adaptör | Testte |
|---|---|---|
| `OrderStore`, `OrderUnitOfWork` | `PgOrderStore` (`src/db/orderStore.ts`) | `InMemoryOrders`, ayrıca gerçek PostgreSQL |
| `OrderReader` | `PgOrderReader` (`src/db/orderReader.ts`) | `InMemoryOrders`, ayrıca gerçek PostgreSQL |
| `Market`; yanıtı teklif, `"no-price"` / `"unknown"` (yok) ya da `"unavailable"` (sorulamadı) | `HttpMarket` (`src/services/siblingServices.ts`) | sahte nesne; adaptörün kendisi sahte `fetch` ile |
| `Wallets` | `HttpWallets` (aynı dosya) | sahte nesne; adaptörün kendisi sahte `fetch` ile |
| `PublishRows` (outbox → broker) | `OutboxPublisher` (`src/messaging/outboxPublisher.ts`) | broker'ın yanıtını seçen fonksiyon |

**ACID.** Yalıtım düzeyi PostgreSQL'in varsayılanıdır (READ COMMITTED). Bir siparişi değiştiren her işlem önce sipariş satırını `SELECT … FOR UPDATE` ile kilitler; aynı sipariş hakkında iki karar aynı anda verilemez, kilidi önce alan kazanır, öbürü onun sonucunu görür. Kardeş servislere giden hiçbir HTTP çağrısı işlemin içinde değildir.

| Kullanım durumu | İşlem | Kilit ya da yarış koruması | Tekrarı zararsız yapan |
|---|---|---|---|
| Sipariş ver (`PlaceOrder`) | sipariş + saga satırı + 2 olay | aynı numarayı yazan ikinci işlem ilkini bekler, sonra hiçbir şey yazmaz | `Idempotency-Key` = sipariş numarası |
| Saga yanıtı (`OrderSaga.applyEvent`) | mesaj kaydı + yeni durum + olaylar | sipariş satırı kilidi | mesaj kimliği (`processed_messages`) |
| İptal (`OrderSaga.cancel`) | yeni durum + telafi | sipariş satırı kilidi; ödeme yanıtı önce geldiyse 409 | Failed siparişte ikinci iptal bir şey yazmaz |
| Zaman aşımı (`OrderSaga.expire`) | sipariş başına bir işlem | kilit altında durum ve süre yeniden okunur; arada gelen yanıt ya da öbür kopya kazanır | ikinci kez bakıldığında süre geçmiş değildir |
| Hesap kapatma (`OrderSaga.closeAccount`) | önce not, sonra durdurulan her sipariş ayrı işlem | sipariş satırı kilidi | not hesap başına tektir; Failed sipariş yeniden durdurulmaz |
| Hesap silme (`OrderSaga.eraseDeletedAccounts`) | tur başına bir işlem, en çok 500 sipariş | siparişleri kilitler, başkasının kilitlediğini atlar (`SKIP LOCKED`) ve sonraki tura bırakır | olmayan siparişi silmek etkisizdir |
| Outbox dağıtımı (`dispatchOutboxBatch`) | en çok 50 satırı oku, yayınla, işaretle | `pg_try_advisory_xact_lock`: aynı anda tek dağıtıcı | tüketiciler mesaj kimliğini (outbox satır numarası) tanır |
| Açılış (`initDb`) | şema adımları tek işlem; satır sayısıyla büyüyen temizlik ondan sonra ikinci bir işlem | advisory kilit: birlikte açılan kopyalar sırayla | her adım `IF NOT EXISTS` ya da eşdeğeri |

Açılıştaki iki işlem bilerek ayrıdır: `ALTER TABLE`ın kilidi `COMMIT`e kadar okuyucuları da bekletir, bu yüzden eski satırları silmek o kilidin altında yapılmaz.

Süreç satın almanın herhangi bir anında ölürse:

| Ölüm anı | Kalan durum | Nasıl toparlanır |
|---|---|---|
| POST, `COMMIT`ten önce | hiçbir şey yazılmamıştır | İstemci aynı anahtarla yeniden dener, sipariş bir kez açılır. |
| POST, `COMMIT`ten sonra, yanıttan önce | sipariş ve olayları kayıtlıdır | Aynı anahtarla gelen istek 200 ile siparişi alır; saga zaten yürümektedir. |
| Outbox yayınlandı, işaretlenmedi | satır hâlâ bekliyor | Bir sonraki tur aynı mesaj kimliğiyle yeniden yollar; tüketici tekrarı tanır. |
| Saga yanıtı işlenirken, `COMMIT`ten önce | durum ve mesaj kaydı geri alınır | RabbitMQ mesajı yeniden verir, baştan işlenir. |
| `COMMIT`ten sonra, `ack`ten önce | karar kayıtlıdır | Yeniden gelen mesaj `processed_messages` içinde bulunur, yalnızca `ack`lenir. |
| Zaman aşımı süpürmesinin ortasında | işlemi biten siparişler Failed'dır | Sonraki tur kalanlardan devam eder. |
| Hesap kapatmanın ortasında | not ve durdurulan siparişler kayıtlıdır | RabbitMQ duyuruyu yeniden verir, kalan siparişler durdurulur. |
| Hesap silmenin ortasında | o tur geri alınır, not durur | Sonraki tur baştan yapar. |

İşlenemeyen mesaj kaybolmaz. Hata alan mesaj 1 sn sonra deneme sayısı artırılarak kuyruğa geri konur; ilk denemeden sonra dört kez daha başarısız olursa `order-service-saga_failed` kuyruğuna park edilir. Hiçbir denemenin düzeltemeyeceği mesaj (JSON değil ya da sipariş numarası yok) doğrudan oraya gider. Orijinal mesaj, kopyasını broker onaylamadan `ack`lenmez.

**Kesintiler.** Süreç hiçbir kesintide kapanmaz; HTTP portu, servis PostgreSQL ya da RabbitMQ yokken başlatılsa bile hemen açılır. Kapalı bir bağımlılık ile yanlış bir istek ayrı şeylerdir: ilki 503, ikincisi 4xx alır. Bu ayrım hata metninden değil, kapıların döndürdüğü tipten gelir.

| Kapalı olan | `POST /api/v1/orders` | Okuma ve iptal | `/health/ready` | Saga mesajları ve bekleyen siparişler |
|---|---|---|---|---|
| PostgreSQL | En geç 5 saniyede 503. Aynı anahtarla tekrarı güvenlidir. | 503 | 503 | Onaylanmadan ve sayılmadan bekler; dönünce işlenir. |
| RabbitMQ | 202. Olaylar outbox'ta bekler. | 200 | 503 | Broker'daki kuyrukta ve outbox'ta bekler; bağlantı kurulunca kaldığı yerden sürer. |
| catalog | 5 saniyede 503. Kayıtlı siparişin tekrarı 200. | 200 | 200 | Etkilenmez: verilmiş siparişin fiyatı bellidir. |
| inventory | catalog ile aynı. | 200 | 200 | Stok adımı inventory'nin kuyruğunda bekler. 120 saniye Submitted kalan sipariş Failed olur. |
| compound | Bileşik siparişi 5 saniyede 503; saf element 202. | 200 | 200 | Etkilenmez. |
| wallet | 202, ama 5 saniyeye kadar geç: bakiye sorulamaz, kararı ödeme adımı verir. | 200 | 200 | Ödeme isteği wallet'ın kuyruğunda bekler. 120 saniye StockReserved kalan sipariş Failed olur, stok bırakılır; sonradan çekilen para iade edilir. |
| shipment | 202 | 200 | 200 | 180 saniye Shipping kalan sipariş Failed olur, stok bırakılır ve para iade edilir. |

Veritabanı kesintisi mesajın suçu değildir, bu yüzden denemelerinden sayılmaz. Eldeki mesajlar (en çok 16) onaylanmadan bekler, gerisi kuyrukta durur, hepsi veritabanı dönünce işlenir. Kesintiyi bekleyen her şey (mesajlar, arka plan işçileri, açılış) tek bir yoklamayı paylaşır (`DatabaseOutages`): veritabanına 2 saniyede bir sorulur ve bekleyiş, ne kadar sürerse sürsün, loga iki satır yazar: biri başında, biri sonunda. Durdurulan bir konteynerin adı DNS'ten de silinir (`EAI_AGAIN`, `ENOTFOUND`); bu da kesinti sayılır. Yanlış parola ya da eksik veritabanı kesinti değildir: beklemek düzeltmez, servis açılmaz ve çıkar.

Broker yokken sipariş almak güvenlidir, çünkü sipariş ve olayları aynı işlemde yazılır ve para ancak saga yürüyünce çekilir. Bekleyen siparişi müşteri iptal edebilir. Kesinti siparişin süresinden de sayılmaz: süpürücü 10 saniyeden fazla geciktiyse önce bekleyen her siparişe süresini baştan verir, yoksa yanıtı kuyrukta duran sipariş geri bağlanır bağlanmaz Failed olurdu.

**Silinen hesap.** Bu servis silinen bir kullanıcı hakkında yalnızca şunları, şu kadar süre tutar:

| Ne | Nerede | Ne zamana kadar |
|---|---|---|
| Kullanıcı numarası ve duyurunun zamanı | `deleted_customers` | Siparişi kalmayana kadar, en az 10 dakika. Duyuru yarım saat sonra yinelenince numara bir 10 dakika daha durur. |
| Siparişler; saga satırları, mesaj kayıtları ve olaylarıyla | `orders`, `saga_state`, `processed_messages`, `outbox_messages` | Duyurunun işlenmesinden ve siparişin bitmesinden (hangisi sonraysa) 10 dakika sonrasına kadar; bir sonraki tur (`SAGA_SWEEP_MS`, 5 sn) siler. Olayları henüz yollanmamış sipariş, broker dönüp onları alana kadar bekler. |
| İşlenemeyip park edilmiş mesajlar | `order-service-saga_failed` kuyruğu | Biri kuyruğu boşaltana kadar. |

Duyuru geldiğinde süren sipariş hemen durdurulduğu için süre normalde duyurudan sonra 10 dakikadır. Gateway'in kısa süreli anahtar önbelleği yüzünden silmeden hemen sonra kaçan bir sipariş de not sayesinde silinir: sagası biter, 10 dakika sonra o da gider. Servisin kendi log satırları hesap numarasını değil, yalnızca sayıları yazar.

**TDD.** Her kural en ucuz katmanda bir kez sınanır; veritabanı testleri yalnızca veritabanının yaptığı işi (kilit, geri alma, kısıt, sıra) kanıtlar.

| Katman | Dosyalar | Test | Ne gerekir |
|---|---|---|---|
| Alan kuralları | `src/domain/*.test.ts` | 38 | hiçbir şey |
| Kullanım durumları | `src/application/*.test.ts` | 27 | bellek içi kapılar |
| Adaptörler ve HTTP kenarı | `src/*.test.ts` (saga ve mimari hariç), `src/contracts`, `src/messaging`, `src/saga`, `src/services`, `src/db` içindeki birim testleri | 82 | hiçbir şey |
| Mimari | `src/architecture.test.ts` | 6 | hiçbir şey |
| HTTP sözleşmesi | `src/routes/orders.contract.test.ts` | 16 | PostgreSQL |
| İşlemler, yarışlar ve kopan bağlantılar | `src/saga.integration.test.ts`, `src/db/outboxDispatcher.integration.test.ts`, `src/db/pool.integration.test.ts`, `src/db/schema.integration.test.ts` | 43 | PostgreSQL |
| Derlenmiş süreç + gerçek RabbitMQ | `deploy/tests/Element.Services.IntegrationTests` içindeki `OrderServiceIntegrationTests`, `SagaFlowIntegrationTests` | 13 | Docker, .NET SDK |

Yeni bir kural önce kırmızı testle başlar. Fiyat yuvarlaması bu serviste şöyle düzeltildi:

1. Kuralı en iç katmanda örnekle yaz (`src/domain/amounts.test.ts`): `assert.equal(forLine(31.1169, 0.7, 65), 1415.819)`.
2. Yalnız o dosyayı çalıştır ve doğru sebeple kırıldığını gör: `1415.8189 !== 1415.819`.
3. En az kodla yeşile çevir: `Kredi.forLine` çarpımı `Decimal` ile yapar, bir kez yuvarlar.
4. Kural dışarıdan görünüyorsa sözleşmeye bir test ekle (`rounds a price tie up…`), sonra kodu sadeleştir ve bütün testleri koş.

```bash
cd order-service
npx tsx --test src/domain/amounts.test.ts   # tek dosya, kırmızı → yeşil
npm run check && npm test                   # tip denetimi ve bütün testler
```

Saga'ya adım eklerken sıra aynıdır: `sagaTransitions.test.ts` içindeki tabloya satır, `REACTIONS`a satır, `order.test.ts` içinde yollanan olaylar, yeni bir mesaj varsa `integrationEvents.test.ts` içinde tam gövdesi.

**Bilinen sınırlar ve bilinçli tercihler.**

- `Idempotency-Key` isteğe bağlıdır. Anahtarsız istek yanıt alamadan yeniden yollanırsa ikinci bir sipariş açılır.
- Broker yokken alınan sipariş verildiği andaki fiyatla kalır; saga saatler sonra yürüse de tutar değişmez.
- Kesintinin siparişin süresinden sayılmaması, süreç ayakta kaldıysa geçerlidir. Servis kesinti sırasında yeniden başlatılırsa süresi geçmiş siparişler ilk süpürmede Failed olur ve telafileri yollanır.
- PostgreSQL yokken `docker stop` birkaç saniye sürer, çünkü süren bağlantı denemesi ve isim sorgusu yarıda kesilemez. Docker bu arada süreci öldürürse (çıkış kodu 137) bir şey kaybolmaz: onaylanmamış mesajlar kuyruğa döner.
- Tanınmayan her sunucu hatası da 503 alır, 500 değil. Ayrımı log yapar: asıl hata orada yazılıdır.
- Süre sınırı bağlantı kurmayadır, çalışan sorguya değil. PostgreSQL kapanmadan donarsa (bağlantı açık, yanıt yok) zaten açık bir bağlantıya düşen istek yanıtı bekler ve gateway 30 saniyede 504 döner; yeni bağlantı isteyenler 4 saniyede 503 alır.
- Yavaş ama açık komşularda en kötü yanıt yaklaşık 10 saniyedir: fiyat, stok ve bileşik birlikte en çok 5 saniye, bakiye ondan sonra en çok 5 saniye bekletir.
- Stok ve bakiye ön kontrolü söz değildir: asıl kararı saga içinde inventory ve wallet verir. Wallet bakiyeyi söyleyemezse sipariş yine kabul edilir ve ödeme adımında sonuçlanır.
- Olaylar en az bir kez teslim edilir, tam bir kez değil. Bir olayın iki kez gelmesi tüketicinin tanıması gereken normal bir durumdur.
- Outbox'ı aynı anda tek kopya dağıtır. İkinci kopya hız kazandırmaz, yedek olur; karşılığında durum olayları karar sırasıyla çıkar.
- Kredi tavanı veritabanı kısıtı değildir: ayardır, ayrıca `CHECK` güncellemede de çalışır ve tavan düşmeden önceki bir sipariş o zaman Failed bile yapılamazdı.
- `CREDIT_LIMIT`i wallet-service de okur. Compose ikisine aynı değeri verir; servisler ayrı çalıştırılırsa iki değerin aynı olduğunu kimse denetlemez. Wallet'taki daha düşükse sipariş kabul edilir, ödeme adımında "Credit limit exceeded" ile Failed olur.
- Kısıtlar `NOT VALID` eklenir: yeni yazmaları denetler, eski satır açılışı durdurmaz. `orders_valid` kuralına uymayan eski bir satır ise artık güncellenemez.
- `saga_state`, siparişin müşteri, sembol, gram ve tutar sütunlarını da taşır. Bunlar ilk sürümden kalmadır; yazılır ama okunmaz.
- Eski `processed_messages` (30 gün) ve yayınlanmış outbox satırları (7 gün) yalnızca açılışta silinir.
- Beş denemede de işlenemeyen bir `UserDeletedEvent` park kuyruğunda kalır. Yarım saat sonraki duyuru ikinci bir şanstır; o da park edilirse siparişler ancak mesaj kuyruğa geri konunca silinir.
- `deleted_customers` tablosundan önceki sürümün geride bıraktığı siparişler açılışta "Account deleted" sebebinden bulunur ve silinir. O gün durdurulacak siparişi olmayan, yalnızca yeni bitmiş siparişi olan bir hesap bundan tanınamaz.
- Sipariş, hesap silme duyurusu bu servise ulaşmadan hemen önce tamamlanır ve wallet hesabı çoktan silmişse `AssetsCreditedEvent` wallet'ın `_failed` kuyruğuna park edilir (saniyenin altında bir yarış).
- `balanceElx` ve `INSUFFICIENT_ELX` eski kablo adlarıdır; değer KREDI'dir.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/health/live` | Herkese açık | Sürecin ayakta olduğunu söyler; bağımlılıklara bakmaz, hep 200 döner. |
| GET | `/health/ready` | Herkese açık | PostgreSQL ve RabbitMQ'yu yoklar; hepsi sağlıklıysa 200, değilse 503 ve `Retry-After: 5` döner. Tablolar kurulana kadar da 503'tür. |
| GET | `/health` | Herkese açık | `/health/ready` ile aynı yanıtı verir (Docker sağlık kontrolü bunu kullanır). |
| GET | `/info` | Herkese açık | Servis adı, sürümü, ortamı ve ana bağlantıları döner. |
| GET | `/api/v1` | Herkese açık | Siparişler, arama, istatistik ve sağlık bağlantılarını listeleyen küçük keşif belgesi. |
| POST | `/api/v1/orders` | API anahtarı (gateway) + İç servis anahtarı + `X-User-Id` | Alış emri verir: 202 kabul, 200 aynı `Idempotency-Key` tekrarı, 400 geçersiz istek, bulunamayan fiyat ya da bileşik veya tavanı aşan tutar, 402 bakiye yetersiz (`INSUFFICIENT_ELX`), 409 stok yetersiz (`availableStock`) veya anahtar başka siparişe ait, 503 (`Retry-After: 5`) fiyat, stok, bileşik ya da veritabanı o an sorulamıyor. 503'ten sonra aynı anahtarla yeniden gönder: hiçbir şey yazılmamıştır; bağlantı tam yazma anında koptuysa sipariş kayıtlı olabilir ve aynı anahtar onu döner. |
| GET | `/api/v1/orders` | API anahtarı (gateway) + İç servis anahtarı + `X-User-Id` | Kullanıcının en yeni 100 siparişini yeniden eskiye listeler (daha eskiler `/search` ile sayfalanır). |
| GET | `/api/v1/orders/search` | API anahtarı (gateway) + İç servis anahtarı + `X-User-Id` | `status`, `elementSymbol`, `q` (sipariş no veya sembolde arar, en fazla 64 karakter), `page`, `pageSize` (en fazla 100) ile filtreli ve sayfalı arama; `q` çok uzunsa veya sayfa değeri geçersizse 400. |
| GET | `/api/v1/orders/stats` | API anahtarı (gateway) + İç servis anahtarı + `X-User-Id` | Duruma göre sipariş sayıları, toplam sipariş ve harcanan toplam KREDI. |
| GET | `/api/v1/orders/{id}` | API anahtarı (gateway) + İç servis anahtarı + `X-User-Id` | Tek siparişi döner; başka kullanıcının siparişi veya geçersiz id için 404. |
| POST | `/api/v1/orders/{id}/cancel` | API anahtarı (gateway) + İç servis anahtarı + `X-User-Id` | Kargo istenmemiş (Submitted, StockReserved) siparişi iptal eder: 200 ve Failed durumundaki sipariş (zaten Failed ise de 200, tekrar zararsızdır), 409 sipariş Shipping ya da Completed ise (`reason: ORDER_NOT_CANCELLABLE`, `orderStatus`), 404 başka kullanıcının siparişi veya geçersiz id. Gövde istemez. |
| Herhangi | Veritabanı isteyen her yol | Yukarıdaki gibi | PostgreSQL yokken en geç 5 saniyede 503 ve `Retry-After: 5`. |
| Herhangi | Tanımsız her yol | Herkese açık | problem+json biçiminde 404 (`Not found.`) döner; Express'in HTML "Cannot GET" sayfası gösterilmez. |

## Mesajlar

| Yön | Olay | Ne zaman | Ne yapar |
|---|---|---|---|
| Yayınlar | OrderSubmittedEvent | Sipariş kaydedildiğinde (`POST /api/v1/orders`) | inventory-service stoğu ayırır. |
| Yayınlar | UpdateOrderStatusEvent | Her durum değişikliğinde (Submitted, StockReserved, Shipping, Completed, Failed) | notification-service müşteriye durum bildirimi yollar. Failed'da sebep `errorMessage` alanındadır (iptalde "Cancelled by customer"). |
| Yayınlar | PaymentRequestedEvent | Sipariş StockReserved olduğunda (toplam tavanı aşmıyorsa) | wallet-service tutarı müşterinin bakiyesinden çeker. |
| Yayınlar | ShipmentRequestedEvent | Ödeme onaylanıp sipariş Shipping olduğunda | shipment-service gönderiyi hazırlar. |
| Yayınlar | AssetsCreditedEvent | Sipariş Completed olduğunda | wallet-service alınan gramı müşterinin varlıklarına (holdings) ekler. |
| Yayınlar | OrderCompletedEvent | Sipariş Completed olduğunda | inventory-service ayrılan stoğu kesinleştirir; catalog-service de dinler. |
| Yayınlar | OrderStockReleaseEvent | Sipariş Failed olduğunda (iptal dahil) ve Failed siparişe geç gelen StockReservedEvent'te | inventory-service ayrılan stoğu geri bırakır (telafi). |
| Yayınlar | PaymentRefundRequestedEvent | Sipariş Failed olduğunda (iptal dahil) ve Failed siparişe geç gelen PaymentProcessedEvent'te | wallet-service çekilmiş KREDI varsa iade eder (telafi; wallet tarafında sipariş başına idempotent). |
| Dinler | StockReservedEvent | inventory stoğu ayırdığında | Submitted ise StockReserved'a geçer ve ödeme ister (tavan aşılırsa Failed); sipariş zaten Failed ise stoğu geri bıraktırır. |
| Dinler | StockReservationFailedEvent | inventory stok ayıramadığında | Submitted ise Failed yapar ve telafi olaylarını yollar. |
| Dinler | PaymentProcessedEvent | wallet tutarı çektiğinde | StockReserved ise Shipping'e geçer ve kargo ister; sipariş zaten Failed ise (ör. zaman aşımından sonra gelen tahsilat) durumu değiştirmeden iadeyi yeniden ister. |
| Dinler | PaymentFailedEvent | wallet tutarı çekemediğinde | StockReserved ise Failed yapar (sebep yoksa "Payment failed") ve telafi yollar. |
| Dinler | ShipmentDispatchedEvent | shipment gönderiyi çıkardığında | Shipping ise takip numarasını kaydeder, Completed yapar, AssetsCredited + OrderCompleted yollar. |
| Dinler | ShipmentFailedEvent | shipment gönderemediğinde | Shipping ise Failed yapar ve telafi olaylarını yollar. |
| Dinler | UserDeletedEvent | identity-service bir hesabı sildiğinde ve yaklaşık yarım saat sonra bir kez daha | Hesabı `deleted_customers`a not eder, bitmemiş siparişlerini Failed yapıp telafilerini yollar. Siparişleri 10 dakika sonra hesap silici siler; tekrarı zararsızdır. |

Olaylar MassTransit JSON zarfıyla taşınır; exchange adı `Element.Shared.Events:<OlayAdı>` biçimindedir (fanout) ve zarftaki `messageId` outbox satırının numarasıdır. Dinlenen olaylar `order-service-saga` kuyruğuna bağlanır. İlk deneme ve 4 tekrar da başarısız olursa mesaj `order-service-saga_failed` kuyruğuna park edilir (veritabanının kapalı olması başarısız deneme sayılmaz); okunamayan ya da sipariş numarası taşımayan mesaj tekrar denenmeden oraya gider. Saga'nın kullanmadığı bir olay türü yok sayılır.

## Kod haritası

### `src/index.ts`
Bileşim kökü (composition root): hangi kapının arkasında hangi adaptörün durduğunu bilen tek yer. Servisi başlatır ve kapatır.

| Fonksiyon | Ne yapar |
|---|---|
| `main()` | Açılış sırası: önce HTTP sunucusu, sonra şema (PostgreSQL yoksa onu bekler), RabbitMQ bağlantısı ve üç arka plan işçisi (outbox dağıtıcısı, zaman aşımı süpürücüsü, hesap silici). İlk ikisi yalnızca broker bağlıyken çalışır. Beklemekle düzelmeyen bir açılış hatasında 1 ile çıkar. |
| `shutdown(signal)` (`main` içinde) | Kesinti beklemelerini keser, tüketicinin elindeki mesajları ve arka plan işçilerinin süren turunu bitirmesini bekler, sonra HTTP sunucusunu, RabbitMQ'yu ve havuzu kapatıp 0 ile çıkar; hata olursa veya `SHUTDOWN_TIMEOUT_MS` (8 sn) dolarsa 1 ile çıkar. |

### `src/app.ts`
HTTP uygulamasını kurar, dinlemeye başlatmaz; testler de aynı uygulamayı kullanır.

| Fonksiyon | Ne yapar |
|---|---|
| `createApp(dependencies)` | helmet, 32 KB JSON sınırı, loglama, sağlık ve keşif uçları, sipariş rotaları, JSON 404 ve hata yakalayıcıyı sırayla bağlar. |

### `src/config.ts`
Ortam değişkenlerini bir kez okuyup `config` nesnesine koyar; üretimde zayıf iç anahtarla açılışı engeller.

| Fonksiyon | Ne yapar |
|---|---|
| `intFromEnv(name, fallback)` | Negatif olmayan tam sayı okur; yoksa ya da boşsa varsayılanı kullanır, bozuk değerde açılışı durdurur (NaN bir zaman aşımını sessizce kapatır ya da tarama aralığını 1 ms yapardı). |
| `krediFromEnv(name, fallback)` | Sıfırdan büyük bir KREDI tutarı okur; yoksa ya da boşsa varsayılanı kullanır, bozuk ya da sıfır değerde açılışı durdurur. |
| (modül sonu kontrolü) | `NODE_ENV=production` iken `INTERNAL_API_KEY` 32 karakterden kısaysa, geliştirme değeriyse ya da örnek dosyadan kopyalanmışsa (`replace-with`) servisi durdurur. |

### `src/databaseOutage.ts`
Kapalı bir veritabanı ile yanlış bir istek ya da mesajı ayırır ve kesintinin geçmesini bekler.

| Fonksiyon | Ne yapar |
|---|---|
| `isAnswerOverdue(err)` | Bir sorgu süresinde yanıtlanmadıysa doğru döner. O bağlantı artık kullanılamaz: hâlâ bir yanıt borçludur. |
| `isDatabaseOutage(err)` | Hata "şu an ulaşılamıyor, açılıyor, kapanıyor, dolu ya da susuyor" türündense doğru döner; DNS'te bulunamayan ad da buna girer. Yanlış parola, eksik veritabanı, kilitlenme ya da SQL hatası için yanlış döner. |
| `DatabaseOutages.outlast(work)` | İşi çalıştırır, kesinti böldüyse veritabanı dönünce baştan çalıştırır; bu yüzden iş tekrarlanabilir olmalıdır. Başka hataları olduğu gibi iletir. Bekleyenlerin hepsi 2 saniyelik tek yoklamayı paylaşır; servis kapanırken beklemeyi bırakır. |

### `src/domain/order.ts`
`Order` aggregate'i: bir siparişin durumu ve onu değiştiren kurallar. Saf TypeScript; veritabanı, RabbitMQ veya HTTP içe aktarmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `Order.place(facts, creditLimit)` | Yeni siparişi Submitted durumunda kurar, `StatusChanged` ve `OrderPlaced` kaydeder; gram veya tutar geçersizse `InvalidOrderError` fırlatır. |
| `Order.restore(facts, status, trackingNumber)` | Depodan yüklenen siparişi kurar; yeniden doğrulamaz, böylece eski bir satır da sagasını bitirebilir. |
| `apply(event, creditLimit)` | Saga olayının `REACTIONS` tablosundaki karşılığını yapar; duruma uymayan olayda hiçbir şey değişmez. Ödeme isteyecekken tutar bugünkü tavanı aşıyorsa siparişi tavanı yazan bir sebeple Failed yapar. |
| `cancel(by)` | `"customer"` için Submitted ve StockReserved'da, `"account-deleted"` için bitmemiş her durumda siparişi Failed yapar. Sonuç: `"cancelled"`, zaten Failed ise `"already-failed"`, geç kaldıysa `"too-late"`. |
| `expire()` | Bekleyen siparişi "Saga timed out in state …" sebebiyle Failed yapar; bitmiş siparişte `false` döner. |
| `status`, `trackingNumber`, `failureReason`, `statusChanged`, `events` | Kararın sonucu: yalnızca okunur. `events` yollanacak olayları karar sırasıyla verir. |
| `isOrderTotalAllowed(total, creditLimit)` | Tutar sıfırdan büyük ve tavan (dahil) içindeyse doğrudur. |
| `isOrderQuantityAllowed(grams)` | Gram sıfırdan büyük ve `MAX_ORDER_GRAMS` (1.000.000 g) içindeyse doğrudur. |
| `parseOrderQuantity(value)` | JSON sayısını `Grams`a çevirir; dört ondalıktan ince ya da sınır dışı değerde `null`. 0,1 + 0,2 gibi ikili gürültüyü kastedilen değere yuvarlar. |

### `src/domain/sagaTransitions.ts`
Durumlar, saga olayları ve hangi durumda hangi olayın ne yaptırdığı.

| Fonksiyon | Ne yapar |
|---|---|
| `sagaReaction(status, event)` | `REACTIONS` tablosundaki tepkiyi döner; tabloda yoksa ya da durum bu sürümün bilmediği bir kelimeyse `"ignore"`. |
| `sagaCanTimeOut(status)` | Başka bir servisi bekleyen durumlarda doğru: Submitted, StockReserved, Shipping. |
| `sagaCustomerCanCancel(status)` | Müşterinin iptal edebildiği durumlarda doğru: Submitted, StockReserved. Web arayüzündeki `canCancelOrder` bunun kopyasıdır; ikisi birlikte değişir. |

### `src/domain/amounts.ts`
Değer nesneleri `Grams` ve `Kredi`: negatif olmayan, dört ondalıklı kesin miktarlar.

| Fonksiyon | Ne yapar |
|---|---|
| `Grams.of(value)` / `Kredi.of(value)` | Sayı, metin ya da `Decimal`den kurar, dört ondalığa HALF_UP yuvarlar; negatif ya da sayı olmayan değerde hata fırlatır. |
| `Kredi.forLine(ask, priceMult, grams)` | Satır tutarı: ask × çarpan × gram, en sonda bir kez yuvarlanır. |
| `equals`, `isGreaterThan`, `isPositive`, `plus` | Tam sayı (on binde bir birim) üzerinde kesin karşılaştırma ve toplama. |
| `toString()` / `toNumber()` | Veritabanı için dört ondalıklı metin; JSON için sayı. |

### `src/domain/decimal.ts`
Kesin ondalık sayı (`BigInt` basamaklar + ölçek).

| Fonksiyon | Ne yapar |
|---|---|
| `Decimal.parse(value)` | Sayıyı ya da NUMERIC metnini okur; yok, negatif, NaN ya da sayı değilse `null`. |
| `times(other)` | Kayıpsız çarpar. |
| `toUnits(scale)` | İstenen ondalığa HALF_UP yuvarlanmış tam birim sayısını döner. |

### `src/domain/ids.ts`
Doğrulanmış kimlik ve kod tipleri. Bir değer bu tipe yalnızca kendi `parse…` fonksiyonundan geçerek girer; tek istisna veritabanından okunan satırdır.

| Fonksiyon | Ne yapar |
|---|---|
| `parseOrderId(value)` / `parseCustomerId(value)` | UUID ise PostgreSQL'in yazdığı gibi küçük harfe çevirir, değilse `null`. |
| `parseElementSymbol(value)` | 1–3 harfi büyük harfe çevirir ("AU"). |
| `parseCompoundSlug(value)` | Küçük harf, rakam ve tireden oluşan en çok 64 karakteri kabul eder. |
| `isUuid(value)` | Herhangi bir sürümden UUID metni mi? |

### `src/domain/product.ts`
Siparişin ne satın aldığı: element ya da bileşiği.

| Fonksiyon | Ne yapar |
|---|---|
| `requestedCompound(slug, symbol)` | "elemental", yalın sembol ("fe") ve "elemental-fe" yazımlarını `null` (saf element) yapar; aynı siparişin başka yazımla tekrarı böylece aynı sipariş sayılır. |
| `pureElement(symbol)` | Elementi kendi ask fiyatıyla (çarpan 1) ürün yapar. |
| `compoundOf(symbol, compound)` | Bileşiği ürün yapar; başka elemente aitse ya da ana elementi yazmıyorsa `null`. Pahalı bir bileşik ucuz bir elementin fiyatıyla alınamaz. |

### `src/application/ports.ts`
Kullanım durumlarının dışarıdan istedikleri: `Market`, `Wallets`, `OrderStore`, `OrderUnitOfWork`, `OrderReader` ve onların veri tipleri (fonksiyon yok).

### `src/application/placeOrder.ts`
Kullanım durumu: alış emrini fiyatla, denetle, kaydet.

| Fonksiyon | Ne yapar |
|---|---|
| `PlaceOrder.execute(command)` | Önce kendi deposuna bakar: anahtarın siparişi varsa onu döner, depo yoksa komşuları hiç bekletmeden hata verir. Sonra teklifi ve ürünü sorar, stok, tavan ve bakiyeyi denetler, siparişi tek işlemde kaydeder. Sonuç bir birleşim tipidir: accepted, replayed, key-reused, no-market-price, market-unavailable (fiyat, stok ya da bileşik sorulamadı), insufficient-stock, unknown-compound, total-not-allowed (geçerli tavanla), insufficient-credits. |
| `replay(existing, request)` | Aynı müşteri, element, gram ve bileşikse eski siparişi, değilse `key-reused` döner. |

### `src/application/orderSaga.ts`
Verilmiş bir siparişi ilerleten kullanım durumları. Sıra hep aynıdır: kilitle, `Order` karar versin, durumu ve olayları birlikte yaz.

| Fonksiyon | Ne yapar |
|---|---|
| `applyEvent(orderId, event, delivery)` | Başka bir servisin yanıtını bir kez uygular; bilinmeyen siparişin olayını yok sayar. |
| `cancel(orderId, customerId)` | Müşterinin iptali; sipariş yoksa ya da başkasınınsa `"not-found"`. |
| `findOverdue()` | Süresi geçmiş sagaları listeler. |
| `restartDeadlines()` | Bekleyen her siparişe, içinde bulunduğu durumun süresini baştan verir; kaç tane olduğunu döner. |
| `expire(saga)` | Süreyi kilit altında yeniden denetler, hâlâ geçmişse siparişi Failed yapar. |
| `closeAccount(customerId)` | Silinen hesabı not eder ve bitmemiş siparişlerini durdurur; kaç tane olduğunu döner. |
| `eraseDeletedAccounts()` | Not edilmiş hesapların, en az `ERASE_SETTLED_AFTER_SECONDS` (600 sn) önce bitmiş siparişlerini ve işi biten notları siler; kaç sipariş olduğunu döner. |

### `src/application/orderQueries.ts`
Müşterinin kendi siparişleri hakkında okudukları.

| Fonksiyon | Ne yapar |
|---|---|
| `find(orderId, customerId)` | Tek sipariş; başkasınınki yok sayılır. |
| `recent(customerId)` | En yeni 100 sipariş. |
| `search(search)` | Filtreli ve sayfalı arama. |
| `stats(customerId)` | Duruma göre sayılar, toplam ve harcanan KREDI; Failed siparişin parası harcanmış sayılmaz. |

### `src/routes/orders.ts`
Müşteri sipariş uçları (`/api/v1/orders`). Her işleyici isteği okur, tek kullanım durumu çağırır ve sonucu durum koduna çevirir.

| Fonksiyon | Ne yapar |
|---|---|
| `createOrdersRouter(useCases, internalApiKey)` | Bütün uçları yetki kontrolünün arkasına kurar. |
| `orderJson(order)` | Siparişi herkese açık JSON'a çevirir; ürün etiketi olmayan eski siparişte etiketi formül ya da sembol ve gramdan üretir. |
| `intInRange(value, fallback, max)` | Sayfa değerlerini okur; yoksa varsayılan, geçersizse `null`. |

### `src/routes/apiInfo.ts`
`GET /api/v1` keşif belgesi: sipariş, arama, istatistik ve sağlık bağlantıları.

### `src/schemas.ts`
`POST /api/v1/orders` gövdesinin zod şeması. Neyin geçerli olduğunu alan kodunun `parse…` fonksiyonları söyler; şema onları alanlara bağlar.

| Fonksiyon | Ne yapar |
|---|---|
| `createOrderBodySchema` | `elementSymbol`, `quantity` ve isteğe bağlı `compoundSlug` alanlarını doğrular, alan tipleriyle döner. |
| `parsedBy(parse, message)` | Bir alan ayrıştırıcısını zod alanına çevirir. |

### `src/http.ts`
HTTP yardımcıları.

| Fonksiyon | Ne yapar |
|---|---|
| `asyncRouter()` | İşleyicileri async olabilen bir Express Router üretir (Express 4 reddedilen promise'i kendisi iletmez). |
| `problem(res, status, detail, extra)` | `application/problem+json` hata yanıtı; eski istemciler için aynı metni `error` alanına da koyar. Her 503'e `Retry-After: 5` ekler. |
| `temporarilyUnavailable(res)` | "İstekte yanlış bir şey yok, biraz sonra yeniden dene" yanıtı: diğer servislerle aynı metinle 503. |
| `httpErrorHandler(err, req, res, next)` | Bozuk JSON 400, büyük gövde 413, diğer istemci hataları kendi 4xx koduyla; kalan her hata ayrıntısız 503 (`temporarilyUnavailable`). Asıl hata yalnızca loga yazılır. |

### `src/httpAuth.ts`
Müşteri uçlarının yetki kontrolü.

| Fonksiyon | Ne yapar |
|---|---|
| `requireCustomer(internalApiKey)` | Ara katman: iç anahtar ve geçerli `X-User-Id` yoksa 401 ile bitirir. |
| `customerOf(res)` | Kontrolden geçmiş isteğin müşterisi. |
| `keysMatch(provided, expected)` | İki anahtarı sabit sürede karşılaştırır; boş anahtar hiçbir zaman eşleşmez. |

### `src/ops.ts`
Sağlık ve servis bilgisi uçları.

| Fonksiyon | Ne yapar |
|---|---|
| `registerOpsEndpoints(app, checkHealth)` | `/health/live`, `/health/ready`, `/health` ve `/info` uçlarını ekler; sağlıksız yanıt 503 ve `Retry-After: 5` taşır. |

### `src/health.ts`
Bağımlılık yoklaması ve sağlık yanıtının biçimi.

| Fonksiyon | Ne yapar |
|---|---|
| `runHealthChecks(probes)` | Her yoklamayı çalıştırıp süresini ölçer; biri hata fırlatırsa rapor `Unhealthy` olur ve hangisi olduğu görünür. |

### `src/services/siblingServices.ts`
Kardeş servislerin HTTP adaptörleri. 404 "böyle bir şey yok" demektir. Ağ hatası, 5 sn zaman aşımı, başka bir hata kodu ve JSON olmayan gövde ise hiçbir şey söylemez: `"unavailable"`.

| Fonksiyon | Ne yapar |
|---|---|
| `HttpMarket.quote(symbol)` | Fiyatı catalog'dan, satılabilir gramı inventory'den alır. Sembol yoksa ya da pozitif son fiyatı yoksa `"no-price"`; ask yoksa satılacak bir şey de yoktur (0 g). İkisinden biri yanıt veremiyorsa `"unavailable"`; catalog'daki stok kopyası inventory'nin yerine geçmez. |
| `HttpMarket.compound(slug)` | Bileşiğin formülünü, ana elementini ve çarpanını alır; bileşik yoksa ya da çarpanı pozitif değilse `"unknown"`, sorulamıyorsa `"unavailable"`. |
| `HttpWallets.balanceOf(customerId)` | Bakiyeyi (`balanceElx`) sorar; okunamıyorsa sıfır değil, `null` der ve kararı ödeme adımı verir. |

### `src/db/schema.ts`
Tabloları, sonradan eklenen sütunları, kısıtları ve indeksleri açılışta kurar.

| Fonksiyon | Ne yapar |
|---|---|
| `initDb(pool)` | Şema adımlarını tek işlemde, temizliği ondan sonra ikinci bir işlemde yürütür; ikisi de advisory kilit altındadır (`inTurn`), birlikte açılan kopyalar sırayla geçer. Yarım şema kalmaz, uzun bir temizlik de çalışan kopyaların okumalarını bekletmez. Eski veritabanında da güvenle çalışır. |
| `addConstraints(client)` | `orders_valid`, `saga_state_valid` ve `saga_state_order` kısıtlarını `NOT VALID` olarak ekler. |
| `createIndexes(client)` | Bekleyen outbox satırları, saga son tarihi ve müşteri okumaları (`customer_id, created_at DESC`) için indeksler. |
| `deleteExpiredRows(client)` | 30 günden eski mesaj kayıtlarını ve 7 günden eski yayınlanmış olayları siler. |
| `noteEarlierDeletions(client)` | `deleted_customers`tan önceki sürümün durdurup geride bıraktığı siparişlerin hesaplarını not eder. |

### `src/db/pool.ts`
Bağlantı havuzu ve işlem sınırı.

| Fonksiyon | Ne yapar |
|---|---|
| `createPool(connectionString, { connectTimeoutMs, answerTimeoutMs })` | Havuzu açar. Bağlantı 4 sn içinde kurulamazsa ya da bir sorgu 4 sn içinde yanıtlanmazsa hata verir; sürücünün kendi sınırı yoktur ve donan bir veritabanını sonsuza kadar dinlerdi. Şema yükseltmesi 5 dakikalık sınırla ayrı bir havuz kullanır, çünkü süresi satır sayısıyla büyür. Kopan bağlantı süreci kapatmaz: boştaysa loga bir uyarı düşer, gerekince yenisi açılır. |
| `inTransaction(pool, work)` | İşi tek işlem olarak çalıştırır: biterse `COMMIT`, hata fırlatırsa `ROLLBACK`. `ROLLBACK` de başarısız olursa ilk hatayı iletir ve bozuk bağlantıyı havuza geri vermez. Susan bağlantıya `ROLLBACK` hiç yollanmaz; bağlantı kapanınca işlemi PostgreSQL geri alır. |

### `src/db/orderStore.ts`
`OrderStore` kapısının PostgreSQL adaptörü. Karar vermez; saklar, kilitler ve yükler.

| Fonksiyon | Ne yapar |
|---|---|
| `PgOrderStore.inTransaction(work)` | Kullanım durumuna tek işlemlik bir `OrderUnitOfWork` verir. |
| `findWaiting(customerId)` / `findOverdue()` | Bitmemiş siparişler; süresi geçmiş sagalar. |
| `restartDeadlines()` | Bekleyen sagaların son tarihini durumlarının süresiyle yeniden kurar; süresi olmayan satıra dokunmaz. |
| `add(order)` | Siparişi, saga satırını ve olayları yazar; numara doluysa hiçbir şey yazmadan `false`. |
| `lock(orderId)` | Siparişi `FOR UPDATE` ile kilitleyip yükler. |
| `save(order)` | Durum değiştiyse siparişi ve saga satırını (yeni son tarihle), sonra her olayı yazar. Son tarih veritabanının saatiyle hesaplanır. |
| `recordDelivery(delivery, orderId)` | Mesaj kimliğini yazar; daha önce yazılmışsa `false`. |
| `isOverdue(saga)` | Kilitli siparişin hâlâ aynı durumda ve süresinin geçmiş olduğunu denetler. |
| `noteDeletedAccount(customerId)` | Hesabı `deleted_customers`a yazar; zaten yazılıysa dokunmaz. |
| `eraseDeletedAccounts(settledForSeconds)` | Yeterince eski notların, beklemede olmayan, yeterince önce değişmiş ve bütün olayları yayınlanmış siparişlerini saga satırı, mesaj kayıtları ve olaylarıyla siler; sonra siparişi kalmayan notları siler. |

### `src/db/orderReader.ts`
`OrderReader` kapısının PostgreSQL adaptörü: müşteri okumaları.

| Fonksiyon | Ne yapar |
|---|---|
| `findRecent(customerId, limit)` | En yeniden eskiye siparişler. |
| `search(search)` | Durum, sembol ve serbest metinle filtreler; bütün değerler SQL parametresidir. Aynı anda verilmiş siparişleri numara sıralar, böylece sayfalar arasında sipariş kaybolmaz ya da tekrarlanmaz. |
| `totalsByStatus(customerId)` | Durum başına sayı ve tutar; neyin "harcanmış" sayıldığına kullanım durumu karar verir. |

### `src/db/orderRow.ts`
`orders` satırı ile `Order` arasındaki çeviri.

| Fonksiyon | Ne yapar |
|---|---|
| `orderFromRow(row)` | Satırdan siparişi kurar; NUMERIC sütunlar metin olarak gelir ve kayıpsız okunur. |
| `findOrder(pool, orderId)` | Tek siparişi kilitlemeden yükler. |

### `src/db/outbox.ts`
Transactional outbox tablosu.

| Fonksiyon | Ne yapar |
|---|---|
| `enqueueOutboxEvent(client, event)` | Olayı çağıranın işlemi içinde yazar. Zamanı `clock_timestamp()` ile alır: `NOW()` işlem boyunca aynıdır ve olayların sırası kaybolurdu. |
| `takeRelayLease(client)` | Dağıtım kilidini işlem bitene kadar alır; başka bir kopya tutuyorsa `false`. |
| `fetchPendingOutbox(client, limit)` | Bekleyen satırları en eskiden başlayarak okur. |
| `markOutboxPublished(client, ids)` | Broker'ın kabul ettiği satırları tek `UPDATE` ile işaretler. |

### `src/contracts/integrationEvents.ts`
Yayınlanan olayların tam biçimi ve alan olaylarından çevirisi.

| Fonksiyon | Ne yapar |
|---|---|
| `integrationEventsOf(order)` | Siparişin kararlarını diğer servislerin beklediği mesajlara, karar sırasıyla çevirir. |

### `src/contracts/massTransit.ts`
.NET servislerinin anladığı MassTransit zarfı ve outbox satırının tipi (`OutboxRow`).

| Fonksiyon | Ne yapar |
|---|---|
| `exchangeName(type)` | `Element.Shared.Events:<Olay>`. |
| `wrapEnvelope(type, message, messageId)` | Yükü zarfa sarar; `messageId` outbox satır numarasıdır. |
| `parseEnvelope(body)` | Mesaj kimliği, kısa olay adı ve yükü çözer; JSON değilse hata fırlatır. |
| `wrapHeaders(type)` | `MT-Message-Type` ve `Content-Type` başlıkları. |

### `src/messaging/bus.ts`
Servisin RabbitMQ'daki yeri (`MessageBus`): bağlantı, saga kuyruğu, park kuyruğu ve exchange bağlamaları.

| Fonksiyon | Ne yapar |
|---|---|
| `start()` | Bağlanır; bağlantı ya da kanal koparsa servis kapanana kadar 2 sn arayla yeniden bağlanır. Veda etmeden susan broker 10 sn'lik kalp atışı (heartbeat) iki kez kaçınca kopmuş sayılır; RabbitMQ'nun 60 sn'lik varsayılanı siparişin 120 sn'lik süresinden uzun kalırdı. Loga her deneme değil, her yeni sebep bir satır yazar. |
| `isOpen` / `assertOpen()` | Bağlı mı? Arka plan işçileri ilkini, sağlık kontrolü bağlı değilken hata fırlatan ikincisini kullanır. |
| `publish(rows)` | Outbox satırlarını açık kanaldan yayınlar; broker yoksa hata fırlatır. |
| `stopConsuming()` / `close()` | Kapanış: önce yeni mesaj almayı bırakıp eldekileri bekler, sonra kanalı ve ardından bağlantıyı kapatır; bağlantı hemen kapatılırsa son `ack` broker'a varmadan yolda kalabilir. |
| `#serve()` | Tek bir bağlantının ömrü: onaylı (confirm) kanal, kuyruklar, tüketici ve yayıncı her bağlantıda baştan kurulur. |
| `declareQueues(channel)` | Kuyrukları kurar, saga kuyruğunu dinlenen her olayın exchange'ine bağlar. Liste tipten denetlenir: unutulan olay derlenmez. |

### `src/db/outboxDispatcher.ts`
Outbox'ı broker'a taşıyan arka plan işçisi.

| Fonksiyon | Ne yapar |
|---|---|
| `dispatchOutboxBatch(pool, publish)` | Kilidi alır, en fazla 50 satırı sırayla yayınlatır, kabul edilenleri işaretler; kaç tane olduğunu döner. |
| `drainOutbox(pool, publish)` | Parti dolu geldikçe beklemeden sıradakine geçer. `src/index.ts` onu `OUTBOX_POLL_MS` aralığıyla çalıştırır. |

### `src/messaging/outboxPublisher.ts`
Broker'a yazma.

| Fonksiyon | Ne yapar |
|---|---|
| `publishConfirmed(channel, exchange, routingKey, body, options)` | Tek mesajı yollar ve onun kendi onayını bekler. Kanalın toplu onayı (`waitForConfirms`) çağrılmadan önce gelen bir reddi görmez; olay kaybolurdu. |
| `OutboxPublisher.publish(rows)` | Exchange'leri önceden kurar, satırları sırayla yollar, kabul edilenlerin numaralarını döner; kalanlar sonraki turu bekler ve parti başına tek satırla loglanır. Her kanalın kendi yayıncısı vardır: yeni bağlantının ardındaki broker exchange'lerini kaybetmiş olabilir. |

### `src/messaging/sagaConsumer.ts`
Bir kuyruğu okur ve her mesajı sonuçlandırır: işlendi, yeniden denenecek ya da park edildi.

| Fonksiyon | Ne yapar |
|---|---|
| `start()` / `stop()` | Tüketmeye başlar; bırakır ve elindeki mesajların bitmesini bekler. |
| `settle(message)` | İşler ve `ack`ler; hata olursa kopyasını 1 sn sonra kuyruğa ya da (4 tekrardan sonra veya `UnusableMessageError`da) park kuyruğuna koyar, orijinali ancak ondan sonra `ack`ler. Servis kapanırken başarısız olan mesaj sayacı artmadan kuyruğa geri döner. |

### `src/saga/messageTranslator.ts`
Saga kuyruğundan kullanım durumlarına adaptör: zarfı bu bağlamın diline çevirir, hiçbir şeye karar vermez.

| Fonksiyon | Ne yapar |
|---|---|
| `createSagaMessageHandler(saga)` | Hesap silme duyurusunu `closeAccount`a, saga yanıtını `applyEvent`e verir; kullanılamayan mesajda `UnusableMessageError` fırlatır, ilgisiz olay türünü yok sayar. |
| `sagaEventOf(envelope)` | Zarfı `SagaEvent`e çevirir; saga'nın kullanmadığı türde `null`. |
| `deletedUserIdOf(envelope)` | Silinen hesabın kimliği; yoksa `null`. |
| `messageIdOf(envelope, orderId)` | Mesaj kimliği; yoksa olay türü ve sipariş numarasından hep aynı çıkan bir UUID türetir. |

### `src/saga/timeoutSweeper.ts`
Bir durumda süresinden fazla kalan siparişleri Failed yapan arka plan işçisi.

| Fonksiyon | Ne yapar |
|---|---|
| `sweepOverdueSagas(saga)` | Süresi geçmiş her siparişi ayrı işlemde sonlandırır; bir siparişteki hata ötekileri durdurmaz, veritabanı kesintisi ise turu bitirir. Failed yaptığı sipariş sayısını döner. |
| `TimeoutSweeper.run()` | Tek tur (`SAGA_SWEEP_MS` aralığıyla). Son turdan bu yana 10 saniyeden fazla gecikme varsa (kesinti ya da uyuyan makine) önce `restartDeadlines()` çağırır. |

### `src/saga/accountEraser.ts`
Silinen hesapların siparişlerini silen arka plan işçisi.

| Fonksiyon | Ne yapar |
|---|---|
| `eraseDeletedAccounts(saga)` | Tek tur (`SAGA_SWEEP_MS` aralığıyla): kullanım durumunu çalıştırır, loga yalnızca sayıyı yazar. |

### `src/polling.ts`
Arka plan işçilerinin ortak zamanlayıcısı.

| Fonksiyon | Ne yapar |
|---|---|
| `startPolling(name, intervalMs, job)` | İşi aralıklarla çalıştırır; önceki tur bitmediyse yenisini atlar, hatayı loglar ve sonraki turda yeniden dener. Dönen `stop()` yeni tur başlatmaz ve süren turun bitmesini bekler. |

### `src/observability.ts`
pino ile JSON loglama; her HTTP isteğine `x-request-id` ya da `x-correlation-id` başlığından, yoksa yeni bir kimlik verir. `/health` isteklerini loglamaz, sorgu metnini loga yazmaz.

### `src/meta.ts`
`package.json` içinden servis adı ve sürümü.

### `src/testing`
Testlerin ortak parçaları; derlenen `dist` klasörüne girmez.

| Dosya | Ne yapar |
|---|---|
| `postgres.ts` | `startTestDatabase()`: `DATABASE_URL` varsa o yerel sunucuda geçici bir şema, yoksa kendi kendini de kapatan bir `postgres:16-alpine` konteyneri açar; ikisi de yoksa testler atlanır. `waitForLockWaiters(pool, n)`: yarış testlerinde iki tarafın kilit kuyruğuna girdiğini bekler. |
| `inMemoryOrders.ts` | `OrderStore` ve `OrderReader` kapılarının bellek içi sürümü. |
| `orders.ts` | Geçerli bir siparişin bilgileri; test yalnız önemsediği alanı yazar. |
| `server.ts` | Bir Express uygulamasını boş bir portta test süresince açar. |
| `quiet.ts` | Uygulamayı çalıştıran testlerde logu susturur. |

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `PORT` | `8080` | HTTP sunucusunun dinlediği port. |
| `NODE_ENV` | (boş → `development`) | `production` iken zayıf `INTERNAL_API_KEY` ile açılış engellenir; `/info` yanıtında ortam olarak görünür. |
| `LOG_LEVEL` | `info` | pino log seviyesi. |
| `DATABASE_URL` | `postgres://element_order:<yerel-varsayılan>@localhost:5432/element_order_db` | PostgreSQL bağlantı adresi. |
| `RABBITMQ_HOST` | `localhost` | RabbitMQ sunucusu. |
| `RABBITMQ_PORT` | `5672` | RabbitMQ portu. |
| `RABBITMQ_USERNAME` | `guest` | RabbitMQ kullanıcı adı. |
| `RABBITMQ_PASSWORD` | `<yerel-varsayılan>` | RabbitMQ parolası. |
| `CATALOG_SERVICE_URL` | `http://localhost:5002` | Fiyat (ticker) için catalog-service adresi. |
| `COMPOUND_SERVICE_URL` | `http://localhost:5007` | Bileşik çarpanı için compound-service adresi. |
| `WALLET_SERVICE_URL` | `http://localhost:5005` | Bakiye ön kontrolü için wallet-service adresi. |
| `INVENTORY_SERVICE_URL` | `http://localhost:5008` | Satılabilir gram için inventory-service adresi. |
| `INTERNAL_API_KEY` | `<yerel-varsayılan>` | Servisler arası paylaşılan anahtar; gelen isteklerde zorunlu, wallet çağrısında gönderilir; üretimde en az 32 karakter ve benzersiz olmalı. |
| `CREDIT_LIMIT` | `50000` | Tek siparişin en yüksek tutarı (KREDI, dahil). wallet-service ödemeyi çekerken aynı adlı değişkene bakar; ikisine aynı değer verilmelidir. Compose `CREDIT_LIMIT` değişkenini ikisine birden geçirir. |
| `OUTBOX_POLL_MS` | `500` | Outbox dağıtıcısının tarama aralığı (ms). |
| `SAGA_SWEEP_MS` | `5000` | Zaman aşımı süpürücüsünün ve hesap silicinin çalışma aralığı (ms). |
| `SAGA_TIMEOUT_SUBMITTED_SEC` | `120` | Submitted durumunda en fazla bekleme (sn); `0` süreyi kapatır. |
| `SAGA_TIMEOUT_STOCK_RESERVED_SEC` | `120` | StockReserved durumunda en fazla bekleme (sn); `0` süreyi kapatır. |
| `SAGA_TIMEOUT_SHIPPING_SEC` | `180` | Shipping durumunda en fazla bekleme (sn); `0` süreyi kapatır. |

Kuyruk adı `order-service-saga` sabittir (ortam değişkeni değildir). Docker imajı (`order-service/Dockerfile`) yalnızca üretim bağımlılıklarını kurar, test kodunu içermez ve root olmayan `node` kullanıcısıyla çalışır; sağlık kontrolü taban imajdaki busybox `wget`'i kullanır.

## Testler

| Komut (`order-service` içinde) | Ne yapar |
|---|---|
| `npm run check` | Tip denetimi: üretim kodu, testler ve test yardımcıları. |
| `npm test` | Bütün `*.test.ts` dosyaları (212 test). Docker çalışıyorsa PostgreSQL testleri de koşar; ne Docker ne `DATABASE_URL` varsa bunlar "skipped" görünür. |
| `npm run test:coverage` | Aynı testler, satır kapsamıyla; %60'ın altında başarısız olur. |
| `npm run build` | `tsconfig.build.json` ile `dist`e derler; testler ve `src/testing` dışarıda kalır. |

- Bütün testler Node'un yerleşik koşucusuyla çalışan `*.test.ts` dosyalarıdır; eskiden ayrı duran `*.check.ts` betikleri bunlara katıldı. Adı `.integration.test.ts` ya da `.contract.test.ts` ile bitenler PostgreSQL ister.
- Yarış testleri bekleme süresine güvenmez: bir bağlantı sipariş satırını kilitler, iki taraf kilit kuyruğuna istenen sırayla girer, sonra kilit açılır. İptal ile ödeme yanıtı böylece iki sırada da denenir.
- `src/saga.integration.check.ts` yalnızca `./deploy/scripts/test-saga.ps1` içindir: aynı `saga.integration.test.ts` dosyasını `DATABASE_URL`deki yerel PostgreSQL'e karşı, geçici bir şemada çalıştırır ve şemayı siler.
- Derlenmiş servisi gerçek PostgreSQL ve RabbitMQ ile sınayan .NET testleri (önce `npm run build`): `dotnet test deploy/tests/Element.Services.IntegrationTests --filter "FullyQualifiedName~OrderServiceIntegrationTests|FullyQualifiedName~SagaFlowIntegrationTests"`.
