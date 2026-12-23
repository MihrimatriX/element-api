# Haberci (`notification-service`)

notification-service, sipariş durumu değişince kullanıcının kayıtlı HTTPS adresine `order.updated` webhook’u, fiyatlar değişince de abone olan herkese `price.updated` webhook’u gönderir. Fiyat panosu bu servisten beslenmez; market ve shop sayfaları fiyatları catalog’un canlı akışından (`GET /api/v1/market/stream`), akış yokken kendi anketleriyle alır.

Tarayıcı `:5006`’ya bağlanmaz; kapı bu servisten yalnız park edilen mesajların özetini dışarıya açar. Servis yalnız Rabbit, identity’nin iç ucu ve dış webhook adresleriyle konuşur.

| | |
|--|--|
| **Port** | `5006` (gateway yalnız `/api/v1/status/messages` yolunu açar) |
| **Teknoloji** | .NET 10, MassTransit |
| **Veri** | Kendi Postgres’i yok. Kuyruklar: `notification-order-updates`, `notification-price-updates` |
| **Komşular** | order ve catalog (event üretir) · identity (webhook listesi) · senin HTTPS uçların |

## Bu kutu ne yapar?

1. Order saga’sı sipariş durumunu günceller ve `UpdateOrderStatusEvent` kuyruğa düşer.
2. Bu servis event’i tüketir.
3. Identity’ye iç sorgu atar: `GET /api/v1/internal/webhooks?event=order.updated&customerId=…` (`INTERNAL_API_KEY`).
4. Her hook’a HTTPS POST gönderir: gövde JSON, başlıklar `X-Element-Event: order.updated`, `X-Element-Signature` (HMAC-SHA256, hook secret) ve `X-Element-Delivery` (teslim kimliği).
5. 2xx dışındaki cevap başarısızdır; ~10 sn sonra bir kez daha dener, sonra o adres için bırakır.
6. Adresin art arda 3 gönderimi başarısız olduysa, aynı anda işlenen olaylarından yalnız 8’i onu bekler (iki deneme hakları durur). Fazlası o adres için denenmeden bırakılır ve loglanır; böylece ölü bir adres başka müşterileri bekletmez. İlk başarılı gönderimden sonra her olay yeniden gider.

Ne garanti edilir: olay broker’dan en az bir kez alınır, yani servis gönderim ortasında kapanırsa webhook tekrar gelebilir. Tekrarı `X-Element-Delivery` ile ele. Sıra garantisi yoktur ve iki denemesi de başarısız olan ya da ölü bir adreste yer bulamayan gönderim kaybolur; siparişin doğru halini her zaman `GET /api/v1/orders/{id}` ile oku. Ayrıntı: [kılavuz, Tasarım ilkeleri](../docs/kilavuz/notification.md#tasarım-ilkeleri).

Yalnız https:// adresleri kabul edilir; private/SSRF host’lar bilinçli olarak reddedilir. HTTP veya `user:pass@` içeren URL kabul edilmez.

Fiyatlar için akış ayrıdır:

1. catalog fiyatlar değiştikçe `ElementPricesChangedEvent` yayınlar: 15 saniyelik simülatör turunda bütün elementler, bir satıştan sonra tek element.
2. Bu servis olayları toplu alır (ilk olaydan sonra 1 sn bekler, en çok 100 olay) ve element başına son fiyata indirger. Bir tur ile ardındaki satış tek gönderim olur. En yeni olayı 30 saniyeden eski olan toplu iş gönderilmez.
3. `price.updated` abonelerini identity’den sayfa sayfa okur: `GET /api/v1/internal/webhooks?event=price.updated&limit=100`, sonraki sayfa `&after=<son id>`.
4. Her aboneye tek, imzalı POST gönderir; aynı anda en çok 20 POST sürer, cevap vermeyen adres yalnız kendi yerini tutar. Gövde: `{ ChangedAt, Prices: [{ Symbol, Price }], Timestamp }`.
5. Hiçbir şey yeniden denenmez: kaçan gönderimi en geç 15 saniye sonraki tur telafi eder. Art arda 3 kez başarısız olan ya da 2 saniyeden geç cevap veren (200 dönse bile) adres 10 dakika atlanır, sonra tek deneme alır. Önce 2xx dön, işini sonra yap.

SignalR ve ELK kaldırıldı. İstemci kendi siparişini API anahtarıyla `GET /orders/{id}` üzerinden sorar.

## Kod nasıl düzenli?

Tek proje, katmanlar klasör olarak ayrıdır (`NotificationArchitectureTests` denetler):

| Klasör | İçinde ne var |
|---|---|
| `Domain` | Webhook nereye gidebilir (`PublicAddress`), mesaj ve imza (`WebhookMessage`), abonelik, ölü adresleri dinlendirme (`HookCoolOff`) |
| `Application` | İki iş akışı: müşterinin olayı (`CustomerFanout`) ve herkese giden olay (`BroadcastFanout`); portlar |
| `Infrastructure` | identity listesi, HTTPS gönderimi, yalnız genel adreslere bağlanan bağlayıcı |
| `Contracts` | Müşterinin aldığı JSON gövdeleri |
| `Consumers`, `Monitoring` | RabbitMQ tüketicileri ve park edilen mesaj uçları |

## Ne yapmaz?

Sipariş oluşturmaz. KREDI veya stok bilmez. E-posta göndermez (e-posta identity’nin mailer’ının işi; çoğu kurulumda SMTP boş olduğundan kapalı). Gateway üzerinden HTTP API sunmaz.

## Kimle konuşur?

```
order  --UpdateOrderStatusEvent-->  notification
catalog  --ElementPricesChangedEvent-->  notification
notification  --iç HTTP-->  identity (webhook listesi)
notification  --HTTPS POST-->  senin sunucun
```

Webhook’lar identity API’sinden kaydedilir (`/api/v1/webhooks/**`, JWT). notification yalnız bu listedeki adreslere yazar.

## Nasıl açılır?

Tam platformla birlikte açılır:

```powershell
./deploy/scripts/present-platform.ps1
```

Yalnız bu servis (Rabbit ve identity ayaktayken):

```powershell
docker compose --env-file docker/.env up -d --build notification-service
```

Host’ta:

```powershell
dotnet run --project notification-service/Element.Services.Notification.API/Element.Services.Notification.API.csproj
```

Gerekli ortam değişkenleri: `IdentityServiceInternalUrl` (Compose’ta identity’nin DNS adı) ve `INTERNAL_API_KEY` (identity’dekiyle aynı değer).

## Sağlık

`/info`, `/health`, `/health/live` ve `/health/ready` uçları var; `/health/ready` Rabbit’in hazır olup olmadığını gösterir. Örnek: `curl http://localhost:5006/health/ready`

`/metrics` ve `/health-ui` 404 döner; observability yığını yok.

### Park edilen mesajlar

`/health/parked` bütün `*_failed`, `*_error` ve `*_skipped` kuyruklarını mesaj sayısıyla listeler (yalnız iç ağ). Aynı kontrolün özeti gateway üzerinden herkese açıktır: `GET /api/v1/status/messages`. İkisi de mesaj bekliyorsa ya da broker'a sorulamıyorsa `503` döner; çalışma süresi izleyicisini bu adrese bağlarsan park edilen ilk mesajda haber alırsın. Sayılar RabbitMQ yönetim API'sinden 15 saniyede bir okunur (`RabbitMQ__ManagementUrl`, Compose'ta `http://rabbitmq:15672`).

```bash
curl -s http://localhost:5006/health/parked
curl -s http://localhost:5000/api/v1/status/messages
```

## Webhook’u denemek

1. Hesap aç, JWT al.
2. Identity’de webhook kaydet (event `order.updated`, https URL ve secret).
3. Mağazadan sipariş ver; saga ilerledikçe POST gelmeli.
4. İmzayı doğrula: gövde byte’ları ve hook secret ile HMAC-SHA256 hex hesapla, `X-Element-Signature` ile sabit zamanlı karşılaştır. Gövdedeki `Timestamp` (unix saniye) imzaya dahildir; 5 dakikadan eskiyse isteği reddet (replay koruması).

Fiyat webhook’u için sipariş vermek gerekmez: event `price.updated` ile kaydet, ilk POST en geç 15 saniye sonra gelir. Gövdede `OrderId` yoktur; tekrarları `X-Element-Delivery` başlığıyla ya da `ChangedAt` ile ele.

Bir sipariş olayı müşterinin en çok 10 hook’una paralel gider. Her hook için 4 sn zaman aşımı vardır; başarısız olursa 10 sn sonra bir deneme daha yapılır. Yönlendirmeler izlenmez, cevap gövdesi okunmaz. Özel, loopback, link-local, CGNAT ve NAT64 adresleri bağlantı anında, DNS’ten çözülen IP üzerinde engellenir.

Yerelde `https://localhost` çoğu zaman SSRF/private engeline takılır; gerçek bir dış HTTPS adresi veya tünel kullan.

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| Ticker / piyasa donuk | Sorun bu serviste değil; market anketine veya catalog’a bak |
| Webhook hiç gelmiyor | Identity’de kayıt yok, event adı yanlış veya identity iç ucu 401 ya da 403 dönüyor (`INTERNAL_API_KEY`) |
| `price.updated` hiç gelmiyor | catalog’un fiyat simülatörü kapalı (`PriceSimulator__Enabled`), identity eski sürüm (sayfasız liste yalnız ilk 10 kaydı verir) veya adres 3 kez başarısız ya da yavaş (2 sn’den geç) olduğu için 10 dakikalığına atlanıyor (logda `paused`, öncesinde `failed` / `slow`) |
| `price.updated` seyrek geliyor | Çok sayıda yavaş veya ölü adres var; bir tur bitmeden sonraki başlamaz, biriken olaylar tek gönderimde birleşir |
| `order.updated` olaylarının bir kısmı eksik | Adres o sırada cevap vermiyordu. Logda `did not reach webhook <id>` satırı ve teslim kimliği vardır; siparişin doğru halini `GET /api/v1/orders/{id}` ile oku |
| POST reddediliyor | HTTP URL, private IP veya imza uyuşmazlığı |
| Sipariş Completed, hook yok | Bu worker veya Rabbit endpoint’i `notification-order-updates` |
| `notification-order-updates_error` kuyruğunda mesaj | Identity iç ucu ~2 dk boyunca cevap vermedi (kapalı / 401 / 403 / 5xx). Sebep düzelince mesajı Rabbit UI’dan ana kuyruğa geri taşı |
| Konteyner unhealthy | Rabbit yok; `/health/ready` ile kontrol et |
| `/api/v1/status/messages` `503`, `status: parked` | Bir servis bir mesajı denemelerden sonra işleyemedi. `/health/parked` hangi kuyruk olduğunu söyler; o servisin README'sindeki "Bozulursa" satırına bak, sebebi gidermeden mesajı geri taşıma |
| `/api/v1/status/messages` `503`, `status: unknown` | Yönetim API'sine ulaşılamadı: broker kapalı, `management` eklentisi yok ya da kullanıcı yanlış (logda `Could not read queue depths`) |

Webhook fanout’unun ve fiyat gönderiminin birim testleri `deploy/tests/Element.Services.UnitTests/Notification` içinde; gerçek RabbitMQ üzerindeki testi `deploy/tests/Element.Services.IntegrationTests/NotificationPriceWebhookIntegrationTests.cs`.

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md) · [Identity](../identity-service/README.md)
