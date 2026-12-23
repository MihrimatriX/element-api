# Sipariş (`order-service`)

order-service sanal ticaretteki sipariş saga’sını yönetir: siparişi kaydeder, event’leri yollar ve sipariş durumunu ilerletir. KREDI defteri ve stok bu serviste tutulmaz.

Örneğin 10.000 KREDI ile altın alınırken order siparişi açar, inventory stok ayırır, wallet KREDI’yi çeker, shipment takip numarası üretir.

| | |
|--|--|
| **Port** | `5003` |
| **Teknoloji** | Node.js 22, TypeScript, Express |
| **Veri** | Postgres `element_order_db` (sipariş, saga, outbox, işlenmiş mesajlar, silinecek hesaplar) · RabbitMQ |
| **Komşular** | inventory · wallet (`PaymentRequested`) · shipment · catalog (fiyat) · notification (durum event’i) · identity (`UserDeleted`) |

Kapıdaki adres `http://localhost:5000/api/v1/orders`; API anahtarı (`X-API-Key`) ister. Gateway kullanıcıyı `X-User-Id` başlığıyla ekler.

Cüzdan, holdings ve desk sell wallet-service’tedir (`/api/v1/me/**`, `/desk/**`). Stok sorgusu inventory’dedir (`/api/v1/stock/**`).

## Bu kutu ne yapar?

- Alış: `POST /orders`. Fiyat olarak catalog’daki ask kullanılır, tutar kesin ondalıkla hesaplanır; stok ön kontrolü inventory’de, bakiye ön kontrolü wallet’ta yapılır. Fiyat, stok ya da bileşik o an sorulamıyorsa hiçbir şey yazılmadan 503 ve `Retry-After: 5` döner.
- Bakiye yetmezse 402 döner (kablodaki reason `INSUFFICIENT_ELX`; değer KREDI’dir).
- Saga sırası: `StockReserved`, `PaymentRequested`, `PaymentProcessed`, `ShipmentRequested`, `Completed` (ardından `AssetsCredited` ve `OrderCompleted`).
- Outbox: mesajlar siparişle aynı işlemde Postgres’e yazılır, dispatcher onları karar sırasıyla RabbitMQ’ya yayınlar.
- İşlenemeyen mesaj 4 tekrardan sonra, okunamayan mesaj hemen `order-service-saga_failed` kuyruğuna park edilir.
- PostgreSQL ya da RabbitMQ kapanınca servis ayakta kalır ve dönünce kendisi yeniden bağlanır. Veritabanı yokken istekler en geç 5 saniyede 503 alır, saga mesajları sayılmadan bekler; broker yokken siparişler alınır ve olayları outbox’ta bekler. Hangi kesintide ne olur: [servis kılavuzu](../docs/kilavuz/order.md), “Kesintiler”.
- Zaman aşımı, hata veya iptal durumunda `OrderStockRelease` ve `PaymentRefundRequested` yayınlanır.
- İptal: `POST /orders/{id}/cancel`. Müşteri, kargo istenmeden önce (`Submitted`, `StockReserved`) iptal edebilir; sipariş `Failed` olur, stok bırakılır, ödeme alındıysa iade istenir. `Shipping` ve `Completed` için 409 döner (`ORDER_NOT_CANCELLABLE`). Tekrar eden istek zararsızdır. Gerekçe: [ADR 0008](../docs/adr/0008-order-cancellation-is-a-failed-order.md).
- Hesap silme: identity `UserDeletedEvent` yayınlayınca hesap `deleted_customers` tablosuna not edilir ve bitmemiş siparişleri (`Shipping` dahil) durdurulur. Bütün siparişleri, geç gelen saga yanıtları için 10 dakika bekletildikten sonra izleriyle birlikte silinir. Not, silinecek sipariş kalmayana kadar durur; bu yüzden servis uzun süre kapalı kalsa da sipariş geride kalmaz. Neyin ne kadar tutulduğu: [servis kılavuzu](../docs/kilavuz/order.md), “Silinen hesap”.

Ekranda para birimi KREDI’dir. Kablodaki `balanceElx` gibi adlar bilinçli olarak eski haliyle bırakıldı; kural kök README’deki sözleşmede.

Ayrı bir payment JVM yok; kredi tavanına (`CREDIT_LIMIT`, varsayılan 50.000 KREDI) sipariş alınırken burada, ödeme çekilirken wallet’ta bakılır. İki servise aynı değer verilmelidir.

## Ne yapmaz?

Gerçek tahsilat yapmaz. Ledger ve holdings tutmaz (wallet). Stok ayırmaz (inventory). Katalog fiyatını kendisi belirlemez. Bildirim webhook’u göndermez (notification).

## Kod nasıl bölünür?

| Klasör | İçinde ne var |
|--------|---------------|
| `src/domain` | `Order` aggregate’i, saga tablosu, `Grams` / `Kredi` / kimlik tipleri. Hiçbir kütüphane içe aktarmaz. |
| `src/application` | Kullanım durumları: sipariş ver, saga yanıtını uygula, iptal, zaman aşımı, hesap silme, okuma. Dışarıyı `ports.ts` üzerinden görür. |
| `src/contracts` | Kablodaki biçim: yayınlanan event’ler ve MassTransit zarfı. |
| `src/db` · `src/messaging` · `src/services` | Adaptörler: PostgreSQL (outbox dahil), RabbitMQ, kardeş servisler. Birbirlerini içe aktarmazlar. |
| `src/routes` · `src/saga` | Girişler: HTTP uçları, saga kuyruğu, zaman aşımı süpürücüsü, hesap silici. |
| `src/index.ts` | Hepsini birbirine bağlar ve servisi başlatır. |

Kurallar, işlem sınırları, çökme anlarında ne olduğu ve bilinen sınırlar: [servis kılavuzu, “Tasarım ilkeleri”](../docs/kilavuz/order.md).

## Kimle konuşur? (saga)

```
POST /orders → inventory reserve → PaymentRequested → wallet
           → ShipmentRequested → shipment → Completed
           → inventory fulfill + AssetsCredited + catalog nudge
           → UpdateOrderStatus → notification (webhook)
```

## Nasıl açılır?

Tercih edilen yol tam platform: `./deploy/scripts/present-platform.ps1`.

Yalnız bu servis: `docker compose --env-file docker/.env up -d --build order-service`

Host’ta:

```powershell
cd order-service
npm ci
npm run build
npm start
```

Gerekenler: Postgres `element_order_db`, RabbitMQ; ayrıca wallet, inventory, catalog, compound ve shipment. Açılış sırası önemli değildir: eksik olan gelene kadar servis bekler ve `/health/ready` 503 döner.

## Kontroller

```powershell
npm run check          # tip denetimi (testler dahil)
npm test               # bütün testler; PostgreSQL testleri için Docker yeter
npm run test:coverage  # aynı testler, satır kapsamıyla
```

Docker çalışmıyorsa ve `DATABASE_URL` da verilmemişse PostgreSQL testleri atlanır (“skipped”). Aynı saga testlerini yerel platformun Postgres’ine karşı çalıştırmak için: `./deploy/scripts/test-saga.ps1`.

## Sık uçlar

| Ne | İstek |
|----|--------|
| Sipariş ver | `POST /api/v1/orders` + `X-API-Key` + `Idempotency-Key` |
| Liste / durum | `GET /api/v1/orders` · `GET /api/v1/orders/{id}` |
| İptal et | `POST /api/v1/orders/{id}/cancel` + `X-API-Key` (kargodan önce; sonrası 409) |

Gram cinsinden `quantity` en fazla dört ondalık alır. Aynı `Idempotency-Key` ve aynı gövdeyle tekrar gelen istek yalnız bir kez ücretlendirilir; içerik farklıysa `409` döner.

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| 402 | Wallet bakiyesi yetmiyor |
| `POST /orders` 503, `/health/ready` 200 | catalog, inventory ya da (bileşik siparişinde) compound yanıt vermiyor |
| `/health/ready` 503 | PostgreSQL ya da RabbitMQ’ya ulaşılamıyor; hangisi olduğu yanıtta ve logda yazar |
| Stokta takılı | inventory worker’ı veya Rabbit |
| Ödendi, Completed değil | shipment veya kuyruk; `order-service-saga_failed` kuyruğunda bekleyen mesaj var mı bakın |
| Çift düşüm şüphesi | Outbox ve idempotency bunu önler; `npm test` bu durumu sınar |

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md)
