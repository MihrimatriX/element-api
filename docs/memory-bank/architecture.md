# Mimari

Kısa tur: [servis kılavuzu](../SERVIS-KILAVUZU.md). Her servisin içi: [sistem kılavuzu](../kilavuz/README.md), uygulamada `/kilavuz`. Gerekçeler: [mimari kararlar](../README.md#mimari-kararlar).

## Çalışma profilleri

| Profil | Giriş | Nasıl açılır |
|---|---|---|
| Tam platform (varsayılan yerel) | http://localhost:6241 | `present-platform.ps1` ya da `docker compose` |
| Bağımsız atlas | http://127.0.0.1:5080 | `present-local.ps1` (`docker-compose.science.yml`); tek imaj, veritabanı ve broker yok |
| Public host | yerelde 8080 / 8081 / 8082, sunucuda 443 | `present-public.ps1 -Environment Dev|Test|Prod` ya da `server-up.sh`; [PUBLIC-HOST.md](../PUBLIC-HOST.md) |
| Ön yüz geliştirme | http://localhost:5173 | Vite; çalışan gateway'e bağlanır |

## İstekler

Tarayıcı web'i (6241) ve gateway'i (5000) görür. Gateway istekleri dağıtır:

- `/api/v2/**` → science 5009 (bilim API'si, [ADR 0010](../adr/0010-science-service-owns-v2.md))
- `/api/v1/**` → identity 5001, catalog 5002, order 5003, shipment 5004, wallet 5005, notification 5006, compound 5007, inventory 5008

Servis portları yalnız `127.0.0.1`'e açıktır.

## Kim neyin sahibi?

- **Bilimsel kayıtlar:** science-service. İki JSON dosyasını açılışta belleğe alır; veritabanı ve sır istemez.
- **Fiyat:** catalog-service. **Stok:** inventory-service; catalog kopyasını tutar ([ADR 0004](../adr/0004-stock-single-source.md)).
- **KREDI ve varlıklar:** wallet-service. **Sipariş ve saga:** order-service.
- **Hesap, oturum, anahtar, öğrenme ilerlemesi:** identity-service.

Her servisin kendi veritabanı ve kullanıcısı vardır. Redis'i yalnız gateway okur; identity de biten oturum ve iptal edilen anahtarı orada işaretler.

Satın alma: stok ayır → KREDI çek (tavan 50.000) → kargola. Hata olursa stok bırakılır, ödeme bir kez iade edilir. Olaylar outbox ile yazılır ([ADR 0003](../adr/0003-service-layering-outbox-tdd.md)).

## Ön yüz ve öğrenme

React 19, TypeScript, Vite, Tailwind 4, Radix. Atlas verisini gateway'den ya da atlas sunucusundan alır; API'ye ulaşamazsa siteyle yayımlanan JSON kopyasını gösterir. Laboratuvar kuralları tarayıcıda çalışır (`chemistry.ts` ve `known-compounds.json`), cüzdanı değiştirmez. Misafir ilerlemesi kullanıcı seçmeden hesaba eklenmez.

Mağaza ürün listesi bilim kataloğundan ayrıdır: yeni bir bileşik kaydı kendiliğinden satılık ürün olmaz.

## Bu makinede

Postgres 5432 (ya da `POSTGRES_HOST_PORT`), Redis 6380. 3000, 5433 ve 6379 başka uygulamalara ait olabilir; sahibini kontrol etmeden durdurma.
