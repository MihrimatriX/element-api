# Bildirim servisi (notification-service)

> Sipariş durumu her değiştiğinde siparişin sahibi olan müşterinin kayıtlı HTTPS adreslerine imzalı bir `order.updated` webhook'u, fiyatlar her değiştiğinde de abone olan herkese imzalı bir `price.updated` webhook'u gönderir.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10, ASP.NET Core, MassTransit + RabbitMQ, HttpClient |
| Port | `127.0.0.1:5006` (Docker Compose, yalnız bu makineden; konteyner içi `8080`; gateway yalnız `/api/v1/status/messages` yolunu yönlendirir) · yerel `dotnet run`: `5062` |
| Klasör | `notification-service/` |
| Veri | yok (webhook kayıtları identity-service'te tutulur) |
| Mesajlaşma | yayınlar: yok (yalnızca HTTPS webhook `order.updated`, `price.updated`) · dinler: UpdateOrderStatusEvent, ElementPricesChangedEvent |

## Ne işe yarar?

order-service saga'sı bir siparişin durumunu her değiştirdiğinde (Submitted, Shipping, Completed, Failed …) `UpdateOrderStatusEvent` yayınlar. Bu servis olayı `notification-order-updates` kuyruğundan alır ve müşteriye haber verir. Kendi veritabanı yoktur; kime haber verileceğini her seferinde identity-service'e sorar.

Olayda müşteri kimliği yoksa hiçbir şey gönderilmez, çünkü sipariş bilgisi yalnız sahibine gidebilir. Müşteri varsa identity-service'in iç ucu `GET /api/v1/internal/webhooks?event=order.updated&customerId=…` `INTERNAL_API_KEY` başlığıyla çağrılır.

Bu çağrı başarısız olursa (bağlantı hatası, anahtar yanlışsa 401 ya da 403, 5xx) henüz hiçbir şey gönderilmemiştir ve hata fırlatılır. MassTransit olayı 5, 15, 30 ve 60 saniye arayla (toplam ~110 sn) yeniden dener. Yine olmazsa olayı `notification-order-updates_error` kuyruğuna bırakır, yani olay sessizce kaybolmaz.

Dönen hook'lardan en çok 10 tanesine (`CustomerFanout.MaxHooksPerEvent`) paralel gönderilir; fazlası için uyarı loglanır. JSON gövde (`OrderId`, `Status`, `ErrorMessage`, `TrackingNumber`, `Timestamp`) hook'un gizli anahtarıyla HMAC-SHA256 ile imzalanır ve `X-Element-Signature` + `X-Element-Event` başlıklarıyla POST edilir. `Timestamp` (unix saniye) imzalı gövdenin içindedir, böylece alıcı eski ya da tekrar oynatılan teslimleri reddedebilir. Her POST ayrıca `X-Element-Delivery` başlığında RabbitMQ mesajının kimliğini taşır.

Yalnız 2xx cevap başarılı sayılır. Başarısız gönderim 10 saniye sonra bir kez daha denenir; o da başarısızsa bu hook için olay bırakılır ve uyarı loglanır. Gönderim paralel olduğu için bir olay en kötü durumda tek hook'un süresi kadar (4 + 10 + 4 sn) sürer. Aynı anda 64 olay işlenir (`UpdateOrderStatusConsumer.ConcurrentEvents`).

Cevap vermeyen tek bir adres bu 64 yerin hepsini tutmasın diye bir sınır vardır. Art arda 3 gönderimi başarısız olan hook'u bir müşterinin aynı anda en çok 8 olayı bekler (`CustomerFanout.MaxEventsForAFailingHook`). Bu 8 olay her zamanki iki denemesini alır; bir iki siparişin olayları, müşterinin sunucusu yeniden başlarken bu yüzden kaybolmaz. Aynı anda işlenen dokuzuncu ve sonraki olaylar o hook'u beklemeden bırakır (uyarı loglanır), müşterinin çalışan öbür hook'larına yine gider. Başarılı ilk gönderim sınırı hemen kaldırır. Bekleyen olaylar 10 saniye sonra yeniden denediği için, düzelen bir adres en geç yaklaşık 15 saniye içinde yeniden her olayı alır; yoğun bir anda bu arada gelen olaylar ise kaybolabilir.

Ölçüm (gerçek RabbitMQ ve TLS'li bir alıcıyla): ölü adresli bir müşterinin 300 olayının arkasında sıraya giren başka bir müşterinin olayı bu sınırdan önce 72 saniye, şimdi 3,9 saniye bekler. 3,9 saniye ilk denemelerin zaman aşımıdır; adresin ölü olduğu bilindikten sonra bekleme kalmaz.

Teslimin neyi garanti edip neyi etmediği [Tasarım ilkeleri](notification.md#tasarım-ilkeleri) bölümündedir.

### Fiyat webhook'u (`price.updated`)

catalog-service fiyatlar her değiştiğinde tek bir `ElementPricesChangedEvent` yayınlar: simülatörün 15 saniyelik turunda bütün elementler, bir satıştan sonra tek element. Bu servis olayları `notification-price-updates` kuyruğundan toplu alır: ilk olaydan sonra 1 saniye bekler, en çok 100 olayı birleştirir ve aynı anda tek toplu iş yürütür. Birleştirmede her element için en yeni olaydaki fiyat kalır. Böylece bir tur ile hemen ardından gelen satış tek gönderim olur. Yavaş bir gönderim turu ya da yeniden başlatma yüzünden biriken olaylar da eski fiyatların sırayla gönderilmesine değil, son fiyatları taşıyan tek gönderime dönüşür.

En yeni olayı 30 saniyeden eski olan toplu iş hiç gönderilmez (`StaleAfter`); güncel fiyat zaten en geç bir tur sonra gelir. Kuyruğun kendisi de eski fiyat biriktirmez: kimsenin almadığı olayı broker 60 saniye sonra siler (`x-message-ttl`, `QueuedEventLifetime`). Servis kapalıyken catalog yayınlamaya devam eder; bu sınır olmasaydı kuyruk kesintinin her turu kadar büyürdü. Kuyruk argümanı sonradan değiştirilecekse önce kuyruk silinmelidir, çünkü broker başka argümanla yeniden tanımlamayı reddeder.

Gövde `order.updated` ile aynı biçimdedir (alan adları büyük harfle başlar): `ChangedAt` (en yeni fiyatın anı, UTC), `Prices` (simgeye göre sıralı `Symbol` ve gram fiyatı `Price`) ve `Timestamp` (unix saniye). `X-Element-Delivery` başlığı toplu işteki en yeni olayın mesaj kimliğidir.

Bu olay tek müşteriye değil herkese gider, bu yüzden abonelikler sayfa sayfa okunur: `GET /api/v1/internal/webhooks?event=price.updated&limit=100`, sonraki sayfa için `&after=<son satırın id'si>`. 100'den kısa gelen sayfa sonuncudur. Aynı anda en çok 20 POST sürer (`BroadcastFanout.Parallelism`). Bir gönderim yeri boşalınca sıradaki abone alınır, sayfa bitince sonraki sayfa okunur; yani cevap vermeyen bir adres 20 yerden birini tutar, kendi sayfasındakileri ve sonraki sayfaları bekletmez.

`order.updated`'den farkı şudur: hiçbir şey yeniden denenmez.

- Her hook tek deneme alır. Kaçan gönderimi en geç 15 saniye sonraki tur telafi eder; eski fiyatı geç göndermek kimsenin işine yaramaz.
- Abonelik sayfası okunamazsa tur orada biter ve uyarı loglanır; tüketici hata fırlatmaz. Fırlatsaydı MassTransit iki dakika boyunca yeniden dener, sonra kimsenin istemediği fiyatları `_error` kuyruğuna bırakırdı.
- Art arda 3 gönderimi başarısız olan hook 10 dakika atlanır (`HookCoolOff`). Süre dolunca tek deneme alır; o da başarısızsa yine 10 dakika bekler, başarılıysa sayaç sıfırlanır. Bu olmasaydı ölü adresler (kapanmış bir tünel, silinmiş bir sunucu) her 15 saniyede 4 saniyelik zaman aşımıyla 20 yerden birini tutardı. Sayaç yalnız bellekte durur; servis yeniden başlayınca sıfırlanır.
- 2 saniyeden geç gelen cevap (`BroadcastFanout.SlowAnswer`) 2xx olsa bile başarısızlık gibi sayılır, yani her seferinde yavaş olan hook da 3 turdan sonra 10 dakika atlanır. Gönderim o turda ulaşmıştır; logda `failed` değil `slow` görünür. Sebep: bir tur bitmeden sonraki başlamaz, bu yüzden yavaş adresler herkesin fiyatını geciktirir. Ölçümde 3,5 saniyede 200 dönen 100 hook, hızlı bir hook'un fiyatını 1,0 saniyeden 18,5 saniyeye çıkarıyordu; şimdi ilk 3 tur yine öyledir, dördüncüden itibaren 1,0 saniyedir. Alıcı önce 2xx dönüp işini sonra yapmalıdır.

Kararın gerekçesi ve elenen seçenekler: [ADR 0005](../adr/0005-price-events-stream-and-webhooks.md).

Eski bir identity-service sürümü `after` ve `limit` parametrelerini yok sayıp kimliksiz en çok 10 satır döner; bu durumda o tek sayfa gönderilir ve tur biter. Sayfalar ilerlemiyorsa (kimlik yok ya da aynı sayfa tekrar geldi) tur uyarı loglayıp durur; tekrar gelen sayfa ikinci kez gönderilmez.

### Güvenlik: webhook nereye gidebilir?

Adresi müşteri seçer, servis ise platformun iç ağında çalışır. Kural olmasaydı bir webhook veritabanına, öbür servislere ya da bulut sağlayıcının kimlik bilgisi veren adresine (169.254.169.254) gidebilirdi (SSRF). Yalnız `https://` adreslerine ve içinde `kullanıcı:parola@` olmayan URL'lere gönderilir. Özel adres kontrolü bağlantı anında, gerçekten bağlanılacak IP'ler üzerinde yapılır (`PublicOnlyConnector`): isim bir kez çözülür, denetlenir ve tam o adreslere bağlanılır. Bu yüzden DNS rebinding için arada boşluk kalmaz. Host'un çözüldüğü adreslerden biri bile genel değilse bağlantı reddedilir.

- IPv4'te 0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12, 192.0.0/24, 192.168/16, 198.18/15, belge aralıkları (192.0.2/24, 198.51.100/24, 203.0.113/24), 6to4 geçidi (192.88.99/24) ve 224 ile üstü (çok noktaya yayın, ayrılmış, yayın) engellenir.
- IPv6'da yalnız genel unicast `2000::/3` serbesttir. Loopback, `::`, ULA (AWS IMDS `fd00:ec2::254` dahil), link-local, çok noktaya yayın, IPv4-uyumlu `::a.b.c.d` ve NAT64 `64:ff9b::/96` bunun dışında kalır. İçinden de Teredo ve IETF aralığı `2001::/23`, 6to4 `2002::/16` (içinde IPv4 adresi taşır: `2002:7f00:1::` 127.0.0.1'dir) ve belge aralıkları `2001:db8::/32` ile `3fff::/20` çıkarılır.
- IPv4-mapped IPv6 adresleri önce IPv4'e çevrilir. Bu adım kaldırılamaz: .NET 10'da `IPNetwork.Contains` böyle bir adreste yanlış cevap verir ve `::ffff:10.0.0.1` adresini `2000::/3` içinde sayar.

Yönlendirme izlenmez, proxy kullanılmaz, cevap gövdesi okunmaz (yalnız başlıklar beklenir). Aynı iki yasak identity-service'e giden istemcide de vardır: isteği `INTERNAL_API_KEY`'i, cevabı imza sırlarını taşır, bu yüzden ikisi de başka bir adrese uğramamalıdır. Hata loglarına URL'nin yalnız host kısmı yazılır, çünkü yol ve sorgu kısmı çoğu zaman bir sır içerir.

### Park edilen mesajlar

Bir servis bir mesajı bütün denemelerden sonra işleyemezse mesaj kaybolmaz, bir park kuyruğuna bırakılır: wallet, inventory ve order `<kuyruk>_failed`, MassTransit kullanan .NET servisleri `<kuyruk>_error` kuyruğunu kullanır (`<kuyruk>_skipped`: hiçbir tüketicinin almadığı mesaj). Bu kuyrukları başka hiçbir şey izlemediği için park edilmiş bir iade ya da stok mesajı, kullanıcı şikâyet edene kadar fark edilmezdi.

Bu servis kuyrukların derinliğini RabbitMQ yönetim API'sinden (`GET /api/queues?columns=name,messages`) tek çağrıyla okur ve iki uçta gösterir. Broker'a zaten bağlandığı kullanıcıyı kullanır; adres `RabbitMQ:ManagementUrl`, verilmezse `http://<RabbitMQ:Host>:15672`. Cevap 15 saniye saklanır, yani uç ne kadar sık çağrılırsa çağrılsın broker'a en çok 15 saniyede bir sorulur.

- `GET /health/parked`: kuyrukları tek tek adıyla ve mesaj sayısıyla listeler. Yalnız iç ağdan erişilir.
- `GET /api/v1/status/messages`: yalnız toplamı söyler; gateway bu yolu dışarıya açar.

İkisi de mesaj bekliyorsa ya da broker'a sorulamıyorsa `503` döner. Böylece UptimeRobot gibi ücretsiz bir izleme servisi bu adresi yoklayıp park edilen ilk mesajda e-posta atabilir. Bu uçlar `/health` sonucunu etkilemez: park edilmiş bir mesaj yüzünden konteyner sağlıksız sayılıp yeniden başlatılmaz.

Park edilen bir mesajın ne yapılacağı (sebebi giderilince Rabbit arayüzünden asıl kuyruğa taşımak ya da silmek) servislerin README'lerinde anlatılır.

Bu servis e-posta, SMS ya da anlık bildirim göndermez. Sipariş oluşturmaz ya da değiştirmez, canlı fiyat yayını yapmaz. Dışarıya iş amaçlı HTTP API sunmaz; yalnız `/info`, `/health` ve park edilen mesaj uçları vardır. Tarayıcıdan çağrılmadığı için CORS tanımlamaz.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/info` | Herkese açık | Servis adı, sürümü ve ortamı döner. |
| GET | `/health/live` | Herkese açık | Süreç ayakta mı (bağımlılık kontrolü yok). |
| GET | `/health/ready` | Herkese açık | MassTransit'in `masstransit-bus` kontrolü: alıcı uç RabbitMQ'ya bağlanana kadar 503, yeniden bağlanınca tekrar sağlıklı. Her yoklamada ayrıca AMQP bağlantısı açılmaz. |
| GET | `/health` | Herkese açık | `/health/ready` ile aynı. |
| GET | `/health/parked` | İç ağ | Park kuyruklarını (`*_failed`, `*_error`, `*_skipped`) adı ve mesaj sayısıyla listeler: `{status, parkedMessages, checkedAt, queues: [{name, messages}]}`. `status` `ok` ise `200`, `parked` ya da `unknown` (broker'a sorulamadı) ise `503`. |
| GET | `/api/v1/status/messages` | Herkese açık (gateway üzerinden) | Aynı kontrolün özeti: `{status, parkedMessages, checkedAt}`, aynı durum kodlarıyla. Kuyruk adlarını vermez. |


## Mesajlar

| Yön | Olay | Ne zaman | Ne yapar |
|---|---|---|---|
| Dinler | `UpdateOrderStatusEvent` | Order saga sipariş durumunu her değiştirdiğinde (`notification-order-updates`, aynı anda en çok 64 olay) | Müşterinin `order.updated` webhook'larını identity'den alır ve en çok 10 tanesine paralel, imzalı POST gönderir; liste alınamazsa yeniden denenir, sonunda `notification-order-updates_error` kuyruğuna düşer. |
| Yayınlar | `order.updated` (HTTPS webhook, RabbitMQ değil) | Yukarıdaki olay müşteri kimliğiyle geldiğinde | Müşterinin sunucusuna sipariş numarası, durum, hata mesajı, takip numarası ve imzalı `Timestamp` iletir; `X-Element-Delivery` başlığı tekrarları elemek için mesaj kimliğini taşır. |
| Dinler | `ElementPricesChangedEvent` | catalog-service fiyatları her değiştirdiğinde (`notification-price-updates`, toplu: en çok 100 olay, 1 sn bekleme, tek toplu iş) | Olayları element başına son fiyata indirger, 30 saniyeden eskiyse atar; değilse `price.updated` abonelerini sayfa sayfa okuyup her birine tek, imzalı POST gönderir. Hata fırlatmaz, yeniden denemez. |
| Yayınlar | `price.updated` (HTTPS webhook, RabbitMQ değil) | Yukarıdaki toplu iş güncel fiyat taşıdığında | Abone olan her adrese `ChangedAt`, `Prices` (`Symbol`, `Price`) ve imzalı `Timestamp` iletir; `X-Element-Delivery` en yeni olayın mesaj kimliğidir. |

## Kod haritası

### `notification-service/Element.Services.Notification.API/Program.cs`
Servisi ayağa kaldıran başlangıç kodu: loglama, webhook gönderimi, iki RabbitMQ tüketicisi ve sağlık uçları burada bağlanır.

| Fonksiyon | Ne yapar |
|---|---|
| Üst düzey başlangıç kodu | Serilog'u açar, `AddWebhookDelivery` ve `AddParkedMessageMonitor` ile iki işin parçalarını kaydeder, sağlık kontrollerini açar (RabbitMQ kontrolünü MassTransit kaydeder). Kapanmayı sınırlar: süren bir gönderim (en çok 4 sn) bitebilsin diye 5 sn beklenir, sonra tüketicilerin iptal belirteci tetiklenir ve onaylanmamış mesajlar kuyruğa döner; toplam sınır 8 sn'dir (Docker'ın 10 sn SIGTERM→SIGKILL penceresi). Sipariş tüketicisini `notification-order-updates` kuyruğuna 64 ön getirmeyle, fiyat tüketicisini toplu seçenekleriyle (100 olay, 1 sn, tek toplu iş) `notification-price-updates` kuyruğuna bağlar (ön getirme 200, yoksa toplu iş broker'ın verdiği kadar küçük kalır; mesaj ömrü 60 sn). Yeniden deneme aralıkları 5/15/30/60 sn'dir. `/info` + `/health` uçlarını ve park edilen mesajların iki ucunu kurar. |

### `notification-service/Element.Services.Notification.API/Domain/PublicAddress.cs`
Bir webhook'un gidebileceği adreslerin kuralı (SSRF koruması); ağa çıkmaz, yalnız hesaplar.

| Fonksiyon | Ne yapar |
|---|---|
| `IsPublic(address)` | IPv4-mapped adresi IPv4'e çevirir, sonra adresin yasaklı aralıkların dışında (IPv6'da ayrıca `2000::/3` içinde) olup olmadığını söyler. |

### `notification-service/Element.Services.Notification.API/Domain/WebhookSubscription.cs`
Müşterinin kaydettiği tek bir adres: kimlik, URL ve imza sırrı.

| Fonksiyon | Ne yapar |
|---|---|
| `TryGetDestination(destination)` | URL mutlak, `https` ve kullanıcı bilgisi olmayan bir adresse onu verir. |
| `ToString()` | Yalnız kimliği yazar; URL ve sır loga düşmesin diye. |

### `notification-service/Element.Services.Notification.API/Domain/WebhookMessage.cs`
Bir olayın bütün abonelerine giden mesaj: olay adı, gövde ve teslim kimliği.

| Fonksiyon | Ne yapar |
|---|---|
| `WebhookMessage(eventName, payload, deliveryId)` | Gövdeyi bir kez JSON'a çevirir (imzalanan metin gönderilen metindir) ve teslim kimliğini sabitler; kimlik verilmezse yenisini üretir. |
| `SignatureFor(subscriber)` | Gövde baytlarının abonenin sırrıyla HMAC-SHA256 özetini küçük harfli hex olarak üretir. |

### `notification-service/Element.Services.Notification.API/Domain/HookCoolOff.cs`
Sürekli başarısız olan hook'ları hatırlayan bellek içi sayaç. Duraklatılmış bir hook'a ne yapılacağına iş akışı karar verir: yayın onu atlar, müşteri olayı yine dener ama aynı anda yalnız birkaçıyla. İki iş akışının sayacı ayrıdır, çünkü fiyatları reddeden bir hook siparişleri alıyor olabilir.

| Fonksiyon | Ne yapar |
|---|---|
| `FailuresBeforePause` / `Pause` | Art arda kaç başarısızlıktan sonra duraklatılacağı (3) ve duraklamanın son başarısızlıktan sonra ne kadar süreceği (10 dk). |
| `IsPaused(hookId)` | Hook şu an duraklatılmış mı; kimliği olmayan hook hiç duraklatılmaz. |
| `Succeeded(hookId)` | Gönderim başarılı: hook'un başarısızlık kaydını siler. |
| `Failed(hookId)` | Gönderim başarısız: sayacı artırır, sınıra ulaşınca (ve sonraki her başarısızlıkta) duraklamayı başlatır. |

### `notification-service/Element.Services.Notification.API/Contracts/OrderUpdatedPayload.cs`
`order.updated` webhook'unun imzalanan gövdesi; alan adları müşterinin okuduğu sözleşmedir.

| Fonksiyon | Ne yapar |
|---|---|
| `From(update, now)` | RabbitMQ olayını gövdeye çevirir ve anı unix saniye olarak yazar. |

### `notification-service/Element.Services.Notification.API/Contracts/PriceUpdatedPayload.cs`
`price.updated` webhook'unun imzalanan gövdesi ve olayları bu gövdeye indirgeyen kural.

| Fonksiyon | Ne yapar |
|---|---|
| `EventName` / `StaleAfter` | Olay adı (`price.updated`) ve bu kadar eski fiyatların artık duyurulmadığı süre (30 sn). |
| `From(events, now)` | Olayları eskiden yeniye işleyip element başına son fiyatı tutar (simge büyük/küçük harfe bakmaz); hiç fiyat yoksa ya da en yeni olay 30 saniyeden eskiyse `null` döner. |
| `PriceUpdatedItem(Symbol, Price)` | Gövdedeki tek satır: simge ve gram fiyatı. |

### `notification-service/Element.Services.Notification.API/Application/CustomerFanout.cs`
Tek müşteriye ait olayı o müşterinin adreslerine ulaştıran iş akışı.

| Fonksiyon | Ne yapar |
|---|---|
| `MaxHooksPerEvent` / `RetryDelay` | Bir olayın gönderileceği en fazla hook (10) ve ikinci denemeden önceki bekleme (10 sn). |
| `MaxEventsForAFailingHook` | Bir müşterinin, sürekli başarısız bir hook'u aynı anda bekleyebilecek olay sayısı (8). |
| `PublishAsync(message, customerId, ct)` | Müşterinin hook'larını okur, olaya bir yer numarası verir (müşterinin o an işlenen kaçıncı olayı) ve hepsine aynı anda gönderir. Liste okunamazsa ya da iptal gelirse hata fırlatır; ikisinde de olay broker'da kalır. |
| `DeliverAsync(hook, message, mayWait, ct)` | Gönderir; başarısızsa bekleyip aynı teslim kimliğiyle bir kez daha dener. Hook duraklatılmışsa ve olayın yeri yoksa (`mayWait` false) denemez ya da beklemez. Ulaşmayan olayı hook ve teslim kimliğiyle loglar. |

### `notification-service/Element.Services.Notification.API/Application/BroadcastFanout.cs`
Herkese giden olayı bütün abonelere tek denemeyle ulaştıran iş akışı.

| Fonksiyon | Ne yapar |
|---|---|
| `PageSize` / `Parallelism` | Bir seferde istenen abonelik sayısı (100) ve aynı anda süren POST sayısı (20). |
| `SlowAnswer` | Bundan geç gelen cevap (2 sn) hook'un hanesine başarısızlık gibi yazılır. |
| `PublishAsync(message, ct)` | Aboneleri sayfa sayfa akıtır, boşalan her yere sıradakini alır; atlananları sayar, sonucu `HookCoolOff`'a bildirir. Sayfa okunamazsa ya da sayfalar ilerlemiyorsa uyarı loglayıp `Complete: false` ile döner; yalnız iptal hata fırlatır. |
| `BroadcastResult(Hooks, Failed, Paused, Complete, Slow)` | Turun özeti: görülen abonelik, başarısız gönderim, atlanan hook, son sayfaya ulaşılıp ulaşılmadığı ve ulaşan ama geç cevaplanan gönderim. |

### `notification-service/Element.Services.Notification.API/Application/ISubscriptionDirectory.cs`
Port: bir olayı kim duymak istiyor?

| Fonksiyon | Ne yapar |
|---|---|
| `OfCustomerAsync(eventName, customerId, ct)` | Bir müşterinin hook'ları. |
| `PageAsync(eventName, after, limit, ct)` | Herkesin hook'larından kimliğe göre sıralı bir sayfa. |

### `notification-service/Element.Services.Notification.API/Application/IWebhookSender.cs`
Port: bir mesajı bir adrese göndermenin tek denemesi.

| Fonksiyon | Ne yapar |
|---|---|
| `SendAsync(hook, message, ct)` | Alıcının her hatasını sonuç olarak döner; yalnız iptal hata fırlatır, böylece kapanmanın kestiği deneme bitmiş sayılmaz. |
| `DeliveryOutcome` | `Delivered` (2xx), `Failed` (başka cevap, zaman aşımı, bağlantı yok, adres genel değil) ya da `NotAllowed` (URL'ye hiç gönderilmez). |

### `notification-service/Element.Services.Notification.API/Infrastructure/IdentitySubscriptionDirectory.cs`
`ISubscriptionDirectory`'nin identity-service uyarlaması; identity'nin satırlarını bu servisin diline çevirir.

| Fonksiyon | Ne yapar |
|---|---|
| `OfCustomerAsync(eventName, customerId, ct)` / `PageAsync(eventName, after, limit, ct)` | İç ucu `INTERNAL_API_KEY` ile çağırır; başarısız yanıtta `HttpRequestException` fırlatır. |

### `notification-service/Element.Services.Notification.API/Infrastructure/HttpWebhookSender.cs`
`IWebhookSender`'ın HTTPS uyarlaması.

| Fonksiyon | Ne yapar |
|---|---|
| `SendAsync(hook, message, ct)` | Gövdeyi `X-Element-Signature`, `X-Element-Event` ve `X-Element-Delivery` başlıklarıyla POST eder, yalnız yanıt başlıklarını bekler; hatada yalnız host'u loglar. |

### `notification-service/Element.Services.Notification.API/Infrastructure/PublicOnlyConnector.cs`
Müşteri adreslerine açılan bağlantılar; yalnız genel adreslere bağlanır.

| Fonksiyon | Ne yapar |
|---|---|
| `PublicOnlyConnector(resolve, dial)` | İsim çözme ve bağlanma adımlarını alır; `Network` gerçek DNS ve soketlerle kurulmuş halidir. |
| `ConnectAsync(destination, ct)` | İsmi bir kez çözer, adreslerden biri bile genel değilse reddeder, sonra denetlediği adresleri sırayla dener. |

### `notification-service/Element.Services.Notification.API/Infrastructure/WebhookDelivery.cs`
Webhook gönderiminin parçalarını birleştirir.

| Fonksiyon | Ne yapar |
|---|---|
| `AddWebhookDelivery(services, configuration)` | İş akışlarını, portların uyarlamalarını ve 4 sn zaman aşımlı iki HttpClient'ı (`webhooks`, `webhooks-internal`) kaydeder. İkisi de proxy kullanmaz ve yönlendirme izlemez. |
| `CustomerHandler(connector)` | Müşteri adresleriyle konuşan işleyici: yönlendirme izlemez, proxy kullanmaz, bağlantıları `connector` açar. |

### `notification-service/Element.Services.Notification.API/Consumers/UpdateOrderStatusConsumer.cs`
Sipariş durum olayını webhook gönderimine çeviren RabbitMQ tüketicisi.

| Fonksiyon | Ne yapar |
|---|---|
| `QueueName` / `ConcurrentEvents` | Kuyruk adı (`notification-order-updates`) ve aynı anda işlenen olay sayısı (64). |
| `Consume(context)` | Olayı loglar; müşteri kimliği yoksa durur, varsa gövdeyi kurar ve mesaj kimliğini teslim kimliği yaparak `CustomerFanout`'a verir. |

### `notification-service/Element.Services.Notification.API/Consumers/PriceUpdatesConsumer.cs`
Fiyat olaylarını toplu alıp herkese giden `price.updated` webhook'una çeviren RabbitMQ tüketicisi.

| Fonksiyon | Ne yapar |
|---|---|
| `QueueName` / `BatchMessageLimit` / `BatchTimeLimit` / `QueuedEventLifetime` | Kuyruk adı (`notification-price-updates`), bir gönderimde birleştirilen en çok olay sayısı (100), ilk olaydan sonra beklenen süre (1 sn) ve broker'ın alınmamış bir olayı tuttuğu süre (60 sn). |
| `Consume(context)` | Toplu işi `PriceUpdatedPayload.From` ile tek gövdeye indirger; gövde yoksa (fiyatlar eski) kaç olayın atıldığını loglar. Varsa en yeni olayın mesaj kimliğiyle `BroadcastFanout`'a verir, başarısız, yavaş ya da yarım kalan turu loglar. İptal dışındaki hiçbir hatayı dışarı vermez. |

### `notification-service/Element.Services.Notification.API/Monitoring/ParkedMessageMonitor.cs`
Park kuyruklarındaki mesajları RabbitMQ yönetim API'sinden sayan ve cevabı kısa süre saklayan izleyici.

| Fonksiyon | Ne yapar |
|---|---|
| `ParkedMessageReport(BrokerReachable, Queues, CheckedAt)` | Son kontrolün sonucu; `Total` bekleyen mesajların toplamı, `NothingParked` yalnız broker "boş" dediyse true, `Status` `ok`, `parked` ya da `unknown`. |
| `ClientName` / `CacheLifetime` / `RequestTimeout` | Adlandırılmış istemcinin adı (`rabbitmq-management`), cevabın saklandığı süre (15 sn) ve broker'a sorunun zaman aşımı (3 sn). |
| `ConfigureClient(client, configuration)` | İstemciyi `RabbitMQ:ManagementUrl` adresine (yoksa `http://<RabbitMQ:Host>:15672`) servisin broker kullanıcısıyla Basic kimlik doğrulamasıyla yöneltir. |
| `ReadAsync(ct)` | Saklanan cevap tazeyse onu döner; değilse broker'a bir kez sorar (aynı anda gelen istekler tek soruyu bekler). Mesaj bekliyorsa kuyrukları uyarı olarak loglar; broker'a ulaşılamazsa `unknown` döner, hata fırlatmaz. |
| `IsParkingQueue(name)` | Ad `_failed`, `_error` ya da `_skipped` ile bitiyor mu. |
| `SelectParkingQueues(queues)` | Broker'ın listesinden park kuyruklarını ada göre sıralı seçer. |

### `notification-service/Element.Services.Notification.API/Monitoring/ParkedMessageEndpoints.cs`
Park edilen mesajların iki HTTP ucu.

| Fonksiyon | Ne yapar |
|---|---|
| `AddParkedMessageMonitor(services, configuration)` | İzleyiciyi ve yönetim API'si istemcisini kaydeder. |
| `MapParkedMessageEndpoints(routes)` | `/health/parked` (kuyruk adlarıyla) ve `/api/v1/status/messages` (yalnız toplam) uçlarını kurar; park edilmiş mesaj yoksa 200, varsa ya da bilinmiyorsa 503. |

### `notification-service/Element.Services.Notification.API/appsettings.json`
Log seviyeleri, `AllowedHosts`, yerel geliştirme için `IdentityServiceInternalUrl` ve geliştirme `INTERNAL_API_KEY` değeri; `appsettings.Development.json` yalnızca log ayarlarını tekrarlar.

### `notification-service/Element.Services.Notification.API/Properties/launchSettings.json`
Yerel çalıştırma profilleri: `http://localhost:5062` ve `https://localhost:7163`, ortam `Development`.

### `notification-service/Element.Services.Notification.API/Dockerfile`
Önce yalnız proje dosyalarıyla `restore`, sonra kaynakla tek adımda `publish` yapar; `aspnet:10.0` imajında root olmayan `$APP_UID` kullanıcısıyla 8080 portundan çalıştırır; sağlık kontrolü için `curl` kurar.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `IdentityServiceInternalUrl` | `http://localhost:5001` (Compose'ta `http://identity-service:8080`) | Webhook listesinin alındığı identity-service adresi. |
| `INTERNAL_API_KEY` | kodda boş, `appsettings.json`'da `<yerel-varsayılan>` | identity iç ucuna gönderilen servisler arası anahtar; `Production` ortamında 32 karakterden kısa veya geliştirme değeri ise servis açılmaz. |
| `RabbitMQ:Host` (`RabbitMQ__Host`) | `localhost` | RabbitMQ sunucusu. |
| `RabbitMQ:Port` | `5672` | RabbitMQ portu. |
| `RabbitMQ:Username` | `guest` | RabbitMQ kullanıcı adı; yönetim API'sine de bununla sorulur. |
| `RabbitMQ:Password` | `<yerel-varsayılan>`| RabbitMQ parolası. |
| `RabbitMQ:ManagementUrl` (`RabbitMQ__ManagementUrl`) | `http://<RabbitMQ:Host>:15672` | Park edilen mesajların sayıldığı yönetim API'si. |
| `ASPNETCORE_ENVIRONMENT` | `Production` (Compose'ta `${ASPNETCORE_ENVIRONMENT:-Development}`) | `Production` ise ortak koruma geliştirme anahtarlarını reddeder. |

## Tasarım ilkeleri

Bu servisin veritabanı yoktur ve bu bilinçli bir karardır. Bu yüzden aşağıda bir aggregate ya da veritabanı işlemi aranmamalıdır: saklanacak bir durum olmadığı için korunacak bir satır da yoktur. Servisin değeri başka iki şeydedir: bir webhook'un nereye gidebileceği kuralı ve bir olayın ne zaman "bitti" sayılacağı. İkisi de saf kod olarak yazılmış ve testle sabitlenmiştir.

**1. Sınırlı bağlam.** Bu servis platformda olan bir şeyi müşterinin sunucusuna haber verir. Aboneliklerin sahibi identity-service'tir; sipariş order-service'in, fiyat catalog-service'indir. Burada hiçbirinin kopyası tutulmaz: abonelik her olayda yeniden sorulur, bu yüzden silinen bir hook'a sonraki olay gitmez.

| Terim | Anlamı | Koddaki tip |
|---|---|---|
| Abonelik (hook) | Müşterinin kaydettiği adres ve imza sırrı | `WebhookSubscription` |
| Webhook mesajı | Bir olayın bütün abonelere giden gövdesi ve kimliği | `WebhookMessage` |
| Deneme | Bir mesajın bir adrese bir kez gönderilmesi ve sonucu | `IWebhookSender.SendAsync`, `DeliveryOutcome` |
| Müşteri olayı | Yalnız sahibine giden, iki denemeli olay | `CustomerFanout` |
| Yayın (broadcast) | Herkese giden, tek denemeli olay | `BroadcastFanout` |
| Dinlendirme | Sürekli başarısız hook'un duraklatılması: yayın onu atlar, müşteri olaylarının yalnız birkaçı bekler | `HookCoolOff` |
| Yer | Bir müşterinin aynı anda işlenen olaylarından ilk 8'inin hakkı: başarısız hook'u beklemek | `CustomerFanout.MaxEventsForAFailingHook` |
| Genel adres | Webhook'un gidebileceği IP | `PublicAddress` |
| Park edilen mesaj | Bütün denemelerden sonra bir insanı bekleyen mesaj | `ParkedMessageReport` |

Bağlam haritası:

| Karşı taraf | Yön | Ortak dil | Çeviri nerede |
|---|---|---|---|
| order-service | yukarı akış | `UpdateOrderStatusEvent` | `OrderUpdatedPayload.From` |
| catalog-service | yukarı akış | `ElementPricesChangedEvent` | `PriceUpdatedPayload.From` |
| identity-service | yukarı akış (sorgu) | iç webhook listesinin JSON'u | `IdentitySubscriptionDirectory` (satır → `WebhookSubscription`) |
| müşterinin sunucusu | aşağı akış | `order.updated` / `price.updated` gövdeleri ve üç `X-Element-*` başlığı | `Contracts/`, `HttpWebhookSender` |
| RabbitMQ yönetim API'si | yukarı akış (sorgu) | kuyruk listesi | `ParkedMessageMonitor` |

RabbitMQ olayı ile webhook gövdesi ayrı tiplerdir. Olaya yeni bir alan eklenirse müşterinin gördüğü JSON kendiliğinden değişmez.

**2. DDD.** Aggregate yoktur, çünkü bu serviste ömrü olan ve kuralla değişen bir şey yoktur; her olay baştan sona tek seferde işlenir. Değer nesneleri vardır: `WebhookSubscription` ve `WebhookMessage` değişmez. Alan servisi olarak `PublicAddress` (saf kural) ve `HookCoolOff` (yalnız bellekte duran sayaç) bulunur. Alan olayı üretilmez; servis olayların son durağıdır.

| Kural | Nerede uygulanır |
|---|---|
| Sipariş bilgisi yalnız sahibine gider | `UpdateOrderStatusConsumer` müşterisiz olayı bırakır; `CustomerFanout` yalnız o müşterinin listesini ister |
| Webhook yalnız genel bir adrese gider | `PublicAddress.IsPublic`, bağlantı anında `PublicOnlyConnector` |
| Webhook yalnız `https` ile ve URL'de parola olmadan gider | `WebhookSubscription.TryGetDestination` |
| İmzalanan metin gönderilen metindir | `WebhookMessage` gövdeyi bir kez üretir |
| Aynı olayın her denemesi ve her yeniden teslimi aynı kimliği taşır | `WebhookMessage.DeliveryId`, tüketicilerde broker mesajının kimliği |
| Eski fiyat duyurulmaz | `PriceUpdatedPayload.From`, kuyrukta `x-message-ttl` |
| Bir müşterinin ölü adresi başkasının olayını bekletmez | `CustomerFanout`, `HookCoolOff` |

Veritabanı olmadığı için bu kuralların ikinci bir bekçisi yoktur; onların yerini testler tutar.

**3. SOLID ve OOP.**

- Tek sorumluluk: gönderimin beş işi beş yerdedir: kime (`IdentitySubscriptionDirectory`), kaç kez ve hangi hızla (`CustomerFanout`, `BroadcastFanout`), ne (`WebhookMessage`), nasıl (`HttpWebhookSender`), nereye izin var (`PublicAddress`, `PublicOnlyConnector`).
- Açık/kapalı: yeni bir webhook olayı için bir gövde tipi ve bir tüketici eklenir; gönderim, imza ve adres kuralları değişmez.
- Yerine geçebilirlik: `IWebhookSender` alıcının hatasını sonuç olarak dönmeyi, yalnız iptalde fırlatmayı söz verir; iki iş akışı da buna dayanır.
- Arayüz ayrımı: `ISubscriptionDirectory` iki, `IWebhookSender` bir metottur. Yayın iş akışı müşteri sorgusunu, müşteri iş akışı sayfaları kullanmaz.
- Bağımlılığın tersine çevrilmesi: portları `Application` tanımlar, `Infrastructure` uygular. `Domain` HttpClient, MassTransit ve ASP.NET tanımaz. Servis tek proje olduğu için bunu derleyici değil `NotificationArchitectureTests` denetler. Saat `TimeProvider`'dır; 10 saniyelik bekleme bu sayede testte anında geçer.
- Nesne tasarımı: kalıtım yoktur. İş akışlarının arayüzü de yoktur, çünkü tek uygulamaları vardır; testler onları gerçek halleriyle, yalnız ağı değiştirerek çalıştırır (`WebhookPipeline`).

**4. ACID yerine teslim garantileri.** Veritabanı işlemi olmadığı için atomiklik de yoktur: bir olayın on adresinden yedisine gönderilmişken servis çökebilir. Verilen söz şudur:

| Soru | `order.updated` | `price.updated` |
|---|---|---|
| Broker'dan bu servise | en az bir kez; olay ancak bütün adresler bitince onaylanır | en az bir kez, ama 60 saniyeden uzun bekleyen olay silinir |
| Bu servisten müşteriye | elden gelen: 10 sn arayla iki deneme, sonra bırakılır | elden gelen: tek deneme, sonraki tur telafi eder |
| Adres sürekli başarısızsa | müşterinin aynı anda işlenen ilk 8 olayı yine iki deneme alır; fazlası o adres için denenmeden bırakılır. İlk başarıdan sonra her olay yeniden gider | 10 dakika atlanır, sonra tek deneme; sürekli yavaş (2 sn'den geç) cevap veren adres de böyledir |
| Aynı teslim iki kez gelebilir mi? | evet, aynı `X-Element-Delivery` ile | evet, aynı `X-Element-Delivery` ile |
| Sıra korunur mu? | hayır; olaylar paralel işlenir | hayır; `ChangedAt` hangisinin yeni olduğunu söyler |
| Liste okunamazsa | 5/15/30/60 sn sonra yeniden, sonra `_error` kuyruğu | tur biter, sonraki tur telafi eder |

Bir `order.updated` işlenirken servis durursa:

1. Liste okunmadan: hiçbir şey gönderilmemiştir. Olay kuyruğa döner.
2. Bazı adreslere gönderildikten sonra: olay kuyruğa döner ve sonraki örnek bütün adreslere yeniden gönderir. Daha önce almış olanlar aynı `X-Element-Delivery` değerini görür ve atar.
3. İki deneme arasındaki 10 saniyede: normal kapanmada bekleme iptal edilir ve hata olarak dışarı çıkar; olay "bitti" sayılmaz, park da edilmez, kuyruğa döner.
4. Bütün adresler bittikten sonra, onaydan önce: 2. maddeyle aynı.

Paralellik sınırlıdır: aynı anda en çok 64 sipariş olayı, olay başına en çok 10 POST, fiyat yayınında en çok 20 POST. Cevap vermeyen bir adres sipariş olaylarının en çok 8'ini, fiyat yayınında tek bir yeri tutar.

**5. TDD.**

| Katman | Dosyalar | Ne kanıtlar |
|---|---|---|
| Kural | `PublicAddressTests`, `PriceUpdatesTests` (`Payload_…`) | yasaklı aralıkların iki ucu, son fiyat, eskime sınırı |
| İş akışı ve uyarlama | `CustomerFanoutTests`, `BroadcastFanoutTests`, `WebhookMessageTests`, `PublicOnlyConnectorTests`, `IdentitySubscriptionDirectoryTests` | deneme sayısı, bekleme, yer sınırı, paralellik, iptal, imza, başlıklar, DNS rebinding, yönlendirme, proxy, zaman aşımı |
| Sözleşme | `ParkedMessageEndpointsTests`, `OrderPayload_IsSentWithTheseNames`, `Payload_IsSentWithTheseNames` | JSON'un harfi harfine hali ve durum kodları |
| Mimari | `NotificationArchitectureTests` | katmanların yönü |
| Broker | `NotificationPriceWebhookIntegrationTests` (gerçek RabbitMQ) | toplu işleme, kapanma ve yeniden teslim, ölü bir adresin başkalarını bekletmemesi, kuyruk adları |

Müşteri adresleri hiçbir testte gerçek değildir: `WebhookPipeline` servisin kendi kaydını (`AddWebhookDelivery`) kurar ve yalnız iki HTTP işleyicisini değiştirir. Böylece adres kuralı dışında her satır üretimdekiyle aynıdır; adres kuralını da `PublicOnlyConnectorTests` sahte DNS ile dener.

Yeni bir kural önce testle yazılır. Örnek: IANA, genel IPv6 aralığının içinden yeni bir özel aralık ayırırsa (`3fff::/20` böyle eklendi):

1. `PublicAddressTests.ANonPublicAddress_IsRefused`'a o aralıktan bir adres `InlineData` olarak eklenir ve testin kırmızı olduğu görülür.
2. `PublicAddress.NonPublicIPv6` listesine aralık, yanına nedeni yazılır; test yeşile döner.
3. `APublicAddress_IsAllowed`'a aralığın hemen dışındaki bir adres eklenir. Bu, aralığın fazla geniş yazılmasını yakalar.

**6. Bilinen sınırlar ve bilinçli tercihler.**

- İki denemesi de başarısız olan `order.updated` o adres için kaybolur; yalnız loga düşer. Sürekli başarısız bir adreste aynı anda işlenen 8 olaydan fazlası denenmeden kaybolur. Kalıcı bir gönderim kuyruğu veritabanı ister ve bugünkü kararla ertelenmiştir ([sadeleştirme yol haritası](../adr/SIMPLIFICATION-ROADMAP.md)). Siparişin doğru hali her zaman `GET /api/v1/orders/{id}` ile okunur.
- 8 yer sınırı ölü adresler içindir. Yavaş ama çalışan bir adresin (örneğin 3,5 saniyede 200) sipariş olayları atılmaz, bu yüzden böyle bir müşterinin yığılması başkalarını hâlâ bekletir: 300 olayın arkasındaki olay ölçümde 13,9 saniye bekledi. Bunu da sınırlamak, çalışan bir adresin olaylarını atmak ya da müşteri başına kuyruk açmak demektir.
- Aynı anda 8 müşterinin adresi ölü ve hepsinin 8'er olayı varsa 64 yer yine dolar.
- 3 tur boyunca ve 10 dakikada bir yapılan yoklamada yavaş hook'lar fiyat turunu yine uzatır.
- Sıra garantisi yoktur: hızlı ilerleyen bir siparişte `Completed`, `Shipping`'ten önce gelebilir. Alıcı durumu kesin bilgi değil, sorgulama işareti saymalıdır.
- Tekrarı alıcı eler (`X-Element-Delivery`); bu servis gördüğü mesajları saklamaz. Başlık imzanın dışındadır.
- `HookCoolOff` ve park cevabının önbelleği bellektedir. Servis birden çok kopya çalıştırılırsa her kopya kendi sayacını tutar; sonuç yine doğrudur, yalnız ölü adresler daha çok denenir.
- Bir müşterinin en çok 10 adresi vardır; bu sınırı identity-service koyar, buradaki `MaxHooksPerEvent` ikinci emniyettir.
- Host'un adreslerinden biri bile özelse gönderim reddedilir. İç ve dış adresi birlikte yayınlayan (split-horizon) bir isim bu yüzden kullanılamaz.

## Testler

Birim testleri `deploy/tests/Element.Services.UnitTests/Notification/` klasöründedir ve Docker istemez:

- `PublicAddressTests.cs`: engellenen her aralıktan en az bir adres ve bayt sınırında bitmeyen aralıkların iki ucu; hemen dışlarındaki adreslerin serbest olduğu.
- `PublicOnlyConnectorTests.cs` (sahte DNS ve soketle): isim bir kez çözülür ve tam denetlenen adrese bağlanılır (DNS rebinding); adreslerden biri özelse hiçbirine bağlanılmaz; ölü adresten sonrakine geçilir; iptal iptal olarak çıkar; yönlendirme izlenmez; proxy kullanılmaz.
- `IdentitySubscriptionDirectoryTests.cs` (yerel portlarda gerçek HTTP): yönlendirmenin izlenmemesi ve iç anahtarın başka sunucuya gitmemesi, sistem proxy'sinin kullanılmaması, cevap vermeyen identity'nin 4 saniyede bırakılması.
- `WebhookMessageTests.cs`: imzanın `openssl` ile hesaplanmış değere eşitliği, başlıklar ve gövde, `https` olmayan ya da parola taşıyan URL'ye hiç gönderilmemesi, yalnız 2xx'in başarı sayılması, cevap gövdesinin okunmaması, sırrın yazdırılmaması.
- `CustomerFanoutTests.cs`: yalnız o müşterinin listesinin iç anahtarla sorulması, 10 hook sınırı, 10 saniye sonra tek tekrar, yavaş bir adresin öbürlerini bekletmemesi, aynı teslim kimliği, liste okunamayınca hata (401, 403 ve 503 aynı), kapanmanın kestiği denemenin hata olarak çıkması, müşterisiz olayın bırakılması, gövdenin JSON'u. Ölü adres için: 20 olaydan yalnız 8'inin beklemesi, bu 8'in ikinci denemesini alması, müşterinin öbür hook'unun ve başka müşterinin etkilenmemesi, düzelen adresin bekletilmeden her olayı alması, kapanmanın yerleri geri vermesi, fiyatlardaki başarısızlığın siparişlere sayılmaması, bırakılan olayın yalnız kimliklerle loglanması.
- `BroadcastFanoutTests.cs`: bütün sayfaların gezilmesi ve her adrese tek POST, sayfalamayı bilmeyen eski identity, ilerlemeyen sayfaların ikinci kez gönderilmemesi, tek deneme, okunamayan sayfa, 20 POST sınırı, cevap vermeyen adresin sonraki sayfaları bekletmemesi, kapanma, dinlendirme ve geri dönüş, her seferinde yavaş olan adresin de dinlendirilmesi (sınırın iki yanı).
- `PriceUpdatesTests.cs`: element başına en yeni fiyat, JSON'un harfi harfine hali, 30 saniye sınırı; bellek içi MassTransit üzerinde bir tur ile hemen ardındaki satışın tek gönderim olması ve en yeni olayın kimliğini taşıması.
- `ParkedMessageMonitorTests.cs` ve `ParkedMessageEndpointsTests.cs`: hangi kuyrukların sayıldığı, 15 saniyelik önbellek, broker'a sorulamayınca `unknown`, iki ucun JSON'u ve durum kodları.
- `NotificationArchitectureTests.cs`: katmanların yönü.

Entegrasyon testleri `deploy/tests/Element.Services.IntegrationTests/NotificationPriceWebhookIntegrationTests.cs` dosyasındadır (`Category=Integration`, Docker gerekir). RabbitMQ gerçektir; identity listesi ve müşteri adresleri HTTP işleyicileriyle oynanır, çünkü webhook yalnız genel HTTPS adrese gider:

- `PriceEventsOnTheBroker_ReachEverySubscriberOnce_SignedAndWithTheLatestPrices_AndOldPricesReachNobody`: bir saat önceki fiyat kimseye gönderilmez; bir tur ile bir satış birlikte yayınlanınca 130 abonenin her biri son fiyatları taşıyan, kendi sırrıyla imzalı tek bir POST alır.
- `OrderUpdate_CutOffByAShutdown_IsDeliveredByTheNextInstance_UnderTheSameId`: servis iki deneme arasında ya da identity kapalıyken yeniden deneme beklerken durdurulur. 7,5 saniyeden kısa sürede kapanır, olay `_error` kuyruğuna düşmez ve sonraki örnek onu aynı teslim kimliğiyle gönderir.
- `OneCustomersDeadEndpoint_DoesNotHoldBackAnotherCustomersUpdate`: cevap vermeyen bir adrese giden 320 olay (64 yerin beş katı) başka bir müşterinin olayını 12 saniyeden uzun bekletmez.
- `AnIdentityServiceThatHangs_DelaysAnOrderUpdate_ButDoesNotLoseIt`: cevap vermeyen identity 4 saniyede bırakılır, olay 5 saniye sonra yeniden denenir ve aynı kimlikle ulaşır.
- `EventsThatWaitedForAnUpgrade_AreTakenFromTheQueuesTheyWaitIn`: iki kuyruğun adı ve argümanları sabittir. Önceki sürümün kuyruğunda bekleyen olayları yeni sürüm alır; kuyruk adı değişirse test kırmızıya döner.

```bash
# Bu servisin birim testleri
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Element.Services.UnitTests.Notification"

# Bu servisin entegrasyon testleri (Docker gerekir)
dotnet test deploy/tests/Element.Services.IntegrationTests/Element.Services.IntegrationTests.csproj --filter "FullyQualifiedName~NotificationPriceWebhook"
```
