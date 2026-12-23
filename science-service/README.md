# Bilim servisi (`science-service`)

science-service, 118 element ve bilimsel bileşik kataloğu için herkese açık, salt okunur `/api/v2` API’sidir. Veritabanı, kuyruk, hesap ve mağaza yoktur; bütün veri imajın içindeki iki JSON dosyasıdır.

İki biçimde çalışır:

| | Bilim profili (tek kutu) | Tam platform |
|--|--|--|
| **Ne sunar** | Türkçe atlas sitesi ve API | Yalnız API |
| **Adres** | http://127.0.0.1:5080 | Gateway üzerinden `/api/v2/…`; doğrudan http://127.0.0.1:5009 |
| **Compose** | `docker-compose.science.yml` | `docker-compose.yml` |
| **İmaj hedefi** | varsayılan (`site`) | `--target api` |
| **İstek sınırı** | İstemci başına dakikada 300 | Kapalı; sınırı gateway uygular |

Ticaret yığınını açmadan tabloyu ve laboratuvarı göstermek istediğinde bilim profilini kullan.

## Ne sunar?

`GET /api/v2` bütün uçları birer satırla listeler. Sözleşmenin tamamı `/api/v2/openapi.json` adresindedir.

| Uç | Ne yapar |
|--|--|
| `/api/v2/elements`, `/api/v2/compounds` | Arama, filtre, aralık, sıralama ve sayfalama ile liste; JSON veya CSV |
| `/api/v2/elements/{kimlik}`, `/api/v2/compounds/{kimlik}` | Tek kayıt: sembol, atom numarası veya id; bileşikte slug veya PubChem CID |
| `/api/v2/elements/{kimlik}/compounds` | Elementi içeren bileşikler |
| `/api/v2/elements/{kimlik}/neighbors` | Tablodaki komşular, aynı grup ve periyot |
| `/api/v2/elements/compare` | 2–10 elementi yan yana koyar |
| `/api/v2/elements/random`, `/api/v2/compounds/random` | Filtrelere uyan rastgele bir kayıt |
| `/api/v2/search` | Element ve bileşiklerde birlikte arar, en iyi eşleşme önce gelir |
| `/api/v2/classifications` | Kategori, blok, grup, periyot ve hâl |
| `/api/v2/properties`, `/api/v2/properties/{anahtar}` | Sayısal özellikler: istatistik, sıra, gruplama; JSON veya CSV |
| `/api/v2/tools/molar-mass` | Mol kütlesi, bileşim, gram ve mol çevirisi |
| `/api/v2/tools/balance` | Denklem denkleştirme |
| `/api/v2/coverage` | Kayıt sayıları ve hangi bölümlerin boş olduğu |
| `/health`, `/health/live`, `/health/ready`, `/info` | Sağlık ve sürüm |

## Bilmen gereken kurallar

- **Arama:** `q` büyük/küçük harfe ve aksana bakmaz (`bakir` = `Bakır`). Birden çok kelimede her kelimenin kayıtta geçmesi gerekir; `/search` tam ifadeyi içeren kaydı öne alır.
- **Artı işareti:** URL’de `+` boşluk demektir. Formül ve denklemde `%2B` yaz: `equation=Fe %2B O2 -> Fe2O3`.
- **Eksik değer `null` kalır.** Hiçbir değer tahmin edilmez. Yanıttaki `provenance` bölümü değerlerin kaynağını söyler.
- **Hatalar** `application/problem+json` gövdesiyle gelir: 400 (yanlış parametre), 404 (kayıt yok), 405 (GET ve HEAD dışında yöntem), 422 (denkleştirilemeyen denklem), 429 (istemci sınırı), 503 (servis dolu). `detail` alanı ne yapılacağını yazar.
- **Önbellek:** Yanıtlar bir saat saklanabilir ve ETag taşır; `If-None-Match` ile 304 alırsın. Rastgele kayıt ve hatalar saklanmaz.
- **CORS** her siteye açıktır, yalnız okuma içindir.
- **`X-Request-Id`** gönderirsen aynı değer yanıtta ve loglarda geçer; göndermezsen servis üretir.
- **İstek sınırı** IPv4’te adres, IPv6’da `/64` ağı başınadır. `X-Forwarded-For` yalnız bağlantı özel ağdan veya aynı makineden geliyorsa dikkate alınır.

## Nasıl açılır?

Bilim profili:

```powershell
./deploy/scripts/present-local.ps1
```

Tarayıcıda http://127.0.0.1:5080 adresini aç. Tarayıcı `localhost` ve `127.0.0.1` için ayrı depolama tutar; koleksiyonu birinden diğerine taşımak için JSON olarak aktar. Bu profilde hesaplar kapalıdır, koleksiyon tarayıcıda kalır.

Yalnız API, Docker olmadan (.NET 10 SDK gerekir):

```powershell
dotnet run --project science-service -- --urls http://127.0.0.1:5080
```

Birkaç istek:

```bash
curl "http://127.0.0.1:5080/api/v2/elements/fe"
curl "http://127.0.0.1:5080/api/v2/elements?category=noble&sort=-density&fields=symbol,names.tr"
curl "http://127.0.0.1:5080/api/v2/compounds?contains=fe,o&format=csv"
curl "http://127.0.0.1:5080/api/v2/search?q=demir%20oksit"
curl "http://127.0.0.1:5080/api/v2/tools/balance?equation=Fe%2BO2-%3EFe2O3"
```

## Ayarlar

| Değişken | Varsayılan | Ne yapar |
|--|--|--|
| `Api__RequestsPerMinute` | `300` | İstemci başına dakikalık `/api` isteği; `0` istemci başına bütün sınırları kapatır. Yalnız önünde sınır koyan bir gateway varsa kapat |
| `ASPNETCORE_HTTP_PORTS` | `8080` (imajda) | Dinlenen port |
| `VITE_PUBLIC_SITE_URL` | `http://127.0.0.1:5080` | Derleme argümanı: sitenin dışarıdan görünen adresi |

## Kod nasıl bölündü?

| Yer | Sorumluluğu |
|--|--|
| `Catalog/` | Kayıtlar ve onları bulma kuralları: sorgu, filtre, sıralama, arama, istatistik. HTTP bilmez |
| `Chemistry/` | Formül, mol kütlesi ve denklem kuralları. HTTP bilmez |
| `Http/` | Sorgu dizesini nesnelere çevirir; yanıtı, başlıkları ve bağlantıları yazar; açık yanıtları sayar |
| `Controllers/` | Uç başına birkaç satır: doğrula, çağır, yanıtla |
| `ScienceData.cs` | JSON dosyalarını açılışta bir kez okur ve denetler |
| `Program.cs` | Ara katmanlar, istek sınırı, sağlık uçları, statik site |

`Catalog` veya `Chemistry` web çerçevesini kullanmaya başlarsa `ArchitectureTests.cs` kırılır. Veri salt okunur ve bellekte olduğu için burada repository, transaction veya CQRS katmanı yoktur; çözecekleri bir sorun yok.

Büyük yanıtlar bir kez UTF-8 olarak yazılır, ETag aynı baytlardan hesaplanır ve aynı adresi isteyen herkes aynı kopyayı okur.

## Aynı anda ne kadar yük taşır?

Servis 512 MB bellekle hiçbir istek sayısında ölmesin diye yükü sayar ve fazlasını hemen geri çevirir:

- Aynı anda en çok 400 istek açık olabilir; fazlası `503` ve `Retry-After: 5` alır. İstek, istemci yanıtı alana kadar açıktır. `/health` bu sayıya girmez.
- 64 KB'tan büyük yanıtlar toplam 96 MB tutabilir. Yavaş istemciler bunu doldurursa yalnız yeni büyük yanıtlar `503` alır.
- Ortalama saniyede yaklaşık 4 KB'tan yavaş okuyan istemcinin bağlantısı kesilir.
- Kapısız kurulumda bir istemcinin aynı anda 40 API yanıtı ve 100 site dosyası açık olabilir; fazlası `429` alır. Platformda bunu kapı sayar.

Ölçüm (512 MB, 1 işlemci): aynı anda istenen 400 tam element listesinin hepsi 1,3 saniyede, en çok 172 MB ile yanıtlandı. 600 istekte 400 yanıt ve 200 `503` geldi, `/health` hep çalıştı. Sayılar `Http/ServiceCapacity.cs` içindedir; konteynerin belleğini azaltırsan onları da azalt. Bütün sınırlar ve ölçümler: [servis kılavuzu](../docs/kilavuz/science.md#yapılandırma).

## Testler

```powershell
dotnet test deploy/tests/Element.Science.Tests
```

Testler Docker istemez; servisi gerçek veriyle bellekte açar. Bağlantı belleğini sınayan on test yalnız Linux'ta (ve CI'da) çalışır, Windows'ta atlanır. `OpenApiContractTests`, yayımlanan sözleşme ile çalışan servis ayrışırsa kırılır. Çalışan bir adresi denetlemek için:

```bash
SCIENCE_API_BASE=http://127.0.0.1:5080 node deploy/scripts/test-scientific-api.mjs
```

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| Konteyner hiç kalkmıyor | JSON eksik veya bozuk, 118 element yok ya da bileşik listesi boş; servis eksik veriyle açılmaz |
| Eski bileşik sayısı | İmaj, güncel `scientific-compounds.json` ile yeniden derlenmedi |
| Herkes birden 429 alıyor | Vekil sunucu `X-Forwarded-For` göndermiyor, bütün ziyaretçiler tek istemci sayılıyor |
| 503, `Too many answers at once` | 400 istek açık ya da büyük yanıtların belleği dolu. Kısa sürerse yoğunluktur; sürerse çok sayıda yavaş istemci vardır |
| Yanıt yarıda kesiliyor | İstemci saniyede 4 KB'tan yavaş okudu; `Accept-Encoding: br` ya da küçük sayfa iste |
| Formülde artı işareti kayboluyor | `+` yerine `%2B` gönder |
| 500 yanıtı | Yanıttaki `X-Request-Id` değerini loglarda ara |
| Laboratuvar var, giriş yok | Bilim profilinde beklenen durum; bu profil hesap açmaz |

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md)
