# Element kataloğu (`catalog-service`)

catalog-service 118 elementin mağaza kaydını tutar ve sanal piyasa fiyatını yönetir (API v1). Bilimsel API (v2) burada değil, [`science-service`](../science-service/README.md)’tedir; kapıda `/api/v2/**` altındadır (doğrudan host portu `5009`).

Demirin fiyatı ve ticker’ı buradadır. Su molekülü burada değil, `compound-service`’tedir. Gram stok inventory-service’te tutulur; catalog onun kopyasını gösterir (`StockLevelsChanged` olayı ve açılışta `GET /api/v1/stock`) ve fiyat nudge olaylarını dinler.

| | |
|--|--|
| **Port** | `5002` |
| **Teknoloji** | .NET 10 |
| **Veri** | Postgres `element_market_db` + kaynaklı fiziksel değerler (`element-properties.json`) |
| **Redis** | Yok (kasıtlı; gateway/identity hâlâ Redis kullanır) |
| **Komşular** | gateway · inventory (stok) · order (fiyat okur) · wallet/desk, ElementSold ile (fiyat nudge) · compound (ürün listesi) · science (bilimsel v2) |

## Bu kutu ne yapar?

Piyasa uçları (v1) arama, kategori, komşu hücre, sanal last/bid/ask, hareket listesi ve fiyat geçmişi sunar. Fiyat geçmişi kapıdan API anahtarı ister; ticker herkese açıktır.

Fiyat değişimleri yoklamadan izlenebilir: `GET /api/v1/market/stream` bir Server-Sent Events akışıdır. Yaklaşık 15 saniyede bir bütün fiyatlar, bir sipariş ya da masa satışından hemen sonra o elementin fiyatı gelir; alanlar pano satırıyla aynıdır (`symbol`, `last`, `change24hPct`, `bid`, `ask`). Akış, servisin tur başına bir kez yayınladığı `ElementPricesChangedEvent` olayından beslenir. Ayrıntı: `docs/kilavuz/catalog.md`, "Canlı fiyat akışı".

Sipariş tamamlanınca kuyruktan `OrderCompleted` veya `ElementSold` gelir ve catalog fiyatı biraz iter (market maker). Stok ayırma ve düşüm inventory’de yapılır. Yanıtlardaki `availableStock` inventory’deki stoğun kopyasıdır ve normalde bir saniye içinde onu izler; fiyat modeli stoğa değil, ayrı bir piyasa derinliğine bakar.

Sipariş ön kontrolü bu kopyaya değil, doğrudan inventory’ye bakar.

Liste, pano ve istatistik bellekte paylaşılan bir görüntüden gelir ve birkaç saniyede bir yenilenir. Postgres takılırsa ya da kapanırsa bu uçlar son görüntüyü en çok 1 dakika daha verir, sonra `500` döner. Ticker ve tek element her zaman veritabanından okunur, çünkü işlem fiyatı onlardan alınır.

## Ne yapmaz?

Bilimsel kayıt ve fotoğraf (science-service), bileşik ve mağaza SKU’su (compound-service), öğrenme ilerlemesi ve stok rezervasyonu burada değildir.

## Kimle konuşur?

```
GET /api/v1/…      → gateway → catalog
order ön-kontrol   → catalog (ask) + inventory (stok) + wallet (bakiye)
OrderCompleted / ElementSold → catalog (yalnız fiyat nudge; stok yok)
StockLevelsChanged           → catalog (stok kopyası; fiyat yok)
```

## Nasıl açılır?

Tam platform: `./deploy/scripts/present-platform.ps1`.

Yalnız bu servis: `docker compose --env-file docker/.env up -d --build catalog-service`

Host’ta (Postgres ve Rabbit ayaktayken):

```powershell
dotnet run --project catalog-service/Element.Services.Element.API/Element.Services.Element.API.csproj
```

`element-properties.json` değişirse imajı veya host sürecini yeniden derle; dosya açılışta bir kez okunur, eksikse servis açılmaz.

## Sık istekler

İstekler kapıdan (`http://localhost:5000`) ya da doğrudan `:5002` üzerinden gönderilir.

```bash
# Piyasa
curl "http://localhost:5002/api/v1/elements/search?q=altin"
curl http://localhost:5000/api/v1/elements/au/ticker
curl http://localhost:5000/api/v1/market/movers
# Canlı fiyat akışı (SSE); -N tamponlamayı kapatır
curl -N http://localhost:5000/api/v1/market/stream
```

Tek kayıt sembolle istenir; `fe`, `Fe` ve `FE` aynı kaydı verir.

Swagger: http://localhost:5002/swagger (kapıdaki `/swagger` buraya yönlendirir).

### Liste parametreleri

`category`, `block`, `phase`, `group`, `period`, `minPrice`, `maxPrice`, `inStock`, `sort`, `order`, `page`, `pageSize`

Tasarım, işlem sınırları ve testler: [docs/kilavuz/catalog.md](../docs/kilavuz/catalog.md).

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| Servis hiç açılmıyor | `Market__SpreadPct` 1 ya da üstünde, `Data/element-properties.json` eksik ya da Postgres yok; nedeni açılış logunda |
| Pano açılıyor ama ticker `500` veriyor | Postgres cevap vermiyor; pano eldeki görüntüyü gösterir. Logda `could not be read` uyarısı vardır |
| Sipariş stokta takılı | inventory worker’ı veya Rabbit; catalog stok ayırmaz, yalnız kopyasını gösterir |
| Stok inventory’dekinden farklı | `StockLevelsChanged` consumer’ı, `Inventory__BaseUrl` ya da inventory kapalı; catalog 5 dakikada bir rafın tamamını yeniden okur |
| RabbitMQ’da `OrderCompleted`, `ElementSold` ya da `StockLevelsChanged` kuyruğu birikiyor | Postgres cevap vermiyor; mesajlar park edilmez, veritabanı dönünce işlenir |
| `…_error` kuyruğunda mesaj var | Veritabanıyla ilgisi olmayan bir hata; nedeni mesajın `MT-Fault-Message` başlığında |
| Fiyat hiç oynamıyor | `OrderCompleted` / `ElementSold` consumer’ı veya PriceSimulator |

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md)
