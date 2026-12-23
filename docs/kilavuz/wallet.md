# Cüzdan servisi (wallet-service)

> Kullanıcının KREDI bakiyesini, hareket defterini (ledger) ve sahip olduğu gramları (holdings) tutar. Sipariş ödemesini düşer, iadeyi yapar ve masadan geri satışı yürütür.

| Özellik | Değer |
|---|---|
| Teknoloji | Java 21, Spring Boot 4.1 (Web MVC, JDBC, AMQP, Actuator) |
| Port | `5005` (konteyner içinde `8080`) |
| Klasör | `wallet-service` |
| Veri | PostgreSQL `element_wallet_db` (tablolar: `wallets`, `ledger`, `holdings`, `asset_credits`, `closed_orders`, `processed_messages`, `outbox`) |
| Mesajlaşma | yayınlar: PaymentProcessedEvent, PaymentFailedEvent, ElementSoldEvent · dinler: PaymentRequestedEvent, PaymentRefundRequestedEvent, AssetsCreditedEvent, UserDeletedEvent |

## Ne işe yarar?

Üründeki bütün para işleri bu serviste yapılır. Para birimi KREDI'dir; gerçek banka ya da kart tahsilatı yoktur. Kullanıcı cüzdanına ilk kez baktığında (`GET /api/v1/me/wallet`) cüzdan kendiliğinden açılır ve içine hoş geldin bakiyesi yazılır (yerelde 10.000, herkese açık kurulumda 1.000 KREDI). Cüzdanı yalnız sahibinin kendi isteği açar, bir olay hiçbir zaman açmaz.

**Alış.** Sipariş servisi stok ayrıldıktan sonra RabbitMQ üzerinden `PaymentRequestedEvent` yollar. Cüzdan satırını kilitler ve önce bu siparişin başına ne geldiğine bakar: iade edilmişse `ORDER_CANCELLED` ile reddeder, zaten ödenmişse yeniden ücretlendirmeden onaylar. Sipariş yeniyse tek siparişlik tavanı (varsayılan 50.000 KREDI) ve bakiyeyi denetler, tutarı düşer ve `PaymentProcessedEvent` yayınlar. Cüzdanı olmayan bir müşterinin siparişi `NO_WALLET` ile reddedilir. Reddedilen her durumda `PaymentFailedEvent` nedeniyle birlikte gider.

**İade.** Sipariş sonradan başarısız olur ya da zaman aşımına uğrarsa `PaymentRefundRequestedEvent` gelir ve düşülen tutar bir kez geri yazılır. Henüz para düşülmemişse yine de 0 KREDI'lik bir `refund` kaydı (mezar taşı) yazılır. Bu kayıt sayesinde geç gelen ya da `wallet-service_failed` kuyruğundan yeniden oynatılan ödeme isteği siparişi ücretlendiremez. Müşterinin cüzdanı yoksa (hesabı silinmiştir) cüzdan açılmaz ve hoş geldin bakiyesi verilmez; siparişin kapandığı `closed_orders` tablosuna yazılır. Geç gelen ödeme isteği cüzdan yokken `NO_WALLET`, cüzdan bu arada açılmışsa `ORDER_CANCELLED` ile reddedilir.

**Teslim.** Sevkiyat tamamlanınca `AssetsCreditedEvent` gelir: alınan gramlar holdings'e eklenir ve ağırlıklı ortalama maliyet yeniden hesaplanır. Gramlar sipariş başına bir kez yazılır (`asset_credits`), yalnız kullanıcının gerçekten ödediği ve iade edilmemiş bir sipariş için. Teslim edilen sipariş artık iade edilemez; yoksa kullanıcı hem gramı hem parayı alırdı.

**Masadan satış.** `POST /api/v1/desk/sell` ile kullanıcı elindeki gramları geri satar. Servis fiyatı katalogdan (ticker'daki `bid`, yoksa `last` eksi spread), gerekirse çarpanı bileşik servisinden (`priceMult`) öğrenir. Gramları holdings'ten düşer, KREDI ekler ve `ElementSoldEvent` yayınlar; bu olayla stok servisi stoğu geri koyar, katalog fiyatı aşağı iter. Satış tutarı (`bid × gram`) bir kez, en sonda ve aşağı yuvarlanır, yani kimseye işlemin değerinden fazla ödenmez. 0'a kesilen satış reddedilir. İstemci bir `Idempotency-Key` verirse, yanıtını alamadığı isteği aynı anahtarla yineleyebilir: ikinci kez satılmaz, ilk satışın tutarı ve o gün ödenen fiyat döner. Bu yanıt katalog o sırada kapalı olsa bile gelir. Aynı anahtarla başka bir satış istenirse 409 döner.

**Defter.** Kullanıcı bütün hareketleri `GET /api/v1/me/ledger` ile en yeniden eskiye okur: hoş geldin kredisi, alışlar, iadeler ve satışlar. Her satırın `deltaElx` alanı işaretlidir (alış eksi, diğerleri artı), yani satırların toplamı bakiyeyi verir. Hiç ödenmemiş bir siparişin 0 KREDI'lik mezar taşı listelenmez; o bir bakiye hareketi değil, saga için bir korumadır. Liste imleçle sayfalanır: yanıttaki `nextCursor` bir sonraki isteğin `cursor` parametresidir ve son sayfada `null` gelir. İmleç satırın zamanı ile kimliğinden oluşur, çünkü iki satır aynı mikrosaniyede yazılabilir; yalnız zamana bakan bir imleç birini atlar ya da iki kez gösterirdi. Bu uç yalnız okur; `/api/v1/me/wallet`'ın aksine cüzdanı olmayan kullanıcıya cüzdan açmaz, boş liste döner.

**Hesap silme.** identity-service silmeyi `UserDeletedEvent` ile duyurur; cüzdan o kullanıcının `wallets`, `holdings`, `ledger` ve `asset_credits` satırlarını, ayrıca kullanıcıyı adıyla anan yayınlanmış outbox satırlarını tek işlemde kaldırır. Süren bir siparişin sonradan gelen ödeme, iade ya da teslim mesajı cüzdanı geri getirmez. Duyuru iki kez gelir (silme anında ve yaklaşık yarım saat sonra); ikincisi, silme anında kapıdan geçmiş olan bir `GET /api/v1/me/wallet` isteğinin yeniden açabileceği cüzdanı da siler. Silmeden sonra bu serviste yalnız siparişlerin kimlikleri ve zamanları kalır (`processed_messages`, `closed_orders`): müşteri numarası içermezler ve 30 gün sonra, ilk açılışta silinirler. Gerekçe: [ADR 0006](../adr/0006-account-deletion-reaches-every-service.md).

Bu servis sipariş kaydı tutmaz (order-service), stok ayırmaz (inventory-service), fiyat belirlemez (catalog-service) ve gerçek para çekmez. Kablodaki `balanceElx`, `avgCostElx`, `proceedsElx`, `INSUFFICIENT_ELX` gibi adlar eski sözleşmeden kalmıştır ve bilerek değiştirilmemiştir. Değer her zaman KREDI'dir.

## Tasarım ilkeleri

**Sınırlı bağlam.** Bu servis "bu kullanıcının ne kadar KREDI'si ve kaç gramı var, bu noktaya nasıl geldi?" sorusunun sahibidir. Bakiye, defter, holdings ve bir siparişin ödenip ödenmediği, teslim ya da iade edilip edilmediği buradadır. Siparişin durumu, stok, güncel fiyat ve bileşik tarifi buraya ait değildir; fiyat ve çarpan satış anında sorulur, saklanmaz.

| Terim | Anlamı | Koddaki karşılığı |
|---|---|---|
| Cüzdan | Bir kullanıcının bakiyesi ve onu değiştiren kurallar | `Wallet` (`domain/`) |
| KREDI tutarı | Negatif olamayan, dört ondalıklı para | `Money` |
| Birim fiyat | Bir gramın fiyatı; sıfırdan büyük, hiç yuvarlanmaz | `UnitPrice` |
| Gram | Negatif olamayan, dört ondalıklı miktar | `Grams` |
| Sembol | Holding'in anahtarı; hep büyük harf | `Symbol` |
| Holding | Bir üründen elde olan gram ve ortalama maliyeti | `Holding` |
| Defter satırı | Bakiyedeki tek bir hareket: `grant`, `buy`, `refund`, `sell` | `LedgerEntry` |
| Siparişin ödeme durumu | Ücretlenmedi, ödendi, teslim edildi ya da iade edildi | `OrderPayment` = `NotCharged`, `Paid`, `Delivered`, `Refunded` |
| Mezar taşı | Hiç ücretlenmemiş siparişi kapatan 0 KREDI'lik iade | `LedgerEntry.refund(…, Money.ZERO, …)` |
| Cüzdansız kapanan sipariş | Müşterisinin cüzdanı olmayan siparişin iadesi; siparişi `Refunded` yapar | `WalletRepository.closeWithoutWallet`, `closed_orders` |
| Kalıcı ret | Kayıtla çelişen ve yarın da çelişecek olan istek; beklemeden park edilir | `PermanentRefusalException` |
| Satış anahtarı | İstemcinin bir satışa verdiği kimlik (`Idempotency-Key`) | `SellGrams.idempotencyKey`, `ledgerId()` |
| Teslimat (delivery) | Broker'ın bir mesajı getirmesi; tekrarında kimlik aynıdır | `Delivery` |

| Komşu | Yön | İlişki |
|---|---|---|
| gateway | çağırır (HTTP) | Kullanıcıyı tanıtır: `INTERNAL_API_KEY` ve `X-User-Id` (`GatewayAuth`). |
| order-service | iki yönlü (olay), bakiyeyi sorar (HTTP) | Ödeme, iade ve teslimi ister; yanıtı `PaymentProcessedEvent` ya da `PaymentFailedEvent`'tir. |
| catalog-service | bu servis sorar (HTTP), `ElementSoldEvent`'i dinler | Alış fiyatı. |
| compound-service | bu servis sorar (HTTP) | Bileşiğin çarpanı ve ana elementi. |
| inventory-service | `ElementSoldEvent`'i dinler | Satılan gramı rafa geri koyar. |
| identity-service | duyurur (olay) | `UserDeletedEvent`. |

Dışarının biçimi iki yerde durur. `WalletMessageTranslator` gelen olayı bu bağlamın komutuna (`WalletCommand`), `HttpMarket` katalog ile bileşik JSON'unu `UnitPrice` ve `CompoundOffer`'a çevirir. Alan adları, PascalCase/camelCase farkı ve eksik alanlar bu iki sınıftan içeri geçmez.

**DDD.** Aggregate root `Wallet`'tır; `Holding` onun parçasıdır ve gramları yalnız `Wallet` oynatır (`add` ile `remove` paket içidir). Kural dört metottadır: `charge`, `refund`, `receiveAssets`, `sell`. Kapalı kümeler `sealed` tiplerdir (`OrderPayment`, `SaleOutcome`, `WalletCommand`, `SellResult`) ve hepsi `default`'suz `switch` ile işlenir; yeni bir durum eklenince eksik kalan yer derlenmez. Bir siparişin ödeme durumuna göre ne olduğu tek tabloya sığar:

| Siparişin durumu | Ödeme isteği | İade isteği | Teslim |
|---|---|---|---|
| `NotCharged` | tavan ve bakiye uygunsa ücretlenir, değilse reddedilir | mezar taşı yazılır | kalıcı ret: karşılıksız gram basılmaz |
| `Paid` | yeniden onaylanır, para düşülmez | tutar geri yazılır | gramlar eklenir |
| `Delivered` | yeniden onaylanır, para düşülmez | kalıcı ret: gram zaten kullanıcıda | bir şey yapılmaz |
| `Refunded` | `ORDER_CANCELLED` | bir şey yapılmaz | kalıcı ret: parası geri verilmiş |
| cüzdan yok | `NO_WALLET` | sipariş `closed_orders`'a yazılır, yani `Refunded` olur | yazacak bir şey yoktur, mesaj kabul edilir |

**Kalıcı ret.** Teslim olayı ancak ödeme commit edildikten sonra doğabilir; teslim ya da iade edilmiş bir sipariş de öyle kalır. Bu yüzden tablodaki retler beklemekle değişmez. Kural bunları `PermanentRefusalException` ile söyler ve `RabbitConfig` böyle bir mesajı hiç denemeden park eder; yoksa tek dinleyici ≈15 sn bekler, bu sırada herkesin ödemesi dururdu. Başka her hata (`IllegalStateException` dahil) yeniden denenir, çünkü geçici olabilir. Cüzdansız müşterinin teslimatı ret değildir: ancak cüzdanı olan ödeyebilir, demek ki hesap sipariş yoldayken silinmiştir. Mesaj park edilseydi silinmek isteyen birinin numarası kuyrukta kalırdı.

Ayrı bir alan olayı sınıfı yoktur: kullanım durumu, aggregate'in döndürdüğü sonuca bakıp giden olayı doğrudan outbox'a yazar. Üç olay ve tek aggregate için araya bir katman daha koymak hiçbir kuralı korumazdı.

| Değişmez kural | Kodda | Veritabanında | Koruyan test |
|---|---|---|---|
| Bakiye sıfırın altına inmez | `Money`, `Wallet.charge` | `wallets_balance_non_negative` | `WalletTest`, `WalletServiceIntegrationTest` |
| Bir sipariş en çok bir kez ücretlenir | `Wallet.charge` | `ledger_buy_order` (benzersiz) | `WalletTest`, `WalletConcurrencyTest` |
| Bir sipariş en çok bir kez, ödendiği tutarda iade edilir | `Wallet.refund` | `ledger_refund_order` (benzersiz) | `WalletServiceTest`, `WalletConcurrencyTest` |
| Gramlar sipariş başına bir kez yazılır | `Wallet.receiveAssets` | `asset_credits` birincil anahtarı | `WalletServiceTest`, `WalletSchemaTest` |
| Sipariş ya teslim ya iade edilir, ikisi birden olmaz | `OrderPayment`, `Wallet` | yok; cüzdan kilidi altında karar verilir | `WalletConcurrencyTest` |
| Ödenmemiş siparişe gram yazılmaz | `Wallet.receiveAssets` | yok | `WalletTest` |
| Elde olandan fazlası, 0 KREDI'ye hiçbir şey satılmaz | `Wallet.sell` | `holdings_amounts_non_negative`, `ledger_entry_shape` | `WalletTest`, `DeskServiceTest` |
| Tek siparişte tavan aşılmaz | `Wallet.charge` | yok (tavan bir ayardır) | `WalletTest`, `WalletServiceTest` |
| Fiyat yalnız bir kez yuvarlanır, ödeme işlemin değerini aşmaz | `UnitPrice.payoutFor` | `NUMERIC(18,4)` | `UnitPriceTest`, `DeskServiceTest` |
| Bir anahtar tek bir satışa aittir | `DeskService`, `SellGrams.isRepeatOf` | `ledger` birincil anahtarı (kullanıcı + anahtardan türetilir) | `DeskServiceTest`, `WalletConcurrencyTest` |
| Hoş geldin bakiyesi bir kez verilir | `WalletRepository.lockOrOpen` | `wallets` birincil anahtarı, `ledger_grant_user` (benzersiz) | `WalletConcurrencyTest` |
| Olay cüzdan açmaz; silinen hesap hakkında hiçbir satır geri gelmez | `WalletService` (`lock`, `lockOrOpen` değil) | yok | `WalletServiceTest`, `WalletServiceIntegrationTest` (`theOrdersStillOnTheirWay…`), `WalletConcurrencyTest` |
| İade edilen sipariş, müşterinin cüzdanı olmasa da kapalıdır | `WalletService.refundOrder` | `closed_orders` birincil anahtarı | `WalletServiceTest`, `WalletServiceIntegrationTest` |
| Defter satırı anlamlıdır: alış ve iade siparişini, satış ne sattığını söyler | `LedgerEntry` | `ledger_entry_shape`, `ledger_entry_valid` | `LedgerEntryTest`, `WalletSchemaTest` |
| Bakiye defterin toplamına eşittir | her kullanım durumu ikisini aynı işlemde yazar | yok | `WalletConcurrencyTest` (`afterAStorm…`) |
| Holding, defter ve teslim kaydı bir cüzdana aittir | — | `holdings_wallet`, `ledger_wallet`, `asset_credits_wallet` yabancı anahtarları | `WalletSchemaTest` |

**SOLID ve OOP.** `domain` yalnız JDK'yı, `application` yalnız `domain`'i ve Spring'den tek bir tipi (`TransactionOperations`, işlemin başı ve sonu) içe aktarır. `ArchitectureTest` bunu her testte kaynak dosyaların `import` satırlarından denetler; yuvarlama ve çarpma gibi hesapların `domain` dışında yapılmadığını da aynı test söyler.

- **Tek sorumluluk:** `WalletListener` mesajı alır ve tek kullanım durumu çağırır; mesajı okumak `WalletMessageTranslator`'ın, kimliği doğrulamak `GatewayAuth`'un, satışı fiyatlamak `DeskService`'in işidir.
- **Açık/kapalı:** yeni bir mesaj `WalletCommand`'a kayıt, çevirmene satır ve bir kullanım durumu demektir. Bu tam olarak "kapalı" değildir, birkaç dosya değişir; `sealed` tipler unutulan yeri derleme hatası yapar.
- **Yerine geçme:** `InMemoryWallets` ile `JdbcWalletRepository`, `QueuedEvents` ile `JdbcOutbox` aynı kullanım durumlarını çalıştırır.
- **Arayüz ayrımı:** veritabanı, olaylar ve fiyat ayrı portlardır (`WalletRepository`, `Outbox`, `Market`). `WalletRepository` en genişidir; tek aggregate'in deposu olduğu için okuma ve yazma diye bölünmedi.
- **Bağımlılığın tersine çevrilmesi:** kullanım durumları portları tanır, hangi adaptörün takılacağını `config/WalletWiring` bilir.
- **Kapsülleme:** `Money`, `UnitPrice`, `Grams`, `Symbol` ve `LedgerEntry` geçersiz bir değerle kurulamaz. Tutar ile gram ayrı tip olduğu için biri diğerinin yerine geçmez.

| Port | Adaptör | Testte |
|---|---|---|
| `WalletRepository` | `JdbcWalletRepository` | `InMemoryWallets`, ayrıca gerçek PostgreSQL |
| `Outbox` | `JdbcOutbox` | `QueuedEvents`, ayrıca gerçek PostgreSQL |
| `Market` | `HttpMarket` | işlem içindeyken çağrılırsa testi düşüren sahte nesne; adaptörün kendisi sahte HTTP yanıtlarıyla |
| `OutboxRelay.Publisher` | `RabbitOutboxPublisher` | yanıtı seçilen fonksiyon, ayrıca gerçek RabbitMQ |

Mesajlaşma sınıfları (`MassTransitMessage`, `OutboxRelay`, `RabbitOutboxPublisher` ve altısı daha) inventory-service'te birebir aynıdır. Ortak kütüphane yapılmadı: iki servis ayrı derlenip ayrı yayınlanır, ortak bir jar ikisini birbirine bağlardı. Kopyaların ayrışmasını `MessagingCopiesInStepTest` engeller.

**ACID.** Yalıtım düzeyi açıkça READ COMMITTED'dır (`WalletWiring.transactions`), veritabanının varsayılanı ne olursa olsun. Her kullanım durumu önce cüzdan satırının kilidini bekler, sonra önceki sahibin yazdığını görmek zorundadır; REPEATABLE READ'de bu bekleyiş "could not serialize access" hatasıyla biterdi. Kilit sırası hep cüzdan, sonra o kullanıcının diğer satırlarıdır, bu yüzden iki kullanım durumu birbirini kilitleyemez. Holding satırının kendi kilidi yedektir; cüzdan kilidi tek başına yeterlidir. Fiyat işlem açılmadan önce alınır; hiçbir kilit HTTP çağrısını beklemez.

| Kullanım durumu | İşlemde birlikte yazılanlar | Kilit | Tekrarı zararsız yapan |
|---|---|---|---|
| Ödeme (`chargeOrder`) | mesaj kaydı, bakiye, `buy` satırı, saga yanıtı | cüzdan satırı | mesaj kimliği; ayrıca siparişin ödeme durumu |
| İade (`refundOrder`) | mesaj kaydı, bakiye, `refund` satırı (cüzdan yoksa yalnız `closed_orders`) | cüzdan satırı | mesaj kimliği; ayrıca siparişin ödeme durumu |
| Teslim (`creditAssets`) | mesaj kaydı, holding, `asset_credits` | cüzdan, sonra holding satırı | mesaj kimliği; ayrıca `asset_credits` |
| Masadan satış (`DeskService.sell`) | bakiye, holding, `sell` satırı, `ElementSoldEvent` | cüzdan, sonra holding satırı | `Idempotency-Key` (defter satırının kimliği) |
| Cüzdanı açma (`walletOf`) | cüzdan, `grant` satırı | cüzdan satırı | cüzdan zaten varsa yalnız okunur |
| Hesap silme (`eraseAccount`) | bütün silmeler | cüzdan satırı | olmayan satırı silmek etkisizdir |
| Outbox dağıtımı (`OutboxRelay`) | satır başına bir işlem: yayınla, işaretle | outbox satırı, `SKIP LOCKED` | alıcılar mesaj kimliğini (outbox satırının kimliği) tanır |

Cüzdanı kilitleme ve açma tek SQL cümlesidir (`INSERT … ON CONFLICT DO UPDATE … WHERE FALSE`). İki ayrı cümle olsaydı araya bir hesap silme girebilir ve ödeme, az önce var olan cüzdanı bulamazdı. Hesap silme de kilidi aynı cümleyle alır: `SELECT … FOR UPDATE`, o sırada açılmakta olan (henüz commit edilmemiş) bir cüzdanı göremez, dolayısıyla hiçbir şeyi kilitlemezdi. Olaylar `lock` kullanır: aynı cümleyle kilitler, cüzdan yoksa eklenen yardımcı satırı aynı işlemde geri siler. Satır dışarıdan hiç görünmez, ama anahtarı işlem sonuna kadar tutar; "cüzdan yok" kararı verilirken araya giren bir `GET /me/wallet` bekler.

Şema betiği de aynı kurallara uyar. Yabancı anahtarları eklemek `wallets` tablosunu kilitler; o sırada önceki sürüm hâlâ çalışıyorsa iki taraf birbirini bekleyebilirdi. Betik bu yüzden servislerle aynı sırayı izler (önce `wallets`), açık işlemlerin bitmesini en çok 5 sn bekler. Kilidi alamazsa açılış hatayla durur ve konteyner yeniden başlarken bir daha dener; takılı bir işlem yüzünden bütün cüzdanlar beklemez. Anahtarlar bir kez eklendikten sonra betik kilide hiç uğramaz.

Süreç ödemenin ya da satışın herhangi bir anında ölürse:

| Ölüm anı | Kalan durum | Nasıl toparlanır |
|---|---|---|
| Ödeme, `COMMIT`'ten önce | hiçbir şey yazılmamıştır, mesaj kaydı da yoktur | RabbitMQ mesajı yeniden verir, baştan işlenir. |
| Ödeme, `COMMIT`'ten sonra, `ack`'ten önce | para düşülmüş, yanıt outbox'tadır | Yeniden gelen mesaj `processed_messages`'ta bulunur ve atlanır; yanıtı relay yollar. |
| Yanıt yayınlandı, işaretlenmedi | outbox satırı hâlâ bekliyor | Relay aynı mesaj kimliğiyle yeniden yollar; order-service tekrarı tanır. |
| Satış, fiyat alındıktan sonra, `COMMIT`'ten önce | hiçbir şey yazılmamıştır | İstemci aynı anahtarla yeniden dener, satış o anki fiyattan bir kez yapılır. |
| Satış, `COMMIT`'ten sonra, yanıttan önce | satış ve olayı kayıtlıdır | Aynı anahtarla gelen istek ilk satışın tutarını alır; ikinci kez satılmaz. |

**TDD.** Kural en ucuz katmanda sınanır; veritabanı testleri yalnız veritabanının yaptığı işi (kilit, geri alma, kısıt) kanıtlar.

| Katman | Dosyalar | Test | Ne gerekir |
|---|---|---|---|
| Alan kuralları | `domain/*Test` | 45 | hiçbir şey |
| Kullanım durumları | `WalletServiceTest`, `DeskServiceTest`, `LedgerPageTest` | 32 | bellek içi portlar |
| Adaptörler ve HTTP kenarı | `web/*`, `HttpMarketTest`, `WalletMessageTranslatorTest`, `WalletListenerTest`, `MassTransitMessageTest` | 111 | hiçbir şey |
| Yapılandırma | `config/*` | 18 | hiçbir şey |
| Mimari | `ArchitectureTest`, `MessagingCopiesInStepTest` | 16 | hiçbir şey |
| İşlemler, yarışlar, şema | `WalletServiceIntegrationTest`, `WalletConcurrencyTest`, `WalletSchemaTest`, `OutboxRelayIntegrationTest` | 77 | Docker (PostgreSQL) |
| Bütün servis ve broker | `WalletMessagingIntegrationTest` | 6 | Docker (PostgreSQL, RabbitMQ) |
| Gerçek imaj | `deploy/tests/Element.Services.IntegrationTests` içindeki `WalletServiceIntegrationTests` | 4 | Docker, .NET SDK |

Yeni bir kural önce kırmızı testle başlar. "Bir siparişin gramları bir kez yazılır" kuralı şöyle eklendi:

1. Aynı siparişin teslimini iki ayrı mesaj kimliğiyle ver ve gramı bir kez bekle (`WalletServiceTest.theGramsOfAnOrderAreAddedOnceAndThenTheOrderCannotBeRefunded`).
2. Çalıştır ve doğru sebeple kırıldığını gör: `expected: <Grams[value=2.0000]> but was: <Grams[value=4.0000]>`. `processed_messages` yalnız mesajı tanır, siparişi değil.
3. Kuralı alana koy: `OrderPayment.Delivered` durumu ve `Wallet.receiveAssets` içindeki dalı. Yeni durum eklenince `charge` ve `refund` derlenmez; ikisi için de karar vermek zorunda kalırsın. Teslim edilmiş siparişin iadesi de böyle kapandı.
4. Aynı kuralı veritabanına yaz (`asset_credits`), yarışı gerçek PostgreSQL'de sına (`WalletConcurrencyTest.anOrderIsDeliveredOrRefundedButNeverBoth`) ve bütün testleri koş.

```bash
cd wallet-service
mvn -B test -Dtest=WalletServiceTest   # tek sınıf, kırmızı → yeşil (Docker gerekmez)
mvn -B test                            # bütün testler (Docker yoksa konteynerli olanlar atlanır)
```

**Bilinen sınırlar ve bilinçli tercihler.**

- `Idempotency-Key` isteğe bağlıdır. Anahtarsız istek yanıt alamadan yinelenirse ikinci bir satış olur.
- Olaylar en az bir kez teslim edilir, tam bir kez değil. Relay ilk hatada durur: yayınlanamayan satır arkasındakileri bekletir, karşılığında sıra korunur. İki kopya birlikte çalışırsa sıra garanti değildir.
- Relay satırı, broker onaylayana kadar (en çok 5 sn) kendi işleminde kilitli tutar. "İşlem içinde ağ çağrısı olmaz" kuralının tek istisnası budur; o satırı `SKIP LOCKED` yüzünden kimse beklemez.
- `asset_credits` tablosundan önceki teslimatlar açılışta `processed_messages`'tan doldurulur, ama o kayıtlar 30 gün saklanır. Tablo gelmeden 30 günden daha önce teslim edilmiş bir sipariş "ödendi" görünür: eski teslim ya da iade olayı elle yeniden oynatılırsa bir kez daha işlenir. order-service tamamlanmış bir siparişi yeniden duyurmaz.
- Cüzdanını hiç açmamış bir müşterinin siparişi `NO_WALLET` ile reddedilir. order-service siparişi kabul etmeden önce `GET /api/v1/me/wallet`'ı sorduğu için cüzdan o anda açılır; ret yalnız o soru yanıtsız kaldıysa ve müşteri cüzdanına hiç bakmadıysa görülür. Cüzdan açıldıktan sonra yeni sipariş geçer. Karşılığında silinen bir hesabın geç gelen siparişi yeni bir hoş geldin bakiyesi üretemez.
- `closed_orders` satırları 30 gün saklanır, `processed_messages` kadar. Cüzdansız iade edilmiş bir siparişin ödeme isteği bundan da sonra elle oynatılırsa ve müşteri bu arada cüzdanını açmışsa sipariş ücretlendirilir. Silinen bir hesapta bu olamaz.
- Alış ile satış farklı yuvarlanır. order-service alış tutarını yarım-yukarı yuvarlar (31,1169 × 0,7 × 65 = 1415,81895 → 1415,8190), `Money` da öyle; masanın ödediği tutar aşağı kesilir (aynı işlemde 1415,8189). Satışta yarım-yukarı yuvarlamak küçük miktarlarda yoktan para üretirdi: 0,5 × 0,0001 g'ın değeri 0,00005'tir, 0,0001 ödenirdi. `UnitPriceTest` ikisini aynı örnekle sabitler.
- Tavan veritabanı kısıtı değildir: `CREDIT_LIMIT` ile değişir ve düşürüldüğünde eski alışlar geçerli kalmalıdır. order-service aynı değişkeni okuyup siparişi baştan reddeder; son söz bu servistedir. İki servise ayrı değer verilirse sipariş kabul edilip ödemede düşebilir.
- Kısıtlar `NOT VALID` eklenir: yeni yazmaları denetler, eski satır açılışı durdurmaz. `ledger_grant_user` bir indeks olduğu için `NOT VALID` olamaz; iki hoş geldin satırı bulunan eski bir veritabanında kurulmaz. Servis yine çalışır; uyarı her açılışta PostgreSQL'in günlüğüne yazılır, servisinkine değil.
- Eski `processed_messages` ve `closed_orders` (30 gün) ile yayınlanmış outbox satırları (7 gün) yalnız açılışta silinir.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/api/v1/me/wallet` | API anahtarı (kapıda) + İç servis anahtarı + `X-User-Id` | Kullanıcının bakiyesini, para birimini (`KREDI`) ve son güncelleme zamanını döner; cüzdan yoksa hoş geldin bakiyesiyle açar. |
| GET | `/api/v1/me/holdings` | API anahtarı (kapıda) + İç servis anahtarı + `X-User-Id` | Kullanıcının sahip olduğu gramları sembol/bileşik bazında ortalama maliyet ve ürün adıyla listeler. |
| GET | `/api/v1/me/ledger` | API anahtarı (kapıda) + İç servis anahtarı + `X-User-Id` | Kullanıcının KREDI hareketlerini en yeniden eskiye `{entries, nextCursor, currency}` olarak döner. Sorgu: `limit` (1 ile 100 arası, varsayılan 50) ve `cursor` (önceki yanıtın `nextCursor` değeri, olduğu gibi geri verilir). Her satır `{id, kind, deltaElx, symbol, grams, orderId, compoundSlug, createdAt}` biçimindedir: `kind` `grant`, `buy`, `refund` ya da `sell`'dir; `deltaElx` işaretlidir; türün taşımadığı alanlar `null` gelir (`symbol` ve `grams` hoş geldin kredisinde, `orderId` yalnız alış ve iadede, `compoundSlug` yalnız satışta doludur). Hatalı girişte 400 (`limit must be between 1 and 100.`, `cursor is not valid.`), yetkisizde 401 döner. |
| POST | `/api/v1/desk/sell` | API anahtarı (kapıda) + İç servis anahtarı + `X-User-Id` | Gövde `{symbol, grams, compoundSlug?}`; sembol 1-3 harf, gram 0,0001 ile 1.000.000 arası olmalı; `compoundSlug` verilirse `[a-z0-9-]{1,64}` biçimine uymalıdır (boş slug saf element sayılır). `{symbol, grams, bid, proceedsElx, balanceElx, currency}` döner. İsteğe bağlı `Idempotency-Key` başlığı (UUID) yinelenen isteği zararsız yapar. Hatalı girişte 400 (`Idempotency-Key must be a UUID.`, `symbol and grams are required.`, `Could not determine bid for '<SEMBOL>'.`, `Unknown product.`, `Sale amount is too small.`, `No holdings for this symbol.`, `Insufficient holdings.`), anahtar başka bir satışa aitse 409 (`Idempotency-Key was already used for a different sale.`), yetkisizde 401 döner. Katalog ya da bileşik servisi yanıt veremiyorsa 503 ve `Retry-After: 5` (`The price cannot be asked right now. Try again in a few seconds.`): satış yapılmamıştır, aynı istek biraz sonra geçebilir. |
| GET | `/health` | Herkese açık | PostgreSQL ve RabbitMQ'yu yoklar; ikisi de ayaktaysa 200, değilse 503 döner. |
| GET | `/health/ready` | Herkese açık | `/health` ile aynıdır (hazır olma kontrolü). |
| GET | `/health/live` | Herkese açık | Sürecin ayakta olduğunu bağımlılık kontrolü yapmadan bildirir. |
| GET | `/info` | Herkese açık | Servis adı, sürümü ve sık kullanılan bağlantıları döner. |
| GET | `/actuator/health`, `/actuator/info` | Herkese açık | Spring Boot Actuator'ın standart sağlık ve bilgi uçları. |

Kapı (gateway) `/api/v1/me/**` ve `/api/v1/desk/**` isteklerinde kullanıcının API anahtarını doğrular, ardından isteğe `X-User-Id` ve `INTERNAL_API_KEY` başlıklarını ekleyip buraya iletir. Servise doğrudan gidilirse bu iki başlık elle verilmelidir. Tutar ve gramlar yanıtta dört ondalıklı kesin sayılardır (`10000.0000`). Bütün hatalar `application/problem+json`'dur; cümle eski istemciler için `error` alanında da durur, elde yeterli gram yoksa neden `reason` alanındadır (`no_holding`, `over_holding`).

## Mesajlar

| Yön | Olay | Ne zaman | Ne yapar |
|---|---|---|---|
| Dinler | `PaymentRequestedEvent` | Sipariş servisi stok ayrıldıktan sonra ödeme ister. | Siparişin durumunu, tavanı ve bakiyeyi denetleyip tutarı düşer; sonucu aşağıdaki iki olaydan biriyle bildirir. |
| Yayınlar | `PaymentProcessedEvent` | Ödeme düşüldüğünde ya da bu sipariş zaten ödenmişse. | Siparişin sevkiyat adımına geçmesini sağlar (`{orderId}`). |
| Yayınlar | `PaymentFailedEvent` | Bakiye yetmediğinde (`INSUFFICIENT_ELX`), tutar eksik, sıfır ya da tavanın üstündeyse (`Credit limit exceeded (50000 KREDI limit).`; sayı ayarlanan tavandır), sipariş zaten iade edilmişse (`ORDER_CANCELLED`) ya da müşterinin cüzdanı yoksa (`NO_WALLET`). | Siparişin başarısız sayılıp stoğun serbest bırakılmasını sağlar (`{orderId, reason}`). |
| Dinler | `PaymentRefundRequestedEvent` | Sipariş başarısız olduğunda ya da zaman aşımına uğradığında. | Bu sipariş için düşülmüş tutarı bir kez geri yazar; hiç düşülmemişse 0 KREDI'lik mezar taşı yazar. Cüzdan yoksa açmaz, siparişi `closed_orders`'a yazar. Teslim edilmiş siparişte kalıcı ret verir. |
| Dinler | `AssetsCreditedEvent` | Sevkiyat tamamlanıp sipariş `Completed` olduğunda. | Alınan gramları holdings'e bir kez ekler. Sipariş ödenmemiş ya da iade edilmişse mesaj denenmeden `wallet-service_failed` kuyruğuna park edilir. Müşterinin cüzdanı yoksa hesap silinmiştir; mesaj iz bırakmadan kabul edilir. |
| Dinler | `UserDeletedEvent` | identity-service bir hesabı sildiğinde ve yaklaşık yarım saat sonra bir kez daha. | O kullanıcıya ait her şeyi siler (`{userId, deletedAt}`); tekrarında silinecek bir şey kalmamıştır. |
| Yayınlar | `ElementSoldEvent` | `POST /api/v1/desk/sell` yeni bir satış yaptığında. | Stok servisinin gramları stoğa geri koymasını, kataloğun fiyatı aşağı itmesini tetikler (`{elementSymbol, grams, customerId}`; `grams` gerçekten satılan, 4 haneye yuvarlanmış miktardır). |

Tüm olaylar MassTransit zarfıyla, `Element.Shared.Events:<OlayAdı>` adlı fanout exchange'ler üzerinden taşınır. Servis kendi `wallet-service` kuyruğunu dinlediği dört exchange'e bağlar. Başarısız bir teslimatın sonu nedenine bağlıdır:

| Neden | Ne olur |
|---|---|
| Mesaj okunamıyor (bozuk JSON, türü yok, siparişi, müşterisi ya da teslim edilen gramı yok, tutar ya da gram alanı sayı değil) | Yeniden denenmez, doğrudan `wallet-service_failed` kuyruğuna park edilir; arkasındaki mesajları bekletmez. |
| İş kuralı kalıcı olarak reddediyor (ödenmemiş ya da iade edilmiş siparişin teslimi, teslim edilmiş siparişin iadesi, bozuk bir bakiye) | Aynı: yeniden denenmez, hemen park edilir. |
| Başka bir hata (ör. zaman aşımı, çakışma, programlama hatası) | 5 deneme (≈15 sn), sonra `wallet-service_failed`. |
| Veritabanına ulaşılamıyor | 5 denemeden sonra park edilmez, kuyruğa geri konur ve veritabanı dönünce işlenir. |
| Başka bir servisin olayı | Sessizce geçilir. |

Park edilen mesaj RabbitMQ arayüzünden incelenip `wallet-service` kuyruğuna geri taşınabilir. Sipariş bir kez ücretlendiği, iade ya da teslim edildiği için bir mesajı fazladan oynatmak zararsızdır.

## Kod haritası

### `wallet-service/src/main/java/com/elementmarket/wallet/WalletApplication.java`
Spring Boot uygulamasını başlatan giriş noktası.

| Fonksiyon | Ne yapar |
|---|---|
| `main(args)` | Cüzdan servisini ayağa kaldırır. |

### `wallet-service/src/main/java/com/elementmarket/wallet/config/DatabaseOutage.java`
Veritabanına ulaşılamadığında ne olacağı. İstekte ya da mesajda bir sorun yoktur, veritabanı dönünce aynısı çalışır. Diğer Java servisindeki kopyasıyla birebir aynıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `tellTheCallerToComeBack(outage)` | Denetleyicilerden çıkan veritabanı kesintisini `503`, `Retry-After: 5` ve problem gövdesiyle yanıtlar; .NET servisleriyle aynı metin. Havuz bağlantı için en çok 5 saniye bekler (`spring.datasource.hikari.connection-timeout`), yani yanıt da en geç o kadar sürer. Kapanmayıp donan bir veritabanı bağlantıyı açık tutar ve susar; süren sorgu o zaman 10 saniyede bırakılır (`data-source-properties.socketTimeout`). |
| `caused(failure)` | Hata zincirinde veritabanına erişilemediğini ya da geçici bir veritabanı hatasını gösteren bir neden varsa true döner. `RabbitConfig` mesajı park etmekle kuyruğa geri koymak arasında buna göre seçer. |

### `wallet-service/src/main/java/com/elementmarket/wallet/config/ProductionSecretsGuard.java`
Üretim benzeri ortamda zayıf ya da varsayılan `INTERNAL_API_KEY` ile açılmayı engelleyen başlangıç bekçisi.

| Fonksiyon | Ne yapar |
|---|---|
| `ProductionSecretsGuard(environment, internalApiKey)` | Ortamı ve iç anahtarı alır; anahtar yoksa boş metin olarak saklar. |
| `run(args)` | Üretim benzeri ortamda anahtar 32 karakterden kısaysa, geliştirme varsayılanıysa ya da örnek dosyalardaki yer tutucuyu (`changeme`, `replace-with`) içeriyorsa başlatmayı hata ile durdurur. |
| `isProductionLike()` | `ELEMENT_ENV=prod` ya da etkin Spring profili `production`/`prod` ise doğru döner. |

### `wallet-service/src/main/java/com/elementmarket/wallet/config/RabbitConfig.java`
RabbitMQ kuyruklarını (`wallet-service`, `wallet-service_failed`), dinlenen exchange'leri, bağlamaları ve başarısız teslimatın sonunu tanımlar.

| Fonksiyon | Ne yapar |
|---|---|
| `walletQueue()` | Kalıcı `wallet-service` kuyruğunu oluşturur. |
| `walletFailedQueue()` | Park edilen mesajların bekletildiği kalıcı `wallet-service_failed` kuyruğunu oluşturur. |
| `hopelessMessagesAreNotRetried()` | `MalformedMessageException` ile `PermanentRefusalException`'ı yeniden denemelerin dışında tutar: okunamayan mesaj da kalıcı ret de beklemekle değişmez, kuyruğu 15 sn bekletmeden park edilir. |
| `walletFailedRecoverer(rabbitTemplate)` | Dinleyici yeniden denemeleri (`spring.rabbitmq.listener.simple.retry`) tükenince mesajı `wallet-service_failed` kuyruğuna yeniden yayınlar (order-service ile aynı `*_failed` düzeni). Hata veritabanına ulaşılamamasıysa park etmez, mesajı kuyruğa geri koyar: işleyiciler idempotent, park edilen bir iade ya da varlık kaydı ise müşterinin hiç geri alamayacağı para olurdu. |
| `walletListenerCustomizer()` | Broker el sıkışma sırasında bağlantıyı kapatınca (ör. RabbitMQ hâlâ açılıyorken) dinleyicinin kalıcı olarak durmasını engeller; bağlanmayı denemeye devam eder. |
| `paymentRequestedExchange()` | `PaymentRequestedEvent` için kalıcı fanout exchange tanımlar. |
| `paymentRefundExchange()` | `PaymentRefundRequestedEvent` için kalıcı fanout exchange tanımlar. |
| `assetsCreditedExchange()` | `AssetsCreditedEvent` için kalıcı fanout exchange tanımlar. |
| `userDeletedExchange()` | `UserDeletedEvent` (identity-service'in hesap silme duyurusu) için kalıcı fanout exchange tanımlar. |
| `bindPaymentRequested(walletQueue, paymentRequestedExchange)` | Cüzdan kuyruğunu ödeme isteği exchange'ine bağlar. |
| `bindPaymentRefund(walletQueue, paymentRefundExchange)` | Cüzdan kuyruğunu iade isteği exchange'ine bağlar. |
| `bindAssetsCredited(walletQueue, assetsCreditedExchange)` | Cüzdan kuyruğunu varlık yazma exchange'ine bağlar. |
| `bindUserDeleted(walletQueue, userDeletedExchange)` | Cüzdan kuyruğunu hesap silme exchange'ine bağlar. |
| `durableFanout(eventTypeName)` | Olay adından MassTransit uyumlu, kalıcı ve otomatik silinmeyen bir fanout exchange üretir. |

### `wallet-service/src/main/java/com/elementmarket/wallet/config/WalletSettings.java`
Tavan, hoş geldin bakiyesi, katalog/bileşik adresleri, spread oranı ve iç anahtarı taşıyan değişmez ayar kaydı. Tutarlar `BigDecimal`'dir. `CREDIT_LIMIT` boş bırakılmışsa 50.000 sayılır; sıfır ya da negatifse servis açılmaz, yoksa her siparişi reddederdi. Spread 0'dan küçük ya da 1 ve üstüyse de açılmaz; öyle bir oranla satış fiyatı negatif çıkardı.

### `wallet-service/src/main/java/com/elementmarket/wallet/config/WalletWiring.java`
Kullanım durumlarını portlarından kuran ve relay zamanlayıcısını açan (`@EnableScheduling`) yer.

| Fonksiyon | Ne yapar |
|---|---|
| `walletSettings(creditLimit, welcomeGrant, catalogUrl, compoundUrl, spreadPct, internalApiKey)` | `wallet.*` ve `internal.api-key` ayarlarını tek bir `WalletSettings` nesnesinde toplar. |
| `transactions(transactionManager)` | Bütün kullanım durumlarının ve relay'in kullandığı işlem sınırı; yalıtımı açıkça READ COMMITTED yapar. |
| `walletService(wallets, outbox, tx, settings)` | Saga ve hesap kullanım durumlarını kurar. |
| `deskService(wallets, outbox, market, tx, settings)` | Masadan satışı kurar. |

Kod üç katmana ayrılır ve bağımlılıklar yalnız içe doğru gider (ayrıntı: [ADR 0003](../adr/0003-service-layering-outbox-tdd.md)):

- `domain/`: iş kuralları. Spring, SQL ve RabbitMQ bilmez; saf Java birim testleriyle sınanır.
- `application/`: kullanım durumları ve portlar (`WalletRepository`, `Outbox`, `Market`). Bakiyeyi değiştiren her kullanım durumu tek bir veritabanı işlemidir.
- `infrastructure/`, `messaging/`, `web/`: portların JDBC, HTTP ve RabbitMQ uygulamaları ile HTTP ve kuyruk girişleri.

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/Money.java`
Negatif olamayan, 4 haneli KREDI tutarı (value object). İki tutar değerleri aynıysa eşittir; negatif bakiye bu tiple ifade edilemez.

| Fonksiyon | Ne yapar |
|---|---|
| `Money(amount)` | Tutarı 4 haneye yarım-yukarı yuvarlar; boş ya da negatif tutarı reddeder. |
| `plus(other)` / `minus(other)` | Toplar ya da çıkarır; sonuç negatif olacaksa hata fırlatır. |
| `isZero()` / `compareTo(other)` | Sıfır mı diye bakar; iki tutarı karşılaştırır. |

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/UnitPrice.java`
Bir gramın KREDI fiyatı: sıfırdan büyük ve hiç yuvarlanmaz. `Money`'den ayrı tiptir, çünkü 0,001676'lık bir fiyatı 4 haneye yuvarlamak (0,0017) ucuz ürünlerde %1,4 fazla ödetirdi. Fiyat ancak bütün işlem için, bir kez paraya döner.

| Fonksiyon | Ne yapar |
|---|---|
| `times(factor)` | Bileşiğin çarpanıyla çarpar. |
| `lessSpread(spread)` | Yalnız son işlem fiyatı biliniyorsa masanın fiyatını bulur: 0,008 spread, fiyatın %0,8 altıdır. |
| `payoutFor(grams)` | Fiyat × gram; sonuç 4 haneye aşağı kesilir, ödeme işlemin değerini hiç aşmaz (0,5 × 0,0001 → 0). |
| `UnitPrice.paid(total, grams)` | Bitmiş bir işlemde gram başına gerçekten ödenen fiyat; yinelenen satış isteğinin yanıtında kullanılır. |
| `rounded()` | Yanıtta göstermek için 4 haneli hâli. |

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/Grams.java`
Negatif olamayan, 4 haneli gram miktarı. `Money` ile ayrı tip olduğu için tutar ile miktar karıştırılamaz.

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/Symbol.java`
Holding'in anahtarı olan kimyasal sembol: boş olamaz, en çok 10 karakter, hep büyük harf. `au` ile `AU` bu yüzden iki ayrı holding olamaz. Böyle bir elementin gerçekten var olup olmadığı kataloğun işidir.

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/Wallet.java`
Cüzdan bağlamının aggregate root'u: bir kullanıcının bakiyesi ve onu değiştiren kurallar. Bakiye ve holding gramları yalnız bu metotlarla değişir. Siparişin durumuna göre verilen kararlar Tasarım ilkeleri bölümündeki tablodadır.

| Fonksiyon | Ne yapar |
|---|---|
| `charge(order, amount, creditLimit)` | Önce siparişin başına ne geldiğine bakar, yeniyse tavanı ve bakiyeyi denetler; `CHARGED`, `ALREADY_CHARGED`, `INSUFFICIENT_FUNDS`, `OVER_LIMIT` ya da `ORDER_CANCELLED` döner. |
| `refund(order)` | Ücretlenen tutarı geri yazar ve döner; ücretlenmemiş siparişte 0 (mezar taşı), daha önce iade edilmişte boş döner. Teslim edilmiş siparişte `PermanentRefusalException` fırlatır. |
| `receiveAssets(order, holding, grams, totalPaid)` | Ödenmiş siparişin gramlarını holding'e ekler; daha önce eklenmişse `false` döner. Ödenmemiş ya da iade edilmiş siparişte `PermanentRefusalException` fırlatır. |
| `sell(holding, grams, bid)` | Gramları holding'ten düşer, `bid × gram` tutarını bakiyeye ekler ve `Sold` döner; olmuyorsa nedenini döner ve hiçbir şeyi değiştirmez. |

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/OrderPayment.java`
Bir siparişin bu cüzdandaki yeri: `NotCharged`, `Paid`, `Delivered` ya da `Refunded`. Defterden, `asset_credits`'ten ve `closed_orders`'tan, cüzdan kilidi altında okunur; karar sırasında değişemez.

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/PermanentRefusalException.java`
Kayıtla çelişen ve yarın da çelişecek olan istek. `RabbitConfig` böyle bir olayı denemeden park eder. Sonucu değişebilecek bir hata ya da programlama hatası başka bir tip fırlatır ve denemeleri korunur.

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/ChargeOutcome.java`
Ödeme denemesinin sonucu. `OVER_LIMIT` sıfır tutarı da kapsar. `NO_WALLET`'ı `Wallet` değil kullanım durumu verir, çünkü soracak bir cüzdan yoktur. Uygulama katmanı bunu `PaymentProcessedEvent` ya da nedenli `PaymentFailedEvent`'e çevirir.

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/SaleOutcome.java`
Masadan satışın sonucu: kazanılan KREDI (`Sold`) ya da neden hiçbir şeyin değişmediği (`TOO_SMALL`, `NO_HOLDING`, `OVER_HOLDING`).

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/Holding.java`
Bir kullanıcının bir element ya da bileşik ürününden sahip olduğu gramlar ve ağırlıklı ortalama maliyeti. `ELEMENTAL` sabiti saf elementin slug'ıdır.

| Fonksiyon | Ne yapar |
|---|---|
| `isPlainElement(symbol, slug)` | Slug boşsa, `elemental` ise, sembolün kendisiyse ya da `elemental-<sembol>` ise saf elementtir. |
| `add(grams, totalPaid)` | Gram ekler, ortalama maliyeti `(eski gram × eski maliyet + ödenen toplam) / bütün gram` olarak bir kez, en sonda 4 haneye yuvarlar. Yalnız `Wallet` çağırabilir. |
| `remove(grams)` | Satılan gramları düşer; kalanın ortalama maliyeti değişmez. Elde olandan fazlasını reddeder. Yalnız `Wallet` çağırabilir. |
| `covers(grams)` / `isEmpty()` | Eldeki gram yetiyor mu, hiç var mı? |
| `relabel(productLabel)` | Ürün adını son teslimatın adıyla değiştirir. |

### `wallet-service/src/main/java/com/elementmarket/wallet/domain/LedgerEntry.java`
Değiştirilemeyen defterin bir satırı (`grant`, `buy`, `refund`, `sell`). Her bakiye değişikliği aynı işlemde bir satır olarak yazılır, böylece bakiye her zaman geçmişinden açıklanabilir. Kurucu metot anlamsız satırı (siparişsiz alış, 0 KREDI'lik satış, ne sattığını söylemeyen satış) reddeder; `ledger_entry_shape` kısıtı aynı kuralı veritabanında söyler.

| Fonksiyon | Ne yapar |
|---|---|
| `grant(…)` / `buy(…)` / `refund(…)` / `sell(…)` | Türüne göre doğru alanlarla satır üretir. |
| `Kind.column()` | Türün `kind` sütununa yazılan küçük harfli adını döner. |
| `Kind.signum()` | Bakiyeden KREDI çıkaran tek tür olan alış için -1, bakiyeye ekleyen diğer türler için +1 döner. |
| `Kind.ofColumn(column)` | Sütun değerinden türü bulur; defterin hiç yazmadığı bir değerde hata fırlatır. |

### `wallet-service/src/main/java/com/elementmarket/wallet/application/LedgerPage.java`
Defterin okuma modeli: en yeniden eskiye bir sayfa satır (`Line`) ve bir sonraki, daha eski sayfanın başladığı yer (`Cursor`; son sayfada `null`).

| Fonksiyon | Ne yapar |
|---|---|
| `Line.delta()` | Satırın bakiyede yaptığı değişikliği döner: alışta eksi, diğer türlerde artı. |
| `Cursor.encode()` | İmleci istemciye verilen metne çevirir: epoch'tan beri mikrosaniye (sütunun hassasiyeti), alt çizgi ve satır kimliği. |
| `Cursor.parse(text)` | `encode`'un yazdığı metni okur; başka her şey için (boş, eksik parça, sayı olmayan ya da eksi zaman, UUID olmayan ya da kısa yazılmış kimlik) boş döner. |

### `wallet-service/src/main/java/com/elementmarket/wallet/application/WalletCommand.java`
Başka servislerin broker üzerinden isteyebildikleri, bu bağlamın kendi sözleriyle: `ChargeOrder`, `RefundOrder`, `CreditAssets`, `EraseAccount`. Küme kapalıdır (`sealed`).

### `wallet-service/src/main/java/com/elementmarket/wallet/application/WalletService.java`
Saga'nın ve hesap sayfalarının kullanım durumları. Değiştiren her metot tek bir ACID işlemidir: teslimatı kaydeder, cüzdan satırını kilitler, kararı `Wallet`'a bırakır, sonra yeni durumu, defter satırını ve giden olayı yazar. Hepsi birlikte commit edilir ya da hiçbiri edilmez. Cüzdanı yalnız `walletOf` ile masadan satış açar; olayları işleyen metotlar cüzdan yoksa onu yok sayar, açmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `chargeOrder(order)` | Ödemeyi düşer ve saga yanıtını (`PaymentProcessedEvent` ya da `PaymentFailedEvent`) outbox'a yazar; cüzdan yoksa yanıt `NO_WALLET`'tır. Teslimat daha önce işlendiyse boş döner. |
| `refundOrder(order)` | İptal edilen siparişi bir kez iade eder; ücretlenmemişse 0 tutarlı mezar taşı yazar, cüzdan yoksa siparişi `closeWithoutWallet` ile kapatır. |
| `creditAssets(order)` | Teslim edilen gramları ödenen fiyattan bir kez ekler ve ekleyip eklemediğini döner; daha önce eklenmişse ya da cüzdan yoksa (hesap silinmiş) `false`. Ödenmemiş ya da iade edilmiş siparişte `PermanentRefusalException` fırlatır (mesaj hemen park edilir). |
| `walletOf(userId)` | Cüzdanı gerekirse hoş geldin bakiyesiyle açar; bakiye ve son güncelleme zamanını döner. |
| `eraseAccount(account)` | Silinen hesaba ait her şeyi tek işlemde kaldırır ve silinen satır sayısını döner; hiçbir şey yoksa `0`. |
| `holdingsOf(userId)` | Sıfırdan büyük holding'leri döner. |
| `ledgerOf(userId, before, limit)` | Defterin bir sayfasını en yeniden eskiye döner: `before` imlecinden sonraki (ilk sayfa için `null`) en çok `limit` satır. Bir fazla satır isteyerek daha eski sayfa olup olmadığını ikinci bir sayım sorgusu olmadan anlar. Yalnız okur, cüzdan açmaz. |
| `queueSagaReply(orderId, outcome)` | Sonucu olaya çevirir; ret cümlesindeki tavan ayarlanan tavandır. |

### `wallet-service/src/main/java/com/elementmarket/wallet/application/DeskService.java`
Masadan satışın kullanım durumu. Fiyat ağdan geldiği için önce o alınır; satışın kendisi tek bir ACID işlemidir.

| Fonksiyon | Ne yapar |
|---|---|
| `sell(request)` | Anahtarlı istekte önce daha önceki satışı arar (katalog kapalıyken bile yanıt verebilmek için), sonra fiyatı ve ürünü sorar, en son satışı yapar. |
| `sellAt(bid, slug, request)` | Cüzdanı kilitler, aynı anahtarı kilit altında bir kez daha arar (aynı anda gelen iki istekten yalnız biri satsın diye), kararı `Wallet.sell`'e bırakır ve sonucu yazar. |
| `earlierAnswer(request)` | Bu anahtarla yapılmış satış varsa ilk yanıtını (ödenen fiyat ve tutarla) kurar; satış başkaysa `KeyReused` döner. |

### `wallet-service/src/main/java/com/elementmarket/wallet/application/SellGrams.java`
Masadan satış isteği: kullanıcı, sembol, gram, isteğe bağlı bileşik ve anahtar.

| Fonksiyon | Ne yapar |
|---|---|
| `ledgerId()` | Satışın defter kimliği. Anahtarlı istekte kullanıcı ve anahtardan türetilir: aynı istek hep kendi satırını bulur, bir hesabın anahtarı başkasınınkiyle çakışmaz. |
| `isRepeatOf(sale)` | Kayıtlı satış bu isteğin aynısı mı (sembol, ürün, gram)? |

### `wallet-service/src/main/java/com/elementmarket/wallet/application/SellResult.java`
Satış isteğinin olası sonuçları: `Completed`, `PriceUnavailable` (böyle bir fiyat yok), `MarketUnavailable` (fiyat şu an sorulamıyor), `UnknownProduct`, `KeyReused`, `Refused`. Yalnız `Completed` bir şey değiştirmiştir. HTTP karşılıklarını `DeskController` seçer.

### `wallet-service/src/main/java/com/elementmarket/wallet/application/Market.java`
Fiyatı ve bileşikleri bilen servislere açılan port: `bidFor(symbol)` ve `compound(symbol, slug)`. Uygulaması ağa çıktığı için yalnız işlem açık değilken çağrılır. Boş yanıt "soruldu, böyle bir şey yok" demektir. Sorulamadıysa `MarketUnavailableException` fırlatır.

### `wallet-service/src/main/java/com/elementmarket/wallet/application/MarketUnavailableException.java`
Fiyatı ya da ürünü bilen servis yanıt veremedi: kapalı, yavaş, dolu ya da anlamsız konuşuyor. Ürün var olabilir, bu yüzden müşteriye "bilinmiyor" değil "biraz sonra yine dene" denir.

### `wallet-service/src/main/java/com/elementmarket/wallet/application/WalletRepository.java`
Cüzdan aggregate'inin kalıcılık portu. Arayüz uygulama katmanına aittir, JDBC sınıfı onu uygular; böylece iş kuralları SQL'e bağımlı olmaz. Her metot çağıranın işlemine katılır.

| Fonksiyon | Ne yapar |
|---|---|
| `markDelivered(delivery)` | Teslimatı bir kez kaydeder; daha önce işlendiyse `false` döner. |
| `lockOrOpen(userId, welcomeGrant)` | Cüzdanı işlem sonuna kadar kilitler, yoksa hoş geldin bakiyesiyle açar; ikisi tek adımdır. Yalnız sahibinin kendi isteği için. |
| `lock(userId)` | Aynı kilitle okur, cüzdan yoksa boş döner. Yokluk da kilitlidir: işlem bitmeden kimse o cüzdanı açamaz. |
| `closeWithoutWallet(orderId)` | Cüzdanı olmayan müşterinin siparişini kapatır; yalnız sipariş kimliğini ve zamanı saklar. |
| `paymentOf(orderId, userId)` | Siparişin ödeme durumunu okur; kilitten sonra çağrılır. |
| `markAssetsCredited(orderId, userId)` | Siparişin gramlarının yazıldığını kaydeder; ikinci kayıt hata verir. |
| `lockHolding(userId, symbol, compoundSlug)` / `saveHolding(userId, holding)` | Holding'i kilitleyerek okur; yazar ya da boşaldıysa siler. |
| `save(wallet)` / `record(entry)` / `record(id, entry)` | Bakiyeyi yazar; deftere satır ekler (anahtarlı satışta seçilen kimlikle). |
| `saleUnder(ledgerId)` | Bu kimlikle kayıtlı satışı bulur. |
| `view(userId)` / `holdings(userId)` | Kilitsiz okur; `view` cüzdan yoksa boş döner. |
| `ledger(userId, before, limit)` | Defter satırlarını en yeniden eskiye, mezar taşları hariç döner. |
| `erase(userId)` | Silinen hesabın bütün satırlarını kaldırır, sayısını döner. |

### `wallet-service/src/main/java/com/elementmarket/wallet/application/Outbox.java`
Giden olaylar için port. Uygulaması çağıranın işlemine yazar: olay, ona yol açan değişiklik commit edildiyse vardır.

### `wallet-service/src/main/java/com/elementmarket/wallet/application/Delivery.java`
Bir broker teslimatının kimliği (`messageId`, olay türü, sipariş). `processed_messages`'a etkileriyle aynı işlemde bir kez yazılır.

### `wallet-service/src/main/java/com/elementmarket/wallet/infrastructure/JdbcWalletRepository.java`
`WalletRepository`'nin JDBC uygulaması; iş kuralı içermez.

| Fonksiyon | Ne yapar |
|---|---|
| `lockOrOpen(userId, welcomeGrant)` | Cüzdanı kilitler ya da hoş geldin satırıyla açar. Bakiye ayrı bir cümleyle okunur ki kilidi bırakanın yazdığı görülsün. |
| `lock(userId)` | `lockOrInsert` ile kilitler; satır yeni eklendiyse aynı işlemde siler ve boş döner. |
| `lockOrInsert(userId, balance)` | Kilidin kendisi: `INSERT … ON CONFLICT DO UPDATE … WHERE FALSE` satır varsa kilitler, yoksa ekler. |
| `load(userId)` | Kilitli bakiyeyi okur; sıfırın altında kayıtlı eski bir bakiyeyi `PermanentRefusalException` ile reddeder. |
| `paymentOf(orderId, userId)` | `ledger`, `asset_credits` ve `closed_orders`'a tek sorguda bakar ve `OrderPayment`'e çevirir. |
| `erase(userId)` | Önce aynı kilidi alır (gerekirse geçici bir satır ekleyerek; o satır sayılmaz), sonra `holdings`, `ledger`, `asset_credits`, kullanıcıyı anan yayınlanmış `outbox` satırlarını ve `wallets` satırını siler; henüz yayınlanmamış bir olay (ör. stoğa geri konacak satış) yerinde kalır. |
| `ledger(userId, before, limit)` | `(created_at, id)` üzerinden imleçle (keyset) sayfalar ve `ledger_user_time` indeksini geriye doğru okur; bir sayfanın maliyeti ne kadar geride olduğuna bağlı değildir. `ledger_entry_valid` kısıtından eski, kurala uymayan satırları dışarıda bırakır ki sahibinin bütün defteri hata vermesin. |

### `wallet-service/src/main/java/com/elementmarket/wallet/infrastructure/HttpMarket.java`
`Market` portunun HTTP uygulaması: kataloğun ticker'ına ve bileşik servisine sorar, onların JSON'unu bu bağlamın tiplerine çevirir. Yalnız 404 ve fiyatsız yanıt "yok" demektir. Kapalı, dolu (429, 5xx) ya da JSON konuşmayan komşu uyarı olarak loglanır ve `MarketUnavailableException` olur. Zaman aşımları 2 sn bağlantı, 5 sn okumadır.

| Fonksiyon | Ne yapar |
|---|---|
| `bidFor(symbol)` | Ticker'daki `bid` değerini, yoksa `last` fiyatının spread kadar altını döner. |
| `compound(symbol, slug)` | Bileşiği bulur; başka bir elementin bileşiğiyse ya da çarpanı yoksa boş döner. Slug'ın kayıtlı yazımını döner ki aynı ürün iki holding'e bölünmesin. |
| `isMadeOf(symbol, compound)` | Bileşik bu elementten mi yapılmış? Elementini söylemeyen bileşik de reddedilir, çünkü fiyatı elementin alış fiyatından çıkar; order-service aynı kuralı uygular. |
| `positive(node, camelName, pascalName)` / `text(node, camelName, pascalName)` | Alanı iki yazımdan biriyle okur; sıfırdan büyük bir sayı ya da dolu bir metin değilse boş döner. |

### `wallet-service/src/main/java/com/elementmarket/wallet/infrastructure/JdbcOutbox.java`
Olayı JSON olarak `outbox` tablosuna, çağıranın işlemi içinde yazar.

### `wallet-service/src/main/java/com/elementmarket/wallet/infrastructure/OutboxRelay.java`
Commit edilmiş outbox satırlarını en eskiden başlayarak yayınlar; her satır kendi işleminde, `FOR UPDATE SKIP LOCKED` ile kilitlenir (ikinci bir kopya sıradakini alır).

| Fonksiyon | Ne yapar |
|---|---|
| `poll()` | `wallet.outbox.poll-ms` aralığıyla çalışır; hata olursa uyarı loglar ve bir sonraki turda tekrar dener. |
| `publishPending()` | Bekleyen satırları tek tek yayınlar (tur başına en fazla 100) ve ilk hatada durur; yayınlanamayan satır beklemede kalır. |

### `wallet-service/src/main/java/com/elementmarket/wallet/infrastructure/RabbitOutboxPublisher.java`
Bir outbox satırını olay adıyla aynı isimli fanout exchange'e, satır kimliğini `messageId` yaparak yollar ve broker onayını (`waitForConfirmsOrDie`, 5 sn) bekler.

### `wallet-service/src/main/java/com/elementmarket/wallet/messaging/MassTransitMessage.java`
.NET ve Node servisleriyle aynı MassTransit zarf biçimini okuyup yazan yardımcı sınıf; alan adlarını hem camelCase hem PascalCase kabul eder.

| Fonksiyon | Ne yapar |
|---|---|
| `typeOf(body, mapper)` | Zarftaki `messageType` URN'inden kısa olay adını çıkarır; yoksa boş (null) döner. |
| `messageOf(body, mapper)` | Zarftaki `message` gövdesini, zarf yoksa tüm belgeyi döner. |
| `messageIdOf(body, mapper)` | Zarftaki `messageId` değerini döner; yoksa null döner. |
| `text(message, camelName, pascalName)` | Metin alanını iki yazımdan biriyle okur; bulunamazsa null döner. |
| `decimal(message, camelName, pascalName)` | Sayı alanını `double`'a hiç çevirmeden `BigDecimal` olarak okur; metin olarak yazılmış sayıyı da kabul eder, çünkü MassTransit C# `decimal`'ini öyle yazar. Alan yoksa 0 döner; alan var ama sayı değilse mesaj okunamaz sayılır (`MalformedMessageException`), hiçbir zaman 0 değil. |
| `publishBody(mapper, typeName, payload, messageId)` | Yükü verilen `messageId` ve yeni bir `conversationId` ile MassTransit zarfına sarar; outbox satır kimliğini verir, böylece yeniden yollanan satır aynı kimliği taşır. |
| `headers(typeName)` | MassTransit tüketicilerinin beklediği `MT-Message-Type` ve `Content-Type` başlıklarını üretir. |
| `exchange(typeName)` | Olay adına karşılık gelen exchange adını (`Element.Shared.Events:<Ad>`) döner. |
| `findField(message, camelName, pascalName)` | İki yazımdan ilk dolu (null olmayan) alanı bulur. |

### `wallet-service/src/main/java/com/elementmarket/wallet/messaging/WalletMessageTranslator.java`
Gelen zarfı bu bağlamın komutuna çeviren sınır (anti-corruption layer). Veritabanı ya da broker bilmez, bu yüzden bütün garip mesajlar burada saf birim testiyle sınanır.

| Fonksiyon | Ne yapar |
|---|---|
| `translate(body)` | Bilinen dört olayı komuta çevirir, başka olayda boş döner. Bizim olayımız okunamıyorsa `MalformedMessageException` fırlatır. |
| `charge(delivery, event)` | Tutarı eksik ya da negatif istek de bir istektir: 0 olarak geçer ve saga'ya ret yanıtı gider; mesaj park edilseydi sipariş zaman aşımını beklerdi. |
| `credit(delivery, event)` | Gramı ya da fiyatı olmayan teslimatı reddeder; bileşik verilmemişse saf element sayar. |
| `delivery(body, eventType, event)` | Zarftaki `messageId`'yi kullanır; yoksa olay türü ve siparişten sabit bir kimlik türetir. |

### `wallet-service/src/main/java/com/elementmarket/wallet/messaging/MalformedMessageException.java`
Bu servise gönderilmiş ama komuta çevrilemeyen mesaj. Yeniden denemek işe yaramayacağı için doğrudan `wallet-service_failed` kuyruğuna gider.

### `wallet-service/src/main/java/com/elementmarket/wallet/messaging/WalletListener.java`
`wallet-service` kuyruğunun giriş adaptörü: mesajı çevirtir ve istediği tek kullanım durumunu çağırır. İşlem ve tekrar koruması kullanım durumundadır.

| Fonksiyon | Ne yapar |
|---|---|
| `onMessage(message)` | Gövdeyi `WalletMessageTranslator`'a verir; komut çıkarsa `handle`'a geçirir. |
| `handle(command)` | Komutun türüne göre `chargeOrder`, `refundOrder`, `creditAssets` ya da `eraseAccount`'u çağırır. |
| `creditAssets(credit)` / `eraseAccount(erase)` | Ne yapıldığını loglar. Müşterinin kimliği hiçbir satırda yoktur: teslimde sipariş, silmede yalnız satır sayısı yazılır. |

### `wallet-service/src/main/java/com/elementmarket/wallet/web/HealthController.java`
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

### `wallet-service/src/main/java/com/elementmarket/wallet/web/GatewayAuth.java`
Kapıya duyulan güven: iç anahtar doğruysa (sabit sürede karşılaştırılır, yanıt süresi anahtarı sızdırmaz) ve `X-User-Id` geçerli bir UUID ise kullanıcıyı döner, değilse 401.

### `wallet-service/src/main/java/com/elementmarket/wallet/web/Problem.java`
Bütün servislerin kullandığı `application/problem+json` hata yanıtı. Fırlatılır, böylece controller yalnız başarılı yolu anlatır. Cümleyi eski istemciler için `error` alanına da koyar; `withReason` makinenin okuyacağı nedeni ekler, `comeBack` "biraz sonra yine dene" yanıtını (`503`, `Retry-After: 5`) kurar.

### `wallet-service/src/main/java/com/elementmarket/wallet/web/WalletController.java`
Kullanıcının kendi hesabını okuduğu uçların HTTP adaptörü.

| Fonksiyon | Ne yapar |
|---|---|
| `wallet(key, userId)` | Bakiyeyi `{balanceElx, currency, updatedAt}` olarak döner. |
| `holdings(key, userId)` | Holding'leri kablo biçimine çevirip liste olarak döner. |
| `ledger(key, userId, limitText, cursorText)` | `limit` ve `cursor`'ı doğrular, sayfayı `WalletService.ledgerOf`'tan alır ve `{entries, nextCursor, currency}` olarak döner. |
| `toHoldingJson(holding)` | Holding'i `{symbol, grams, avgCostElx, compoundSlug, productLabel}` biçimine çevirir; etiket yoksa sembolü kullanır. |
| `toLedgerJson(line)` | Defter satırını kablo biçimine çevirir; `compoundSlug` yalnız satışta doludur (alış ürünü değil elementi ve siparişini saklar), türün taşımadığı alanlar `null`'dır. |

### `wallet-service/src/main/java/com/elementmarket/wallet/web/DeskController.java`
Masadan satış ucunun HTTP adaptörü.

| Fonksiyon | Ne yapar |
|---|---|
| `sell(key, userId, idempotencyKey, body)` | Kullanıcıyı tanır, anahtarı ve gövdeyi okur, `DeskService.sell`'i çağırır. |
| `read(caller, saleKey, body)` | Sembolü, gram aralığını ve `compoundSlug` biçimini doğrular; uymazsa 400. |
| `answer(request, result)` | `SellResult`'ın her türünü yanıta çevirir: satış özeti, 400, 409 ya da 503. |
| `refusal(reason)` | Cüzdanın ret nedenini cümleye ve `reason` alanına çevirir. |

### `wallet-service/src/main/resources/application.yml`
Port, veritabanı, RabbitMQ, cüzdan ayarları ve Actuator ayarlarını ortam değişkenlerine bağlayan yapılandırma dosyası. Ayrıca: JSON sayıları `BigDecimal` olarak okunur (`use-big-decimal-for-floats`), relay için broker onayı açıktır (`publisher-confirm-type: simple`), şema hatasında açılış durur (`continue-on-error: false`), kapanış adımı başına 5 sn sınır (`timeout-per-shutdown-phase`), katalog/bileşik HTTP çağrıları için 2 sn bağlantı ve 5 sn okuma zaman aşımı, dinleyici için 5 denemeli yeniden deneme (1 sn başlangıç, ×2 artış), çerçevenin kendi ürettiği hatalar (okunamayan gövde, bilinmeyen yol, yanlış metot) da problem+json döner (`spring.mvc.problemdetails.enabled`).

### `wallet-service/src/main/resources/schema.sql`
Her açılışta çalışan, yalnız ekleyen şema: `wallets`, `holdings`, `ledger`, `asset_credits`, `closed_orders`, `processed_messages` ve `outbox` tabloları ile kod yanlış olsa bile veritabanının uyguladığı kurallar (hangisinin neyi koruduğu Tasarım ilkeleri bölümündeki tabloda). Kurallar şöyle eklenir:

- CHECK kısıtları `NOT VALID`'dir: her yeni yazımı denetler ama eski satırları taramaz, böylece eski bir satır açılışı yeniden başlatma döngüsüne sokamaz. Her biri tek cümlede kaldırılıp yeniden eklenir; iki cümle olsaydı arada başka bir kopya yasak bir satır yazabilirdi.
- Yabancı anahtarlar yalnız yoksa eklenir, çünkü eklemek iki tabloyu da kilitler. Önce `wallets` kilitlenir ve en çok 5 sn beklenir (`lock_timeout`), böylece hâlâ çalışan önceki sürümle karşılıklı kilitlenme olmaz. `asset_credits` satırları cüzdanla birlikte silinir (`ON DELETE CASCADE`): bu tabloyu bilmeyen önceki sürüm de güncelleme sırasında ya da geri dönülürse hesap silebilir.
- `asset_credits` tablosundan önceki teslimatlar, `processed_messages`'ta kaydı duran (son 30 gün) siparişler için geriye dönük doldurulur. Aktarılmış siparişler sonraki açılışlarda yeniden taranmaz.
- `ledger_user_time` indeksi (`user_id, created_at, id`) defter ucuna ve hesap silmeye hizmet eder.
- Yayınlanmış outbox satırları 7 gün, tekrar işaretleri ile `closed_orders` satırları 30 gün sonra silinir.

### `wallet-service/Dockerfile` ve `wallet-service/pom.xml`
Maven ile derleyip JRE 21 Alpine imajında `app.jar` olarak çalıştıran Docker tarifi ve bağımlılık listesi. İmaj `nobody` kullanıcısıyla çalışır, sağlık kontrolü taban imajdaki busybox `wget`'i kullanır ve JVM bellek bitince (`-XX:+ExitOnOutOfMemoryError`) kapanır ki Docker yeniden başlatsın. Derlemeden önce kaynak dosyaların zamanları yenilenir: Testcontainers gibi bağlamı 1970 tarihli gönderen derleyicilerde Maven aksi halde `schema.sql`'i jar'a koymaz.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `SPRING_DATASOURCE_URL` | `jdbc:postgresql://localhost:5434/element_wallet_db` | Cüzdan veritabanının adresi. |
| `SPRING_DATASOURCE_USERNAME` | `element_wallet` | Veritabanı kullanıcı adı: servisin kendi rolü, yalnız `element_wallet_db`'ye girebilir. |
| `SPRING_DATASOURCE_PASSWORD` | `<yerel-varsayılan>` | Veritabanı parolası (yalnızca yerel geliştirme varsayılanı). |
| `RABBITMQ_HOST` | `localhost` | RabbitMQ sunucusu. |
| `RABBITMQ_PORT` | `5672` | RabbitMQ portu. |
| `RABBITMQ_USERNAME` | `guest` | RabbitMQ kullanıcı adı. |
| `RABBITMQ_PASSWORD` | `<yerel-varsayılan>`| RabbitMQ parolası. |
| `CREDIT_LIMIT` | `50000` | Tek bir siparişte düşülebilecek en yüksek KREDI tutarı, kendisi dahil (`wallet.credit-limit`). Noktalı düz ondalık sayıdır (`50000`, `1234.5`). Boş bırakılırsa varsayılan geçerlidir; sıfır, negatif ya da sayı olmayan değerle servis açılmaz. order-service de aynı değişkeni okur, ikisine aynı değer verilmelidir. |
| `WALLET_WELCOME_GRANT` | `10000` | Yeni cüzdana yazılan hoş geldin bakiyesi; herkese açık kurulum 1000 kullanır. |
| `CATALOG_SERVICE_URL` | `http://localhost:5002` | Ticker (`bid`/`last`) için katalog servisinin adresi. |
| `COMPOUND_SERVICE_URL` | `http://localhost:5007` | Bileşik ürün bilgisi için bileşik servisinin adresi. |
| `MARKET_SPREAD_PCT` | `0.008` | Ticker'da `bid` yoksa `last` fiyatından düşülen oran; 0 ya da büyük, 1'den küçük olmalıdır, yoksa servis açılmaz. |
| `INTERNAL_API_KEY` | `<yerel-varsayılan>` | Kapıdan gelen isteklerin taşıması gereken iç servis anahtarı. |
| `OUTBOX_POLL_MS` | `500` | `OutboxRelay`'in bekleyen olaylara bakma aralığı (milisaniye). |
| `ELEMENT_ENV` | (boş) | `prod` ise üretim benzeri sayılır ve zayıf `INTERNAL_API_KEY` ile açılış engellenir. |
| `SPRING_PROFILES_ACTIVE` | (boş) | `production` ya da `prod` profili de üretim benzeri sayılır. |

## Testler

Katmanlar, sayıları ve hangi testin hangi kuralı koruduğu yukarıda, Tasarım ilkeleri bölümündedir. Dosyalar `wallet-service/src/test/java/com/elementmarket/wallet` altındadır.

- `domain/`: `WalletTest` siparişin her durumu için ödeme, iade ve teslim kararını, tavanın dahil olmasını ve satışın eldekiyle sınırlı olmasını sınar. `HoldingTest` ortalama maliyetin bir kez yuvarlandığını ve saf element yazımlarını, `UnitPriceTest` fiyatın hiç, ödemenin bir kez ve aşağı yuvarlandığını, `LedgerEntryTest` anlamsız defter satırının kurulamadığını, `SymbolTest` ile `MoneyTest` değerlerin sınırlarını gösterir.
- `application/WalletServiceTest.java`, `application/DeskServiceTest.java`: kullanım durumlarının tamamı bellek içi depoyla (`InMemoryWallets`, `QueuedEvents`). Sahte piyasa bir işlem açıkken çağrılırsa test düşer. Yinelenen satışın ilk fiyatla ve katalog kapalıyken bile yanıtlandığı, anahtarın tek satışa ait olduğu burada durur.
- `application/LedgerPageTest.java`: imlecin mikrosaniyeyi koruyarak metne gidip geldiği ve servisin yazmadığı metni reddettiği.
- `application/WalletServiceIntegrationTest.java`: gerçek PostgreSQL'e karşı işlem garantileri. Aynı cüzdana eşzamanlı 20 ödemeden tam 10'u geçer; outbox yazımı başarısız olursa bakiye, defter ve mesaj kaydı birlikte geri alınır; hesap silme yalnız o kullanıcının satırlarını götürür; yoldaki siparişler silinen hesap hakkında hiçbir tabloya satır yazmaz; defter sayfaları aynı mikrosaniyede yazılmış satırları atlamaz ya da yinelemez.
- `application/WalletConcurrencyTest.java`: gerçek yarışlar. Aynı siparişe iki istek, aynı teslimatın iki kopyada işlenmesi, ödeme ile iadenin, teslim ile iadenin, ödeme ile hesap silmenin çakışması, iade cüzdanın yokluğuna göre karar verirken cüzdanın açılmak istenmesi, aynı satış anahtarının aynı anda çok kez gelmesi; varsayılan yalıtımı REPEATABLE READ olan bir veritabanı; ve rastgele bir yükten sonra her bakiyenin defterinin toplamına eşit olması.
- `infrastructure/WalletSchemaTest.java`: tabloların neyi reddettiği, betik yeniden çalışırken kuralların bir an bile kalkmadığı, eski bir veritabanının açılabildiği, eski teslimatların `asset_credits`'e aktarıldığı, betiğin hâlâ çalışan önceki sürümü beklediği ve takılı bir işlemde 5 sn sonra vazgeçtiği.
- `infrastructure/OutboxRelayIntegrationTest.java`: iki kopyanın satırları paylaştığı, onay ile işaret arasında ölen relay'in aynı kimlikle yeniden yolladığı, reddedilen satırın arkasındakileri beklettiği.
- `infrastructure/HttpMarketTest.java`: kataloğun ve bileşik servisinin her tür yanıtı (fiyat yok, metin gelen sayı, 404, başka elementin bileşiği) ve "yok" ile "sorulamadı"nın karışmadığı (500, 503, 429, kopan bağlantı, bozuk JSON).
- `messaging/WalletMessageTranslatorTest.java`, `messaging/WalletListenerTest.java`, `MassTransitMessageTest.java`: hangi mesajın hangi komuta dönüştüğü, hangisinin okunamaz sayıldığı ve komutun doğru kullanım durumuna gittiği.
- `messaging/WalletMessagingIntegrationTest.java`: bütün servis gerçek RabbitMQ ve PostgreSQL ile. Okunamayan ve kalıcı olarak reddedilen mesaj hemen park edilir, sonrakini bekletmez; sipariş yoldayken silinen hesabın teslimatı hiçbir yerde iz bırakmaz; exchange'i henüz olmayan yanıt outbox'ta bekler.
- `web/WalletControllerTest.java`, `web/DeskControllerTest.java`: durum kodları, `application/problem+json` gövdeleri, `error` ve `reason` alanları, giriş sınırları, veritabanı kesintisinde ve fiyat sorulamadığında `503` ile `Retry-After`. Yalnız web katmanı açılır.
- `config/`: `SilentNeighbourSettingsTest` susan veritabanı ve susan broker için konan sınırların gerçekten bağlandığını, `ListenerRetryConfigTest` yeniden deneme ayarının gerçekten bağlandığını (Spring Boot 4 eski `max-attempts` anahtarını hata vermeden yok sayar), `RabbitConfigTest` veritabanı kesintisinde mesajın kuyruğa döndüğünü, `WalletSettingsTest` tavanın hangi değerlerle açılışı durdurduğunu, `ProductionSecretsGuardTest` zayıf anahtarla açılınmadığını gösterir.
- `ArchitectureTest.java`, `MessagingCopiesInStepTest.java`: katman kuralı ve inventory-service'teki kopyalarla eşitlik. İkincisi, kardeş klasör yoksa (ör. Docker imajı derlenirken) atlanır.

Servisin gerçek imajı `deploy/tests/Element.Services.IntegrationTests/WalletServiceIntegrationTests.cs` ile, uçtan uca akış (kayıt, cüzdan, alış, saga, holdings, masadan satış) `deploy/scripts/test-smoke.ps1` ile sınanır; defter ucu ayrıca `deploy/scripts/test-e2e.mjs` içinde, çalışan sistemin tamamına karşı denenir.

Çalıştırma (Maven kuruluysa, `wallet-service` klasöründe):

```powershell
mvn -q -B test
```

Maven kurulu değilse Docker ile (PowerShell, `wallet-service` klasöründe):

```powershell
docker run --rm -v "${PWD}:/build" -v element-m2:/root/.m2 -v /var/run/docker.sock:/var/run/docker.sock `
  -e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal -e TESTCONTAINERS_RYUK_DISABLED=true `
  -w /build maven:3.9-eclipse-temurin-21 mvn -q -B test
```

Docker soketi bağlanmazsa entegrasyon testleri hata vermeden atlanır; sonuçta `Skipped` sayısına bakın. Spring Boot 4.1.2, Docker Engine 29 ile uyumlu Testcontainers 2'yi kendisi getirir; `pom.xml`'de ayrı bir sürüm sabitlemesi yoktur.
