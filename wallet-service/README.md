# Cüzdan (`wallet-service`)

wallet-service kâğıt KREDI’yi yönetir: bakiye, defter (ledger), holdings ve masadan satış (desk sell) burada.

Order doğrudan para çekmez; `PaymentRequested` event’i yollar. Wallet tutarı bakiyeden düşer ya da isteği reddeder. Gerçek banka yok; sipariş başına tavan 50.000 KREDI (`CREDIT_LIMIT`; order-service aynı değişkeni okur, ikisine aynı değer verilmeli).

| | |
|--|--|
| **Port** | `5005` |
| **Teknoloji** | Java 21, Spring Boot 4.1 |
| **Veri** | Postgres `element_wallet_db` · RabbitMQ kuyruğu `wallet-service` |
| **Komşular** | order (`PaymentRequested` / refund) · inventory + catalog (`ElementSold` desk) · identity (`UserDeleted`) · gateway (`/me`, `/desk`) |

Kapıdaki `/api/v1/me/**` ve `/api/v1/desk/**` istekleri buraya gelir (API anahtarı ve `X-User-Id` ile). Doğrudan `:5005` de çalışır, ama normal kullanımda istekler gateway’den geçer.

## Bu kutu ne yapar?

Hesap ilk kez `GET /me/wallet` çağırdığında hoş geldin grant’i yazılır (`WALLET_WELCOME_GRANT`; yerel varsayılan 10.000, public compose 1.000). Bir event cüzdan açmaz. Alış saga’sı geldiğinde tutar bakiyeden düşülür. Masadan satışta element bid fiyatından satılır, gram holdings’ten düşülür ve KREDI yazılır.

- Ledger ve bakiye: kimde ne kadar olduğu.
- Holdings: gram ve ortalama maliyet (`avgCostElx` kablodaki eski isimdir; değer KREDI).
- Desk sell: `POST /desk/sell`, `ElementSoldEvent` yayınlar (inventory restock + catalog fiyat nudge). İsteğe bağlı `Idempotency-Key` (UUID) ile tekrar gönderim ikinci kez satmaz, ilk satışın yanıtını döner; aynı anahtar başka bir satışta kullanılırsa 409.
- Sipariş başına tek sonuç: ödenen bir sipariş ya teslim edilir (gram) ya iade edilir (KREDI), ikisi birden olmaz.
- Hesap silme: identity `UserDeletedEvent` yayınlayınca o kullanıcının cüzdanı, holdings'i, ledger ve teslim kayıtları tek işlemde silinir. Süren bir siparişin sonradan gelen mesajı cüzdanı geri getirmez; yalnız siparişin kimliği 30 gün saklanır, müşterininki değil. Olay iki kez gelir (silme anında ve yaklaşık yarım saat sonra); ikincisi, silme anında yolda olan bir cüzdan isteğinin açtığı cüzdanı da siler.

Ekranda para birimi KREDI’dir. Kablodaki `balanceElx`, `INSUFFICIENT_ELX` gibi adlar bilinçli olarak eski wire adlarıyla bırakıldı; kural kök README’deki sözleşmede.

## Ne yapmaz?

Sipariş kaydı tutmaz (order). Stok ayırmaz (inventory). Fiyatı kendisi belirlemez (catalog). Gerçek tahsilat yapmaz.

## Nasıl açılır?

Tercih edilen yol tam platform: `./deploy/scripts/present-platform.ps1`; wallet konteyneri de bununla açılır.

Yalnız bu servis (Postgres ve Rabbit ayaktayken):

```powershell
docker compose --env-file docker/.env up -d --build wallet-service
```

Host’ta (JDK 21, Maven 3.9+):

```powershell
cd wallet-service
mvn -q package
java -jar target/wallet-service-1.0.0.jar
```

## Sık uçlar

Hepsi kapıdan da çağrılabilir: `http://localhost:5000/...`

| Ne yapmak istiyorsun | İstek |
|----------------------|--------|
| Bakiyem | `GET /api/v1/me/wallet` |
| Kasam (holdings) | `GET /api/v1/me/holdings` |
| Kredi hareketlerim (defter) | `GET /api/v1/me/ledger?limit=50` (sonraki sayfa: `&cursor=<nextCursor>`) |
| Masadan sat | `POST /api/v1/desk/sell` |

Para birimini yanıttaki `currency: "KREDI"` alanından doğrula.

## Kuyruk (gelen → giden)

| Gelen | Ne olur |
|-------|---------|
| `PaymentRequestedEvent` | Debit (tavan 50.000), ardından `PaymentProcessedEvent` veya `PaymentFailedEvent` (`INSUFFICIENT_ELX`, tavan cümlesi, `ORDER_CANCELLED`, `NO_WALLET`) |
| `PaymentRefundRequestedEvent` | Alış varsa bir kez iade; yoksa siparişi kapatan 0 KREDI’lik kayıt. Cüzdanı olmayan müşteride yalnız siparişi kapatır (`closed_orders`) |
| `AssetsCreditedEvent` | Holdings’e gram yaz (sipariş başına bir kez) |
| `UserDeletedEvent` | Hesaba ait her şeyi sil |
| – | Masadan satışta `ElementSoldEvent` yayınlanır |

Mesaj URN zarfı MassTransit’inkiyle aynıdır: `Element.Shared.Events:*`.

## Sağlık

Diğer servislerdeki gibi `/info`, `/health`, `/health/live`, `/health/ready`. Spring ayrıca `/actuator/health` sunar; Docker healthcheck `/health` kullanır.

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| Sipariş Submitted kaldı, ödeme yok | Bu worker veya Rabbit; `PaymentRequested` gelmiyor |
| Holdings boş ama sipariş Completed | `AssetsCredited` asenkron işlenir; biraz bekle veya smoke poll kullan |
| 402 `INSUFFICIENT_ELX` | Bakiye yetmiyor; değer yine KREDI |
| Olay hiç işlenmedi | 5 denemede (≈15 sn backoff) işlenemeyen mesaj `wallet-service_failed` kuyruğuna düşer; okunamayan mesaj (bozuk JSON, eksik kimlik) ile kalıcı olarak reddedilen (ör. ödenmemiş siparişin teslimi) hiç denenmeden oraya gider. Rabbit UI’dan bak veya geri taşı |
| Servis açılmıyor: `CREDIT_LIMIT must be a positive amount` | Tavan sıfır ya da negatif verilmiş; düzelt ya da boş bırak (varsayılan 50.000) |
| Servis açılmıyor: `canceling statement due to lock timeout` | İlk güncellemede şema `wallets` kilidini 5 sn içinde alamadı; yeniden başlayınca bir daha dener. Sürerse veritabanında uzun süredir açık bir işlem ara |
| Satışa 409 | Aynı `Idempotency-Key` daha önce başka bir satışta kullanılmış; yeni satışa yeni anahtar ver |

Tasarım (aggregate, işlem sınırları, kilitler, testler): [docs/kilavuz/wallet.md](../docs/kilavuz/wallet.md#tasarım-ilkeleri)

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md)
