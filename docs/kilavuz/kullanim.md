# Kullanım kılavuzu

> Siteyi, açık bilim API'sini ve ticaret demosunu ilk kez kullanan biri için: hangi yol sana uygun, ilk istek nasıl atılır, hata gelince ne yapılır.

| Özellik | Değer |
|---|---|
| Site | http://localhost:6241 (tam platform) ya da http://127.0.0.1:5080 (yalnız atlas) |
| Bilim API'si (v2) | `http://localhost:5000/api/v2` ya da `http://127.0.0.1:5080/api/v2`; anahtar istemez |
| Ticaret demosu (v1) | `http://localhost:5000/api/v1`; hesap ve API anahtarı ister |
| Bedel ve şart | Ücretsiz; yalnız ticari olmayan kullanım, kaynak göstererek |
| Biçim | JSON; v2 listeleri istenirse CSV |

## Hangi yol sana uygun?

| Yapmak istediğin | Yol | Hesap gerekir mi? |
|---|---|---|
| Elementlere bakmak, bileşik kurmak, öğrenmek | [Site](kullanim.md#siteyi-kullanmak) | Hayır |
| Kendi programında kimya verisi kullanmak | [Bilim API'si](kullanim.md#ilk-istek-bilim-apisi) | Hayır |
| Veriyi Excel'de açmak | [CSV indirmek](kullanim.md#tablo-olarak-almak) | Hayır |
| Sanal parayla alım satım denemek | [Site](kullanim.md#siteyi-kullanmak), sonra "Mağaza" | Evet |
| Alım satımı programla yapmak | [Ticaret API'si](kullanim.md#ticaret-apisi-ilk-sipariş) | Evet |
| Fiyat ve sipariş haberi almak | [Canlı akış ve webhook](kullanim.md#canlı-fiyat-ve-bildirim) | Akış için hayır, webhook için evet |

## Başlatmak

Yalnız Docker gerekir. Repo klasöründe:

```bash
# Yalnız atlas ve bilim API'si, tek konteyner
docker compose -f docker-compose.science.yml up -d --build

# Tam platform: hesap, piyasa, sipariş, cüzdan, kargo
cp docker/.env.example docker/.env
docker compose --env-file docker/.env up -d --build
```

İlk derleme birkaç dakika sürer. Tam platformun sitesini `127.0.0.1` ile değil `localhost` ile aç; oturum çerezi yalnız öyle çalışır. Windows betikleri, ayarlar ve sorun giderme `docs/YEREL-CALISTIRMA.md` içindedir.

Bu sayfadaki komutlar bash içindir: macOS, Linux ya da Windows'ta Git Bash. PowerShell'de `curl` yerine `curl.exe` yaz.

## Siteyi kullanmak

1. **Tablo** (`/periodic`). Element adını, sembolünü ya da numarasını yaz; aksan şart değildir, `kukurt` da bulur. Bir elemente tıklayınca özeti, "Kaydı aç" deyince bütün değerleri ve kaynakları görünür. Boş değer "bilinmiyor" demektir, sıfır değil.
2. **Bileşikler** (`/compounds`). 214 kayıt; adı, formülü ya da içindeki elementle süz.
3. **Laboratuvar** (`/lab`). Elementleri tezgâha sürükle, sayılarını ayarla, "Dene"ye bas. İki hidrojen ve bir oksijen su kartını açar. Sayı tutmazsa kart açılmaz.
4. **Oyunlar**. `/lab/formula` adı verilen maddenin atom sayılarını sorar, `/lab/detective` ipuçlarından elementi buldurur.
5. **Defter** (`/collection`). Keşiflerin ve öğrenme rotaların burada durur. Hesap açmadıysan kayıt yalnız bu tarayıcıdadır: tarayıcı verisini silmeden önce JSON dosyasını indir.
6. **Hesap** (yalnız tam platformda). Kayıt olunca defterin cihazlar arasında eşitlenir ve cüzdanına 10.000 KREDI yüklenir. KREDI gerçek para değildir, gerçek teslimat da yoktur.
7. **Mağaza** (`/shop`). Element ya da bileşik seç, gramı yaz, satın al. Sipariş birkaç saniyede stok, ödeme ve kargo adımlarından geçer. Aldığını hesap sayfasından geri satabilirsin.

Sitede on dakikalık bir tur `/nasil` sayfasında, terimler `/sozluk` sayfasındadır.

## İlk istek: bilim API'si

```bash
curl 'http://localhost:5000/api/v2/elements/fe?fields=symbol,names.tr,atomic_properties.atomic_mass'
```

```json
{"symbol":"Fe","names":{"tr":"Demir"},"atomic_properties":{"atomic_mass":55.845}}
```

Aynı istek JavaScript ile. API her siteden okunabilir, yani bu kod tarayıcıda da çalışır:

```js
const api = "http://localhost:5000/api/v2";
const answer = await fetch(`${api}/elements/fe?fields=symbol,names.tr,atomic_properties.atomic_mass`);
if (!answer.ok) throw new Error((await answer.json()).detail);
const iron = await answer.json();
console.log(iron.names.tr, iron.atomic_properties.atomic_mass); // Demir 55.845
```

Kaydı `fe`, `26` ya da `fe-26` ile isteyebilirsin. Yalnız atlası açtıysan adres `http://127.0.0.1:5080/api/v2` olur; gerisi aynıdır.

## İstediğin kadarını almak

| Parametre | Ne yapar | Örnek |
|---|---|---|
| `fields` | Yalnız yazdığın alanlar gelir | `fields=symbol,names.tr` |
| `view` | `summary` kısa, `full` bütün kayıt. Tek kayıtta varsayılan `full`, listede `summary` | `view=full` |
| `page`, `pageSize` | Sayfa; en çok 250 kayıt | `pageSize=250` |
| `sort` | Alana göre sıra; başına `-` konursa büyükten küçüğe | `sort=-melting_point` |
| `q` | Ad, sembol ya da formülde arar | `q=demir` |
| `…_min`, `…_max` | Sayısal aralık | `density_min=20` |

Yazımı yanlış bir süzgeç adı hata vermez, yok sayılır: `search=demir` bütün listeyi döner, doğrusu `q=demir`. Sonuç beklediğinden kalabalıksa önce parametrenin adına bak. Süzgeçlere yazılabilecek değerleri `/api/v2/classifications` sayar.

## Sık kullanılan istekler

| İhtiyaç | Yol |
|---|---|
| Soy gazlar | `/api/v2/elements?category=noble&fields=symbol,names.tr` |
| Dördüncü periyodun d bloğu, erime noktasına göre | `/api/v2/elements?period=4&block=d&sort=-melting_point&fields=symbol` |
| İçinde demir ve oksijen olan bileşikler | `/api/v2/compounds?contains=fe,o&fields=slug,names.tr` |
| Element ve bileşikte birlikte arama | `/api/v2/search?q=su` |
| Üç metali karşılaştırma | `/api/v2/elements/compare?ids=fe,cu,al&properties=density,melting_point` |
| 25 gram göztaşının kaç mol olduğu | `/api/v2/tools/molar-mass?formula=CuSO4.5H2O&mass_g=25` |
| Denklem denkleştirme | `/api/v2/tools/balance?equation=Fe%2BO2-%3EFe2O3` |

Denklemde `+` ve `>` adres satırında kodlanır. `curl` bunu senin için yapar:

```bash
curl -G http://localhost:5000/api/v2/tools/balance --data-urlencode 'equation=Fe + O2 -> Fe2O3'
```

İstekleri yazmadan denemek için sitedeki `/developers` sayfasında bir sorgu kurucu vardır. Bütün uçlar ve parametreler `/docs` sayfasındadır.

## Tablo olarak almak

```bash
curl -o elementler.csv 'http://localhost:5000/api/v2/elements?format=csv&pageSize=250'
```

Dosya UTF-8'dir. Excel'de Veri → Metinden/CSV'den yoluyla aç; çift tıklarsan Türkçe harfler bozuk görünebilir.

## Aynı şeyi iki kez indirmemek

Yanıt bir saat geçerlidir. Bir saatten sonra yeniden sorarken ilk yanıttaki `ETag` değerini `If-None-Match` başlığıyla gönder; kayıt değişmediyse gövdesiz `304` gelir. `curl` bunu senin için yapar: ilk çalıştırma dosyayı indirir, sonrakiler yalnız değişmişse yeniden indirir.

```bash
curl --etag-compare fe.etag --etag-save fe.etag -o fe.json -w '%{http_code}\n' http://localhost:5000/api/v2/elements/fe
```

Bütün katalog tek istektir (`pageSize=250`). Kayıtları tek tek dolaşma.

## Ticaret API'si: ilk sipariş

Bu bölüm yalnız tam platformda çalışır.

**1. Anahtar al.** Sitede kayıt ol, hesap sayfasındaki "Geliştirici erişimi" bölümünden bir API anahtarı oluştur ve kopyala. Anahtar bir kez gösterilir. Onu parola gibi sakla: tarayıcıda çalışan koda ya da repoya yazma.

**2. Bakiyene bak.**

```bash
export ELEMENT_KEY='ele_live_…'
curl http://localhost:5000/api/v1/me/wallet -H "X-API-Key: $ELEMENT_KEY"
```

```json
{"balanceElx":10000.0000,"updatedAt":"2026-12-23T07:54:59.894797Z","currency":"KREDI"}
```

**3. Fiyata bak.** `ask` alış, `bid` satış fiyatıdır; ikisi de gram başınadır ve herkese açıktır.

```bash
curl http://localhost:5000/api/v1/elements/au/ticker
```

**4. Sipariş ver.** `Idempotency-Key` her alışveriş için bir kez ürettiğin bir UUID'dir. Yanıt yolda kaybolursa aynı anahtarla yeniden gönder: ikinci sipariş açılmaz, ilk siparişin kendisi döner.

```bash
export ORDER_ID=$(node -p 'crypto.randomUUID()')   # Node yoksa: uuidgen
curl -X POST http://localhost:5000/api/v1/orders \
  -H "X-API-Key: $ELEMENT_KEY" -H "Idempotency-Key: $ORDER_ID" \
  -H 'Content-Type: application/json' \
  -d '{"elementSymbol":"Au","quantity":1}'
```

Yanıt `202`'dir: sipariş alındı, işleniyor demektir. Tutar o anda sabitlenir (`totalPrice`). Bileşik almak için gövdeye `"compoundSlug"` ekle, örneğin `{"elementSymbol":"Na","quantity":10,"compoundSlug":"nacl"}`.

**5. Sonucunu sor.** Sipariş numarası gönderdiğin UUID'dir.

```bash
curl http://localhost:5000/api/v1/orders/$ORDER_ID -H "X-API-Key: $ELEMENT_KEY"
```

| `status` | Anlamı |
|---|---|
| `Submitted` | Alındı, stok ayrılıyor |
| `StockReserved` | Stok ayrıldı, ödeme alınıyor |
| `Shipping` | Ödendi, kargo kaydı açılıyor |
| `Completed` | Bitti; `trackingNumber` dolu, gramlar varlıklarında |
| `Failed` | Olmadı ya da iptal edildi; çekilen tutar iade edilir |

Sipariş genelde birkaç saniyede biter. Saniyede bir sormak yeterlidir. Her sipariş en geç birkaç dakikada `Completed` ya da `Failed` olur.

**6. Vazgeç ya da geri sat.**

```bash
# Kargodan önce iptal; geç kaldıysan 409 döner
curl -X POST http://localhost:5000/api/v1/orders/$ORDER_ID/cancel -H "X-API-Key: $ELEMENT_KEY"

# Elindeki gramı geri sat
curl -X POST http://localhost:5000/api/v1/desk/sell \
  -H "X-API-Key: $ELEMENT_KEY" -H "Idempotency-Key: $(node -p 'crypto.randomUUID()')" \
  -H 'Content-Type: application/json' -d '{"symbol":"Au","grams":1}'
```

| Uç | Ne döner |
|---|---|
| `GET /api/v1/me/holdings` | Sahip olduğun gramlar |
| `GET /api/v1/me/ledger` | Bütün KREDI hareketleri, en yenisi üstte; `nextCursor` ile devam eder |
| `GET /api/v1/orders` | Siparişlerin |
| `GET /api/v1/market/board` | Bütün elementlerin fiyatı |
| `GET /api/v1/stock/au` | Satılabilir gram |

Bir sipariş en çok 50.000 KREDI tutabilir ve bir gramın on binde birine kadar bölünür.

## Canlı fiyat ve bildirim

**Canlı akış** açık kalan tek bir HTTP yanıtıdır (Server-Sent Events). Hesap istemez, yaklaşık 15 saniyede bir yalnız değişen fiyatları yollar. Önce gözünle gör:

```bash
curl -N http://localhost:5000/api/v1/market/stream
```

Node ile okumak:

```js
const stream = await fetch("http://localhost:5000/api/v1/market/stream");
let rest = "";
for await (const text of stream.body.pipeThrough(new TextDecoderStream())) {
  const events = (rest + text).split("\n\n");
  rest = events.pop(); // yarım kalan olay bir sonraki parçayla tamamlanır
  for (const event of events.filter((event) => event.startsWith("event: prices"))) {
    const { prices } = JSON.parse(event.match(/^data: (.*)$/m)[1]);
    for (const { symbol, last } of prices) console.log(symbol, last);
  }
}
```

Döngü bitiyorsa bağlantı kopmuştur: 5 saniye bekle ve yeniden bağlan. Adres başına en çok 20 akış açılabilir. v1 uçları tarayıcıda yalnız sitenin kendi sayfalarından okunur; başka bir sitedeki sayfa izin alamaz, veriyi kendi sunucun üzerinden ver.

**Webhook** tersidir: platform senin sunucuna istek atar. Adresi hesap sayfasından kaydedersin ve orada bir gizli anahtar belirlersin. Adres herkese açık bir `https://` sunucusu olmalıdır; `localhost` ve iç ağ kabul edilmez.

| Olay | Ne zaman gelir |
|---|---|
| `order.updated` | Siparişinin durumu değişince |
| `price.updated` | Fiyatlar değişince |

Gelen isteğin gerçekten platformdan geldiğini imzasından anlarsın. İmza, gövdenin gizli anahtarınla alınmış HMAC-SHA256 özetidir:

```js
import { createHmac, timingSafeEqual } from "node:crypto";

/** `rawBody` isteğin değiştirilmemiş gövdesidir; JSON'a çevirip yeniden yazma. */
export function isFromElementApi(rawBody, signature, secret) {
  const expected = createHmac("sha256", secret).update(rawBody).digest("hex");
  return signature?.length === expected.length && timingSafeEqual(Buffer.from(signature), Buffer.from(expected));
}
```

İmza `X-Element-Signature`, olayın adı `X-Element-Event`, teslimat numarası `X-Element-Delivery` başlığındadır. Aynı bildirim iki kez gelebilir: işlediğin teslimat numaralarını sakla, ikincisini atla. Sunucun cevap vermezse sipariş bildirimi bir kez daha denenir, fiyat bildirimi denenmez. Bu yüzden bildirim bir haberdir, kaynak değildir; emin olmak için siparişi sor.

## Hata gelince

Hatalar JSON'dur ve `detail` alanı ne yapacağını yazar.

| Kod | Anlamı | Ne yapmalı |
|---|---|---|
| `400` | İstek yanlış | `detail`'i oku, düzelt. Aynısını yeniden gönderme |
| `401` | Kimlik yok, anahtar yanlış ya da iptal edilmiş | Anahtarı ve `X-API-Key` başlığını denetle |
| `402` | KREDI yetmiyor | Tutarı küçült ya da bir şey sat |
| `404` | Kayıt yok ya da senin değil | Kimliği `/api/v2/search` ile ara |
| `409` | Durum uygun değil: stok yetmez, sipariş kargoda, UUID başka siparişte kullanıldı | `detail` ve `reason` hangisi olduğunu söyler |
| `429` | Çok hızlısın | `Retry-After` kadar saniye bekle |
| `502`, `503`, `504` | Bir parça şu an cevap veremiyor | `Retry-After` kadar, yoksa birkaç saniye bekle ve yeniden dene |

Yeniden denerken siparişte ve satışta aynı `Idempotency-Key`'i kullan. Böylece ilk istek aslında ulaşmışsa iki kez alıp satmazsın. Destek istersen yanıttaki `X-Request-Id` değerini ekle; o istek günlüklerde bununla bulunur.

## Sınırlar

| Nerede | Sınır |
|---|---|
| Bağımsız atlas | Adres başına dakikada 300 istek |
| Tam platform | Adres başına 10 saniyede 60 istek |
| API anahtarı | Saniyede en çok 10 istek; kalan hak `X-RateLimit-Remaining` başlığında |
| Kayıt ve şifre postası | Adres başına dakikada 5 |
| Giriş | 5 yanlış şifreden sonra hesap 15 dakika kilitlenir |

## Veriyi kullanırken

Ders, araştırma, kişisel proje ve ücretsiz araçlar serbesttir. Satılan bir üründe ya da gelir getiren bir hizmette kullanma. Göründüğü yere "Veri: ElementAPI" yaz ve projeye bağlantı ver; fotoğraf ve alıntıların kendi kaynak satırını koru. Şartların tamamı `docs/API-TERMS.md` içindedir.

Güvenlik bilgileri (GHS kodları, tehlike cümleleri) ders içindir. Gerçek bir laboratuvarda maddenin kendi güvenlik formuna bak.

## Sık sorulanlar

**Bir değer neden `null`?** Güvenilir bir kaynakta bulunmadığı için. Sıfır ya da tahmin yazılmaz.

**Fiyatlar gerçek mi?** Hayır. Piyasa bir benzetimdir ve gerçek metal fiyatlarıyla ilgisi yoktur.

**v1 ile v2 farkı ne?** v2 bilimsel veridir, herkese açıktır ve yalnız okunur. v1 ticaret demosudur, hesap ister. Aynı elementin bilimsel kaydı için her zaman v2'yi kullan.

**Verilerimi nasıl silerim?** Ayarlar sayfasından. Hesapla birlikte cüzdan, siparişler ve kargo kayıtları da silinir; geri alınamaz.

**Bir şey çalışmıyor, nereden bakayım?** `http://localhost:5000/health` kapıyı, `/api/v1/status/messages` işlenemeyen mesajları gösterir. Yerelde ilk bakılacak yer `docker compose --env-file docker/.env ps` çıktısıdır. Sistemin içi [mimari kılavuzunda](mimari.md) anlatılır.
