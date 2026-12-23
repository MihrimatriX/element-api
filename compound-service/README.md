# Bileşik (`compound-service`)

compound-service mağazanın ürün listesini sunar: elementlere bağlı bileşikler, allotroplar ve gram preparatları (API v1). Yalnız okunur.

214 eğitim molekülü (su, aspirin…) bu listede değildir. Onlar bilimsel API’dedir (v2): [`science-service`](../science-service/README.md), kapıda `/api/v2/compounds/**`, doğrudan host portu `5009`. Eğitim molekülü kendiliğinden mağaza ürünü olmaz.

| | |
|--|--|
| **Port** | `5007` |
| **Teknoloji** | .NET 10 |
| **Veri** | Postgres `element_compound_db`, `compounds.json` ile tohumlanır (187 ürün) |
| **Kuyruk** | Yok |
| **Komşular** | gateway (HTTP) · catalog (element fiyatı; SKU çarpanı burada) · order (tutar hesabı) |

Kapıda `GET /api/v1/compounds/**` API anahtarı istemez.

## Bu kutu ne yapar?

Mağaza listesi (v1) kısa SKU kayıtlarından oluşur: `priceMult`, bağlı olduğu element ve slug (`aucl3`, `elemental-au`). Fiyat = ana elementin alış fiyatı × çarpan × gram. Çarpanı bu servis verir, tutarı order hesaplar.

Arama (`q`) slug, formül, sembol ve iki adda arar; `iyot`, `İyot` ve `IYOT` aynı ürünü bulur. Ürün tablosu açılışta belleğe alınır ve dakikada bir arka planda yeniden okunur. İstekler bu okumayı beklemez; Postgres sonradan giderse ya da takılırsa son liste sunulmaya devam eder.

## Ne yapmaz?

Stok inventory’de, sanal borsa last/bid/ask değerleri catalog’dadır. Bu servis sipariş yazmaz ve Rabbit dinlemez.

## Kimle konuşur?

```
tarayıcı → gateway → compound (v1 GET)
order → compound SKU + catalog ask  (fiyat hesabı; stok inventory)
```

## Nasıl açılır?

Tam platform: `./deploy/scripts/present-platform.ps1`.

Yalnız bu servis:

```powershell
docker compose --env-file docker/.env up -d --build compound-service
```

Host’ta (Postgres ayaktayken):

```powershell
dotnet run --project compound-service/Element.Services.Compound.API/Element.Services.Compound.API.csproj
```

`compounds.json`’a eklenen ürün, imaj yeniden derlenip servis açılınca tabloya eklenir. Var olan slug’ın değişen satırı eklenmez; onu migration ya da elle `UPDATE` ile değiştir. PubChem kimliklerini yenilemek için `node deploy/scripts/refresh-compound-properties.mjs`.

## Sık istekler

```bash
curl "http://localhost:5000/api/v1/compounds?q=klorur"
curl http://localhost:5000/api/v1/compounds/aucl3
curl http://localhost:5000/api/v1/elements/au/compounds
```

Doğrudan erişim `:5007` üzerinden. Tasarım ve testler: [docs/kilavuz/compound.md](../docs/kilavuz/compound.md). Swagger (Development): http://localhost:5007/swagger

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| Mağazada 214 ürün yok | Beklenen durum; o moleküller science-service’tedir |
| Servis hiç açılmıyor | `Data/compounds.json` ya da `compound-properties.json` eksik, ya da Postgres yok; nedeni açılış logunda |
| Elle değiştirilen ürün görünmüyor | Liste dakikada bir, isteklerle birlikte yenilenir; ikinci isteği dene. Tarayıcı kendi kopyasını 5 dakika tutar. Logda `The product table could not be read` varsa Postgres cevap vermiyor |
| 502 mağaza | Gateway cluster’ı sorunlu veya compound ayağa kalkmamış |

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md) · [Catalog](../catalog-service/README.md)
