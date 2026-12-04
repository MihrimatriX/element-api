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

Bu çağrı başarısız olursa (bağlantı hatası, 401, 5xx) henüz hiçbir şey gönderilmemiştir ve hata fırlatılır. MassTransit olayı 5, 15, 30 ve 60 saniye arayla (toplam ~110 sn) yeniden dener. Yine olmazsa olayı `notification-order-updates_error` kuyruğuna bırakır, yani olay sessizce kaybolmaz.

Dönen hook'lardan en çok 10 tanesine (`MaxHooksPerEvent`) paralel gönderilir; fazlası için uyarı loglanır. JSON gövde (`OrderId`, `Status`, `ErrorMessage`, `TrackingNumber`, `Timestamp`) hook'un gizli anahtarıyla HMAC-SHA256 ile imzalanır ve `X-Element-Signature` + `X-Element-Event` başlıklarıyla POST edilir. `Timestamp` (unix saniye) imzalı gövdenin içindedir, böylece alıcı eski ya da tekrar oynatılan teslimleri reddedebilir. Her POST ayrıca `X-Element-Delivery` başlığında RabbitMQ mesajının kimliğini taşır.

Teslim "en az bir kez"dir: servis gönderim yarıdayken kapanır ya da çökerse RabbitMQ aynı mesajı yeniden verir ve webhook'lar tekrar gönderilir. Bu servisin veritabanı olmadığı için tekrar gelen mesajı kendisi ayıklayamaz (inbox/outbox yok; RabbitMQ'ya da olay yayınlamaz). Yeniden teslimde mesaj kimliği aynı kaldığından `X-Element-Delivery` değeri de aynıdır; alıcı daha önce gördüğü değeri atarak tekrarları eler. Başlık imzalı gövdenin dışındadır, yani gövde ve imza değişmedi. Başarısız gönderim 10 saniye sonra bir kez daha denenir; bu bekleme sırasında RabbitMQ mesajı onaylanmamış kalır. Gönderim paralel olduğu için bir olay en kötü durumda tek hook'un süresi kadar (4 + 10 + 4 sn) sürer.

### Fiyat webhook'u (`price.updated`)

catalog-service fiyatlar her değiştiğinde tek bir `ElementPricesChangedEvent` yayınlar: simülatörün 15 saniyelik turunda bütün elementler, bir satıştan sonra tek element. Bu servis olayları `notification-price-updates` kuyruğundan toplu alır: ilk olaydan sonra 1 saniye bekler, en çok 100 olayı birleştirir ve aynı anda tek toplu iş yürütür. Birleştirmede her element için en yeni olaydaki fiyat kalır. Böylece bir tur ile hemen ardından gelen satış tek gönderim olur. Yavaş bir gönderim turu ya da yeniden başlatma yüzünden biriken olaylar da eski fiyatların sırayla gönderilmesine değil, son fiyatları taşıyan tek gönderime dönüşür.

En yeni olayı 30 saniyeden eski olan toplu iş hiç gönderilmez (`StaleAfter`); güncel fiyat zaten en geç bir tur sonra gelir. Kuyruğun kendisi de eski fiyat biriktirmez: kimsenin almadığı olayı broker 60 saniye sonra siler (`x-message-ttl`, `QueuedEventLifetime`). Servis kapalıyken catalog yayınlamaya devam eder; bu sınır olmasaydı kuyruk kesintinin her turu kadar büyürdü. Kuyruk argümanı sonradan değiştirilecekse önce kuyruk silinmelidir, çünkü broker başka argümanla yeniden tanımlamayı reddeder.

Gövde `order.updated` ile aynı biçimdedir (alan adları büyük harfle başlar): `ChangedAt` (en yeni fiyatın anı, UTC), `Prices` (simgeye göre sıralı `Symbol` ve gram fiyatı `Price`) ve `Timestamp` (unix saniye). `X-Element-Delivery` başlığı toplu işteki en yeni olayın mesaj kimliğidir.

Bu olay tek müşteriye değil herkese gider, bu yüzden abonelikler sayfa sayfa okunur: `GET /api/v1/internal/webhooks?event=price.updated&limit=100`, sonraki sayfa için `&after=<son satırın id'si>`. 100'den kısa gelen sayfa sonuncudur. Her sayfa aynı anda en çok 20 POST ile gönderilir (`BroadcastParallelism`).

`order.updated`'den farkı şudur: hiçbir şey yeniden denenmez.

- Her hook tek deneme alır. Kaçan gönderimi en geç 15 saniye sonraki tur telafi eder; eski fiyatı geç göndermek kimsenin işine yaramaz.
- Abonelik sayfası okunamazsa tur orada biter ve uyarı loglanır; tüketici hata fırlatmaz. Fırlatsaydı MassTransit iki dakika boyunca yeniden dener, sonra kimsenin istemediği fiyatları `_error` kuyruğuna bırakırdı.
- Art arda 3 gönderimi başarısız olan hook 10 dakika atlanır (`HookCoolOff`). Süre dolunca tek deneme alır; o da başarısızsa yine 10 dakika bekler, başarılıysa sayaç sıfırlanır. Bu olmasaydı ölü adresler (kapanmış bir tünel, silinmiş bir sunucu) her 15 saniyede 4 saniyelik zaman aşımıyla 20 yerden birini tutar ve herkesin gönderimini geciktirirdi. Sayaç yalnız bellekte durur; servis yeniden başlayınca sıfırlanır.

Kararın gerekçesi ve elenen seçenekler: [ADR 0005](../adr/0005-price-events-stream-and-webhooks.md).

Eski bir identity-service sürümü `after` ve `limit` parametrelerini yok sayıp kimliksiz en çok 10 satır döner; bu durumda o tek sayfa gönderilir ve tur biter. Sayfalar ilerlemiyorsa (kimlik yok ya da aynı sayfa tekrar geldi) tur uyarı loglayıp durur.

Güvenlik (SSRF koruması): Yalnız `https://` adreslerine ve içinde `kullanıcı:parola@` olmayan URL'lere gönderilir. Özel adres kontrolü yalnız bağlantı anında, gerçekten bağlanılacak IP'ler üzerinde yapılır. Bu yüzden DNS rebinding için arada boşluk kalmaz. Host'un çözüldüğü adreslerden biri bile genel değilse bağlantı reddedilir.

- IPv4'te 0/8, 10/8, 127/8, 169.254/16, 172.16/12, 192.168/16, 192.0.0/24, 198.18/15, 100.64/10 ve 224 ile üstü (çok noktaya yayın, ayrılmış, yayın) engellenir.
- IPv6'da yalnız genel unicast `2000::/3` serbesttir. Loopback, `::`, ULA (AWS IMDS `fd00:ec2::254` dahil), link-local, çok noktaya yayın, IPv4-uyumlu `::a.b.c.d` ve NAT64 `64:ff9b::/96` engellenir.
- IPv4-mapped IPv6 adresleri önce IPv4'e çevrilir.

Yönlendirme izlenmez, proxy kullanılmaz, cevap gövdesi okunmaz (yalnız başlıklar beklenir). Hata loglarına URL'nin yalnız host kısmı yazılır, çünkü yol ve sorgu kısmı çoğu zaman bir sır içerir.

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
| Dinler | `UpdateOrderStatusEvent` | Order saga sipariş durumunu her değiştirdiğinde (`notification-order-updates`) | Müşterinin `order.updated` webhook'larını identity'den alır ve en çok 10 tanesine paralel, imzalı POST gönderir; liste alınamazsa yeniden denenir, sonunda `notification-order-updates_error` kuyruğuna düşer. |
| Yayınlar | `order.updated` (HTTPS webhook, RabbitMQ değil) | Yukarıdaki olay müşteri kimliğiyle geldiğinde | Müşterinin sunucusuna sipariş numarası, durum, hata mesajı, takip numarası ve imzalı `Timestamp` iletir; `X-Element-Delivery` başlığı tekrarları elemek için mesaj kimliğini taşır. |
| Dinler | `ElementPricesChangedEvent` | catalog-service fiyatları her değiştirdiğinde (`notification-price-updates`, toplu: en çok 100 olay, 1 sn bekleme, tek toplu iş) | Olayları element başına son fiyata indirger, 30 saniyeden eskiyse atar; değilse `price.updated` abonelerini sayfa sayfa okuyup her birine tek, imzalı POST gönderir. Hata fırlatmaz, yeniden denemez. |
| Yayınlar | `price.updated` (HTTPS webhook, RabbitMQ değil) | Yukarıdaki toplu iş güncel fiyat taşıdığında | Abone olan her adrese `ChangedAt`, `Prices` (`Symbol`, `Price`) ve imzalı `Timestamp` iletir; `X-Element-Delivery` en yeni olayın mesaj kimliğidir. |

## Kod haritası

### `notification-service/Element.Services.Notification.API/Program.cs`
Servisi ayağa kaldıran başlangıç kodu: loglama, iki adlandırılmış HttpClient, iki RabbitMQ tüketicisi ve sağlık uçları burada bağlanır.

| Fonksiyon | Ne yapar |
|---|---|
| Üst düzey başlangıç kodu | Serilog'u açar, `WebhookFanout`'u tekil kaydeder, `webhooks` (yalnız genel adreslere bağlanan, yönlendirmesiz, proxysiz) ve `webhooks-internal` istemcilerini 4 sn zaman aşımıyla tanımlar, sağlık kontrollerini açar (RabbitMQ kontrolünü MassTransit kaydeder), yönetim API'si için `rabbitmq-management` istemcisini ve `ParkedMessageMonitor`'ü kaydeder, kapanma süresini 8 sn ile sınırlar (Docker'ın 10 sn SIGTERM→SIGKILL penceresi; onaylanmamış mesajlar kuyruğa döner), sipariş tüketicisini `notification-order-updates` kuyruğuna 5/15/30/60 sn yeniden deneme aralıklarıyla bağlar, fiyat tüketicisini toplu seçenekleriyle (100 olay, 1 sn, tek toplu iş) `notification-price-updates` kuyruğuna bağlar (ön getirme 200, yoksa toplu iş broker'ın verdiği kadar küçük kalır; mesaj ömrü 60 sn) `/info` + `/health` uçlarını ve park edilen mesajların iki ucunu (`/health/parked`, `/api/v1/status/messages`) kurar. |

### `notification-service/Element.Services.Notification.API/Monitoring/ParkedMessageMonitor.cs`
Park kuyruklarındaki mesajları RabbitMQ yönetim API'sinden sayan ve cevabı kısa süre saklayan izleyici.

| Fonksiyon | Ne yapar |
|---|---|
| `ParkedQueue(Name, Messages)` | Bir park kuyruğu ve içinde bekleyen mesaj sayısı. |
| `ParkedMessageReport(BrokerReachable, Queues, CheckedAt)` | Son kontrolün sonucu; `Total` bekleyen mesajların toplamı, `Status` `ok`, `parked` ya da `unknown`. |
| `ClientName` / `CacheLifetime` / `RequestTimeout` | Adlandırılmış istemcinin adı (`rabbitmq-management`), cevabın saklandığı süre (15 sn) ve broker'a sorunun zaman aşımı (3 sn). |
| `ParkedMessageMonitor(httpClientFactory, time, logger)` | İstemci fabrikasını, saati ve logger'ı alır. |
| `ConfigureClient(client, configuration)` | İstemciyi `RabbitMQ:ManagementUrl` adresine (yoksa `http://<RabbitMQ:Host>:15672`) servisin broker kullanıcısıyla Basic kimlik doğrulamasıyla yöneltir. |
| `ReadAsync(ct)` | Saklanan cevap tazeyse onu döner; değilse broker'a bir kez sorar (aynı anda gelen istekler tek soruyu bekler). Mesaj bekliyorsa kuyrukları uyarı olarak loglar; broker'a ulaşılamazsa `unknown` döner, hata fırlatmaz. |
| `IsParkingQueue(name)` | Ad `_failed`, `_error` ya da `_skipped` ile bitiyor mu. |
| `SelectParkingQueues(queues)` | Broker'ın listesinden park kuyruklarını ada göre sıralı seçer. |

### `notification-service/Element.Services.Notification.API/Consumers/UpdateOrderStatusConsumer.cs`
Sipariş durum olayını webhook gönderimine çeviren RabbitMQ tüketicisi.

| Fonksiyon | Ne yapar |
|---|---|
| `UpdateOrderStatusConsumer(webhooks, logger)` | Webhook göndericisini ve logger'ı alır. |
| `Consume(context)` | Olayı loglar; müşteri kimliği yoksa durur, varsa `OrderId`, `Status`, `ErrorMessage`, `TrackingNumber` ve o anki `Timestamp` (unix saniye) içeren gövdeyi `order.updated` olarak, mesaj kimliğini teslim kimliği yaparak o müşterinin webhook'larına gönderir. |

### `notification-service/Element.Services.Notification.API/Consumers/PriceUpdatesConsumer.cs`
Fiyat olaylarını toplu alıp herkese giden `price.updated` webhook'una çeviren RabbitMQ tüketicisi.

| Fonksiyon | Ne yapar |
|---|---|
| `QueueName` / `BatchMessageLimit` / `BatchTimeLimit` / `QueuedEventLifetime` | Kuyruk adı (`notification-price-updates`), bir gönderimde birleştirilen en çok olay sayısı (100), ilk olaydan sonra beklenen süre (1 sn) ve broker'ın alınmamış bir olayı tuttuğu süre (60 sn). |
| `PriceUpdatesConsumer(webhooks, clock, logger)` | Webhook göndericisini, saati ve logger'ı alır. |
| `Consume(context)` | Toplu işi `PriceUpdatedPayload.From` ile tek gövdeye indirger; gövde yoksa (fiyatlar eski) kaç olayın atıldığını loglar. Varsa en yeni olayın mesaj kimliğiyle `BroadcastAsync` çağırır, başarısız ya da yarım kalan turu loglar. İptal dışındaki hiçbir hatayı dışarı vermez. |

### `notification-service/Element.Services.Notification.API/Webhooks/PriceUpdatedPayload.cs`
`price.updated` webhook'unun imzalanan gövdesi ve olayları bu gövdeye indirgeyen kural.

| Fonksiyon | Ne yapar |
|---|---|
| `PriceUpdatedPayload(ChangedAt, Prices, Timestamp)` | Gövde: en yeni fiyatın anı (UTC), simgeye göre sıralı fiyatlar ve gövdenin kurulduğu an (unix saniye). |
| `EventName` / `StaleAfter` | Olay adı (`price.updated`) ve bu kadar eski fiyatların artık duyurulmadığı süre (30 sn). |
| `From(events, now)` | Olayları eskiden yeniye işleyip element başına son fiyatı tutar (simge büyük/küçük harfe bakmaz); hiç fiyat yoksa ya da en yeni olay 30 saniyeden eskiyse `null` döner. |
| `PriceUpdatedItem(Symbol, Price)` | Gövdedeki tek satır: simge ve gram fiyatı. |

### `notification-service/Element.Services.Notification.API/Webhooks/HookCoolOff.cs`
Herkese giden gönderimlerde sürekli başarısız olan hook'ları bir süre atlatan bellek içi sayaç.

| Fonksiyon | Ne yapar |
|---|---|
| `FailuresBeforePause` / `Pause` | Art arda kaç başarısızlıktan sonra atlanacağı (3) ve ne kadar süre atlanacağı (10 dk). |
| `HookCoolOff(clock)` | Saati alır. |
| `IsPaused(hookId)` | Hook şu an atlanıyor mu; kimliği olmayan hook hiç atlanmaz. |
| `Succeeded(hookId)` | Gönderim başarılı: hook'un başarısızlık kaydını siler. |
| `Failed(hookId)` | Gönderim başarısız: sayacı artırır, sınıra ulaşınca (ve sonraki her başarısızlıkta) atlama süresini başlatır. |
| `After(failures, pausedUntil)` | Verilen başarısızlık sayısı için yeni kaydı üretir. |
| `Failing` | Tek hook'un kaydı (`Failures`, `PausedUntil`). |

### `notification-service/Element.Services.Notification.API/Webhooks/BroadcastResult.cs`
Herkese giden bir gönderim turunun özeti.

| Fonksiyon | Ne yapar |
|---|---|
| `BroadcastResult(Hooks, Failed, Paused, Complete)` | Kaç abonelik görüldüğü, kaçının gönderimi başarısız olduğu, kaçının atlandığı ve son sayfaya ulaşılıp ulaşılmadığı. |

### `notification-service/Element.Services.Notification.API/Webhooks/WebhookFanout.cs`
Webhook listesini identity'den alıp imzalı ve SSRF korumalı POST gönderen sınıf: tek müşterinin olayını en çok 10 adrese, herkese giden olayı bütün abonelere sayfa sayfa.

| Fonksiyon | Ne yapar |
|---|---|
| `MaxHooksPerEvent` | Tek müşterinin olayının gönderileceği en fazla hook sayısı (10). |
| `BroadcastPageSize` / `BroadcastParallelism` | Herkese giden gönderimde identity'den bir seferde istenen abonelik sayısı (100) ve aynı anda süren POST sayısı (20). |
| `PublicClientName` / `InternalClientName` | Adlandırılmış HttpClient adları: müşteri webhook'ları için `webhooks`, identity iç ucu için `webhooks-internal`. |
| `WebhookFanout(httpFactory, configuration, logger, clock)` | HttpClient fabrikasını, yapılandırmayı, logger'ı ve `HookCoolOff`'un okuduğu saati alır (verilmezse sistem saati). |
| `PublishAsync(eventName, payload, ct, customerId, deliveryId)` | Abonelikleri yükler (başarısızsa hata fırlatır), 10'dan fazlaysa uyarı loglar, gövdeyi bir kez JSON'a çevirir ve ilk 10 hook'a paralel gönderir; her POST'a `deliveryId`'yi (verilmezse yeni bir kimlik) `X-Element-Delivery` olarak ekler. |
| `BroadcastAsync(eventName, payload, ct, deliveryId)` | Olayı abone olan herkese gönderir: abonelikleri 100'er okur, her sayfayı aynı anda en çok 20 POST ile, hook başına tek denemeyle gönderir; atlanan hook'ları sayar, başarıyı ve başarısızlığı `HookCoolOff`'a bildirir. Sayfa okunamazsa ya da sayfalar ilerlemiyorsa uyarı loglayıp `Complete: false` ile döner; yalnız iptal hata fırlatır. |
| `ConnectPublicAsync(context, ct)` | `webhooks` istemcisinin bağlantı adımı: hostu kendisi çözer, adreslerden biri bile özelse bağlanmayı reddeder, sonra adresleri sırayla dener. Özel adres kontrolünün yapıldığı tek yer burasıdır. |
| `IsPrivate(ip)` | Webhook'un gitmemesi gereken her adres için true döner (IPv4-mapped IPv6 önce IPv4'e çevrilir, sonra aileye göre aşağıdaki iki kontrole gider). |
| `IsNonGlobalIPv6(octets)` | IPv6 adres genel unicast `2000::/3` dışındaysa true döner. |
| `IsPrivateIPv4(octets)` | IPv4 adresin özel, loopback, link-local, CGNAT, benchmark (198.18/15), IETF (192.0.0/24), çok noktaya yayın veya ayrılmış aralıklardan birinde olup olmadığını söyler. |
| `LoadHooksAsync(eventName, customerId, ct, after, limit)` | identity-service'in iç webhook ucundan bir sayfa ister (`after` verilirse o abonelikten sonrasını, `limit` verilirse o kadarını), `INTERNAL_API_KEY` başlığıyla; başarısız yanıtta `HttpRequestException` fırlatır (müşteri olayı yeniden denensin diye; herkese giden gönderim bunu yakalar). |
| `DeliverWithRetryAsync(hook, eventName, delivery, body, ct)` | Tek hook'a gönderir; başarısızsa 10 sn bekleyip aynı teslim kimliğiyle bir kez daha dener. |
| `TrySendAsync(hook, eventName, delivery, body, ct)` | Tek bir hook'a imzalı POST gönderir (`X-Element-Signature`, `X-Element-Event`, `X-Element-Delivery` başlıklarıyla) ve yalnız yanıt başlıklarını bekler; gönderim başarısız olursa (özel adres reddi dahil) host'u loglayıp false (tekrar denenir), geçersiz URL'de true (atlandı) döner. |
| `IsAllowedWebhookUrl(url, destination)` | URL'nin mutlak, `https` ve içinde kullanıcı bilgisi olmayan bir adres olduğunu kontrol eder. |
| `ComputeSignature(secret, body)` | Gövde baytlarının hook gizli anahtarıyla HMAC-SHA256 özetini küçük harfli hex olarak üretir. |
| `Hook` | identity'den gelen tek bir abonelik (`Id`, `Url`, `Secret`, `Events`); eski identity sürümü `Id` göndermez, o zaman boş kalır. |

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
| `RabbitMQ:Username` | `guest` | RabbitMQ kullanıcı adı. |
| `RabbitMQ:Password` | `<yerel-varsayılan>`| RabbitMQ parolası. |
| `ASPNETCORE_ENVIRONMENT` | `Production` (Compose'ta `${ASPNETCORE_ENVIRONMENT:-Development}`) | `Production` ise ortak koruma geliştirme anahtarlarını reddeder. |

## Testler

- `deploy/tests/Element.Services.UnitTests/Notification/WebhookFanoutTests.cs`:
  - `BlocksPrivateDestinations`: IPv4 özel/loopback/link-local/CGNAT/benchmark/IETF/çok noktaya yayın/yayın adreslerinin (ör. 127.0.0.1, 10.1.2.3, 169.254.169.254, 0.0.0.0, 198.18.0.1, 255.255.255.255) ve IPv6 tarafında ::1, ::, fc00::1, fe80::1, ff02::1, `::ffff:` ve `::` ile gömülü IPv4, NAT64 `64:ff9b::…` ve AWS IMDS `fd00:ec2::254` adreslerinin engellendiğini doğrular.
  - `AllowsPublicDestinations`: 8.8.8.8, 100.63.255.255, 172.32.0.1, 2606:4700:4700::1111 ve ::ffff:8.8.8.8 gibi genel adreslerin engellenmediğini doğrular.
  - `OneEventReachesAtMostTheHookCap`: 15 abonelik dönse bile bir olayın tam `MaxHooksPerEvent` (10) hook'a gönderildiğini doğrular.
  - `DeliveryNamesOnlyCurrentEventAndSignsExactBody`: ağa çıkmadan (sahte HttpClient'larla) `X-Element-Event` başlığının yalnızca gönderilen olayı taşıdığını ve `X-Element-Signature` değerinin gövdenin tam HMAC-SHA256 imzası olduğunu doğrular.
  - `EveryAttemptCarriesTheSameDeliveryId_SoReceiversCanDropRedeliveries` (önce test yazıldı): aynı mesajın iki teslimi de aynı `X-Element-Delivery` değerini taşır.
  - `SubscriptionLookupFailureThrowsSoTheEventIsRetried`: identity iç ucu 503 dönünce `HttpRequestException` fırlatıldığını ve hiçbir webhook gönderilmediğini doğrular.
- `deploy/tests/Element.Services.UnitTests/Notification/WebhookBroadcastTests.cs` (sahte identity ve sahte alıcılarla):
  - `Broadcast_WalksEveryPage_AndDeliversToEachHookOnce`: 230 abonelik üç sayfada okunur (`limit=100`, sonraki sayfalar bir öncekinin son kimliğiyle), her adres tam bir kez POST alır.
  - `Broadcast_ToAnIdentityServiceThatDoesNotPageYet_DeliversItsListAndStops`: sayfalamayı bilmeyen eski identity'nin kimliksiz 10 satırı gönderilir ve liste bir kez sorulur.
  - `Broadcast_StopsWhenThePagesDoNotAdvance`: aynı dolu sayfa tekrar gelirse ya da dolu sayfada kimlik yoksa tur `Complete: false` ile biter, sonsuz döngüye girmez.
  - `Broadcast_GivesAFailingHookOneAttempt_AndCountsIt`: 500 dönen adres tek deneme alır ve `Failed` sayılır.
  - `Broadcast_WhenAPageCannotBeRead_ReportsItInsteadOfThrowing`: ikinci sayfa 503 dönünce ilk 100 adres gönderilmiş, sonuç `Complete: false` olur ve hata fırlatılmaz.
  - `Broadcast_KeepsAtMostTwentyDeliveriesInFlight`: aynı anda süren POST sayısı 20'yi geçmez.
  - `Broadcast_LeavesOutAHookThatKeepsFailing_ThenTriesItAgainAfterThePause`: üç başarısızlıktan sonra adres atlanır (çalışan adres her gönderimi alır), 10 dakika sonra tek deneme alır, başarısızsa yine atlanır, yanıt verince sayaç sıfırlanır.
- `deploy/tests/Element.Services.UnitTests/Notification/PriceUpdatesTests.cs`:
  - `Payload_HasTheLatestPriceOfEveryElement_WhateverOrderTheEventsArrivedIn`: olaylar hangi sırayla gelirse gelsin element başına en yeni fiyat kalır, `ChangedAt` en yeni olayın anıdır, fiyatlar simgeye göre sıralıdır.
  - `Payload_IsSentWithTheseNames`: gövdenin JSON'u harfi harfine sabitlenir (`ChangedAt`, `Prices`, `Symbol`, `Price`, `Timestamp`).
  - `Payload_IsNothing_ForPricesThatAreTooOld_OrNoPriceAtAll`: 30 saniye sınırdır; daha eskisi, boş toplu iş ve fiyatsız olay gövde üretmez.
  - `Consumer_DeliversEventsThatArriveTogetherAsOneWebhook_AndNothingForOldPrices`: bellek içi MassTransit üzerinde, bir saat önceki fiyat hiç gönderilmez; bir tur ile hemen ardındaki satış tek `price.updated` gönderimi olur.
- `deploy/tests/Element.Services.UnitTests/Notification/ParkedMessageMonitorTests.cs` (sahte yönetim API'siyle):
  - `IsParkingQueue_LooksAtTheSuffixOnly`: yalnız `_failed`, `_error` ve `_skipped` ile biten adlar park kuyruğudur.
  - `Read_CountsOnlyParkingQueues_AndSaysParked`: asıl kuyruklardaki mesajlar sayılmaz; `messages` alanı olmayan kuyruk 0 sayılır; durum `parked`.
  - `Read_SaysOk_WhenEveryParkingQueueIsEmpty`: park kuyrukları boşken durum `ok`.
  - `Read_SaysUnknown_WhenTheBrokerCannotBeAsked`: yönetim API'si hata dönünce durum `unknown`, hata fırlatılmaz.
  - `Read_AsksTheBrokerOnce_WhileTheAnswerIsFresh`: 15 saniye içinde ikinci okuma broker'a gitmez, sonra gider.
  - `Client_UsesTheBrokerUser_AndOnlyAsksForNameAndCount` ve `Client_PrefersAnExplicitManagementUrl`: adres, kullanıcı ve sorulan sütunlar.
- `deploy/tests/Element.Services.IntegrationTests/NotificationPriceWebhookIntegrationTests.cs` (gerçek RabbitMQ; identity listesi ve müşteri adresleri HTTP işleyicileriyle oynanır, çünkü webhook yalnız genel HTTPS adrese gider):
  - `PriceEventsOnTheBroker_ReachEverySubscriberOnce_SignedAndWithTheLatestPrices_AndOldPricesReachNobody`: bir saat önceki fiyat olayı tüketilir ama kimseye gönderilmez ve liste sorulmaz; bir tur ile bir satış birlikte yayınlanınca 130 abonenin her biri tam bir POST alır (iki abonelik sayfası), gövde herkes için aynıdır ve son fiyatları taşır, her POST abonenin kendi sırrıyla imzalıdır ve hepsi aynı `X-Element-Delivery` değerini taşır.

Birim testlerini çalıştırmak için:

```bash
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "Category!=Integration"
```

Yalnızca bu servisin testleri:

```bash
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Element.Services.UnitTests.Notification"
```
