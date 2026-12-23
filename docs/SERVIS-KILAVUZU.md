# Servis kılavuzu

Hangi servis ne işe yarar, hangisini açmak yeter? Bu sayfa yalnız bunu anlatır. Uçlar, mesajlar, ayarlar ve kod haritası [sistem kılavuzundadır](kilavuz/README.md); her servisin nasıl çalıştırıldığı klasörünün `README.md` dosyasında yazar.

## İki ürün, bir repo

| Ürün | Ne görürsün | Çalışan servisler |
|------|-------------|-------------------|
| Atlas ve açık API | Periyodik tablo, bileşikler, laboratuvar, öğrenme rotaları, defter, `/api/v2` | yalnız `science-service` |
| Tam platform | Yukarıdakiler ve hesap, piyasa, mağaza, cüzdan, sipariş | hepsi |

Laboratuvarda suyu keşfetmek gerçek bir deney tarifi değildir ve cüzdanı değiştirmez. Mağazadan altın almak gerçek para veya kargo içermez; para birimi sanal KREDI'dir.

`/api/v2` herkese açıktır. Cüzdan ve sipariş API anahtarı ya da web oturumu ister.

## Kim ne yapar?

Tarayıcı servislere doğrudan gitmez; bütün API istekleri gateway'den (`:5000`) geçer.

| Klasör | Ne yapar | Port | İçi |
|--------|----------|------|-----|
| [web-app](../web-app/README.md) | Ekranda gördüğün uygulama | 6241 / 5173 | [kılavuz](kilavuz/web-app.md) |
| [gateway-service](../gateway-service/README.md) | Tek giriş: yönlendirir, kimliği doğrular, hız sınırı koyar | 5000 | [kılavuz](kilavuz/gateway.md) |
| [science-service](../science-service/README.md) | Bilim API'si (`/api/v2`): kayıtlar, arama, karşılaştırma, istatistik, kimya hesapları. Veritabanı yok | 5009, tek başına 5080 | [kılavuz](kilavuz/science.md) |
| [identity-service](../identity-service/README.md) | Hesap, oturum, API anahtarı, webhook kaydı, öğrenme ilerlemesi | 5001 | [kılavuz](kilavuz/identity.md) |
| [catalog-service](../catalog-service/README.md) | 118 elementin sanal fiyatı, piyasa panosu, canlı fiyat akışı | 5002 | [kılavuz](kilavuz/catalog.md) |
| [compound-service](../compound-service/README.md) | Mağazadaki bileşik ürünleri ve fiyat çarpanları | 5007 | [kılavuz](kilavuz/compound.md) |
| [order-service](../order-service/README.md) | Siparişi alır, stok → ödeme → kargo adımlarını yönetir (saga) | 5003 | [kılavuz](kilavuz/order.md) |
| [wallet-service](../wallet-service/README.md) | KREDI bakiyesi, hareket defteri, varlıklar, geri satış | 5005 | [kılavuz](kilavuz/wallet.md) |
| [inventory-service](../inventory-service/README.md) | Gram stoğu: ayırır, bırakır, kesin düşer | 5008 | [kılavuz](kilavuz/inventory.md) |
| [shipment-service](../shipment-service/README.md) | Sahte kargo kaydı ve takip numarası | 5004 | [kılavuz](kilavuz/shipment.md) |
| [notification-service](../notification-service/README.md) | İmzalı webhook gönderir: `order.updated`, `price.updated` | 5006 | [kılavuz](kilavuz/notification.md) |
| [shared-lib](../shared-lib/README.md) | .NET servislerinin ortak olay sözleşmeleri, günlük ve sağlık uçları. Kendi başına çalışmaz | — | [kılavuz](kilavuz/shared-lib.md) |

PostgreSQL, Redis ve RabbitMQ da compose ile açılır. Betikler [deploy/](../deploy/README.md), env dosyaları [docker/](../docker/README.md) klasöründedir; ikisinin içi [altyapı kılavuzunda](kilavuz/altyapi.md) anlatılır.

Bir siparişin servisler arasındaki yolu: [sipariş saga'sı](kilavuz/mimari.md#sipariş-sagası).

## Hangisini açmalıyım?

| Ne yapacaksın | Komut | Adres |
|---------------|-------|-------|
| Bütün ürünü görmek | `./deploy/scripts/present-platform.ps1` | http://localhost:6241 |
| Yalnız atlas ve v2 | `./deploy/scripts/present-local.ps1` | http://127.0.0.1:5080 |
| Arayüzü değiştirmek (platform açıkken) | `npm --prefix web-app run dev -- --host localhost --port 5173 --strictPort` | http://localhost:5173 |
| Tek bir servisi değiştirmek | Servis klasörünün README'sindeki komut | README'de |

Durdurmak için `./deploy/scripts/stop-local.ps1` (veriler kalır). Ayrıntı ve sorun giderme: [YEREL-CALISTIRMA.md](YEREL-CALISTIRMA.md).

## Çalışıyor mu?

Her backend servisi aynı uçları sunar:

| Yol | Anlamı |
|-----|--------|
| `/health/live` | Süreç ayakta |
| `/health/ready` (`/health` aynı) | Veritabanı, kuyruk gibi gerekenler hazır |
| `/info` | Ad, sürüm, ortam, bağlantılar |

`/metrics` ve `/health-ui` bilinçli olarak yok; 404 döner ([ADR 0001](adr/0001-observability-metrics.md)).

## Karıştırma

- **KREDI ve `Elx`.** Ekranda para birimi KREDI'dir. API'deki `balanceElx`, `INSUFFICIENT_ELX` gibi eski adlar bilerek korunur; adlarını değiştirmek sözleşmeyi kırar.
- **İki bileşik listesi.** Laboratuvar ve `/compound/h2o` science-service'teki 214 bilimsel kayda bakar. Mağazanın rafı compound-service'teki ayrı bir ürün listesidir; bir molekülün atlasta olması satıldığı anlamına gelmez.
- **Stok ve fiyat.** Stok inventory-service'indir. catalog-service'in gösterdiği stok bir kopyadır; siparişte kararı inventory verir ([ADR 0004](adr/0004-stock-single-source.md)).
- **Ödeme servisi yok.** KREDI'yi wallet-service çeker.
