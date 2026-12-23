# API değişiklik kaydı

v2 kayıt şeması eklemeyle büyür; kırıcı değişiklik yeni sürüm ister.
Web özeti: `/developers`.

## 2026-12-23 — v2: filtreler, karşılaştırma, araçlar; düzeltilmiş veriler

Kayıt şemasından alan silinmedi. Yeni uçlar ve parametreler eklendi, bazı değerler düzeltildi.
Tam liste: `/api/v2` ve `/api/v2/openapi.json`.

- Eklendi, yeni uçlar: `/api/v2/search` (iki katalogda birlikte arama), `/api/v2/elements/compare`,
  `/elements/{id}/neighbors`, `/elements/{id}/compounds`, `/elements/random`, `/compounds/random`,
  `/api/v2/classifications`, `/api/v2/properties` ve `/properties/{key}`,
  `/api/v2/tools/molar-mass`, `/api/v2/tools/balance`, `/api/v2` (uçların listesi) ve
  `/api/v2/openapi.json`.
- Eklendi, liste parametreleri: `sort` (`-density,name`), aralıklar (`density_min`, `density_max`),
  `has`, `ids`, elementlerde `state`, bileşiklerde `contains`, `made_of`, `hazard`.
  `category`, `block`, `group` ve `period` virgülle birden çok değer alır.
- Eklendi: listeler ve `/properties/{key}` CSV verir (`format=csv`).
- Değişti: `pageSize` en çok 250 (önceden 100). Bütün katalog tek istekle alınabilir.
- Değişti: birden çok kelimelik `q` araması kelimeleri tek tek arar; kayıtta hepsi geçmelidir.
- Değişti: `/api/v2` altındaki her adres ağ geçidinden de açıktır; `/api/v2/coverage` dahil. Aşağıdaki
  17 Eylül kararının yerini alır.
- Eklendi: ağ geçidinde bir IP'nin aynı anda en çok 40 açık v2 yanıtı olabilir; fazlası `429` ve
  `Retry-After: 1` alır. Zaman başına sınır değişmedi.
- Eklendi: v2 aynı anda en çok 400 açık isteğe yanıt verir. Fazlası ya da hazırlanması 5 saniyede sıraya
  giremeyen yanıt `503` ve `Retry-After: 5` alır. Bir istek, istemci yanıtı bütünüyle alana kadar açık sayılır.
- Değişti: yanıtı saniyede ortalama 4 KB'den yavaş okuyan bağlantı kesilir. Başlıkları 8 KB'yi geçen v2 isteği
  `431` alır.
- Eklendi: `HEAD` istekleri. Yazma yöntemleri `405` ve `Allow` başlığı alır.
- Eklendi: her v2 yanıtında `X-Request-Id`. Sorun bildirirken bu değeri yaz.
- Değişti: bilinmeyen bir `…_min` / `…_max` parametresi `400` alır. Diğer bilinmeyen parametreler yok
  sayılır.
- Veri: kaynağı olan birçok boş alan dolduruldu. Hangi alanın dolu olduğunu `/api/v2/coverage` ve
  `/api/v2/properties` söyler. Kayıtlara `provenance.notes` eklendi: o kayıtta neyin neden eksik ya da
  farklı olduğunu yazar.
- Veri: önceden yalnız formülü olan 163 bileşik PubChem'den dolduruldu (yapı tanımlayıcıları, CAS, erime
  noktası, yoğunluk, çözünürlük, GHS, NFPA 704, OSHA sınırı). Eklenen alanlar: `safety.nfpa_704.sources`,
  `safety.toxicology.occupational_exposure_limits.sources`, `provenance.conversions`.
- Değişti: olmayan metin artık `null`; önceden `""` ya da `"Unknown"` olabiliyordu. PubChem'in vermediği
  `names.iupac`, `inchi`, `inchi_key`, `smiles` ve `connectivity_smiles` ile yazarı bilinmeyen fotoğrafın
  `creator` alanı `null` olabilir.
- Düzeltme: lityum (6,94), kükürt (32,06) ve bromun (79,904) atom kütlesi, hidrojenin CAS numarası
  (1333-74-0), alüminyumun erime noktası (933,473 K) ve paladyumun esneklik modülleri yanlıştı.
- Düzeltme: bazı bileşiklerin PubChem numarası başka bir maddenindi (ör. CCl₄ artık `5943`). Eski
  numarayla sorgu `404` döner; adres olarak kısa adı (`ccl4`) kullanmak güvenlidir. Yeni numaralar:
  `na2o` 73971, `caf2` 84512, `ccl4` 5943, `cro3` 14915, `sro` 73975, `caoh2` 6093208, `mgoh2` 73981,
  `feo` 449809, `cuo` 164827, `zns` 9833931, `nio` 179931, `b2o3` 11073337, `bi2o3` 14776. Bileşiklerin mol
  kütlesi elementlerin güncel atom kütlesinden hesaplanır, bu yüzden son basamak değişmiş olabilir.
- Düzeltme: bileşiğin `cas` listesinde yalnız kendi numarası kalır (suda `7732-18-5`). Başka maddelere ait GHS
  kodları ve ölçümler çıkarıldı. Boş GHS listesi "bildirilmedi" demektir, "güvenli" demek değildir.
- **Değişti: lisansı ticari kullanımı yasaklayan kaynakların ifadeleri kayıtlardan çıkarıldı** (DrugBank, HMDB,
  Haz-Map, JECFA). Yerlerine izinli kaynakların ifadeleri geçti. RSC'nin metni olan `youngs_modulus_reported`
  ve `shear_modulus_reported` artık `null`; sayısal alanlar yerindedir.
- **Koşul: kaynağı ECHA olan GHS kodları yalnız ticari olmayan amaçla, ECHA'nın adı anılarak yeniden
  kullanılabilir.** Kodlar kayıtlarda kalır. Yeni `safety.ghs.non_commercial` alanı, yalnız ECHA'nın bildirdiği
  kodları, uyarı sözcüklerini ve piktogramları sayar (110 bileşikte tehlike kodu).
- **Koşul değişti: API ve verisi yalnız ticari olmayan kullanım içindir.** Proje ticari değildir. Alanlar ve
  yanıtlar aynıdır; ayrıntı `docs/API-TERMS.md` içindedir.
- Eklendi: `provenance.sources[].license` ve `license_url`; bileşiklerde alıntılanan her kaynağı lisansı ve
  ticari kullanım bilgisiyle (`commercial_use`) sayan `provenance.quoted_sources`. Kurallar: `docs/API-TERMS.md`, "Kaynak gösterme".

v1 tarafında:

- Değişti: silinen hesabın siparişleri, sipariş bittikten ve silme duyurusu geldikten en az 10 dakika sonra silinir.
  Önceden bitmiş siparişler birkaç saniyede silinirdi; duyuru kesintiye denk gelirse bazıları kalabiliyordu.
- Değişti: ağ geçidi, bağlantıyı 2 saniyede kabul etmeyen servis için `502`, kabul edip susan servis için
  `504` döner (30 saniye, katalogda 60).
- Değişti: `POST /api/v1/desk/sell` başka bir satışta kullanılmış bir `Idempotency-Key` ile gelirse
  `409` alır. Önceden ilk satışın yanıtı dönüyordu. Aynı satışın tekrarı eskisi gibi çalışır.
- Değişti: ticker'daki 24 saatlik özet (`volume24hGrams`, en yüksek, en düşük) en çok 5 saniye eski
  olabilir.
- Değişti, webhook'lar: `price.updated` için 2 saniyeden geç gelen yanıt, `200` olsa bile başarısız sayılır;
  art arda 3 kez olursa adres 10 dakika atlanır. `order.updated` için art arda 3 kez başarısız olan adresi aynı
  anda en çok 8 olay bekler; o sırada gelen diğer olaylar o adrese gönderilmez. İlk başarılı teslim sınırı
  kaldırır. Uzun işi yanıttan sonra yap.
- Düzeltme: oturum yenilemesinin yanıtı yolda kaybolursa oturum kapanmaz. Aynı yenileme çerezi 10 saniye
  içinde yeniden gelirse `POST /api/v1/auth/session/refresh` aynı yeni çerezi bir kez daha kurar.
- Değişti: şifre değiştirmek ve sıfırlamak, oturumları ve API anahtarlarını kapattığı gibi webhook'ları da
  siler; yeniden kaydetmek gerekir. İki yanıtın `message` metni bunu söyler.
- Düzeltme: bileşik ürünleri araması (`/api/v1/compounds`) aksan ve Türkçe harf farkına bakmaz. Yalnız bir aksan
  işaretinden oluşan arama sonuç getirmez, geçersiz bir Unicode karakteri artık `500` üretmez.
- Değişti: veritabanı kısa süre cevap vermezse element listesi, istatistikler ve piyasa tablosu en çok 1 dakika
  önceki değerlerle, bileşik listesi son bilinen haliyle yanıt vermeye devam eder. Ticker'daki fiyat her zaman canlıdır.
- Değişti: veritabanına ulaşılamadığında v1 uçları en geç 5 saniyede `503` ve `Retry-After: 5` döner. Önceden 8 ile
  30 saniye bekletip `500` ya da `504` dönüyordu. Aynı isteği biraz sonra yeniden gönder.
- Değişti: `POST /api/v1/desk/sell`, fiyatı ya da bileşiği o an soramıyorsa `503` ve `Retry-After: 5` döner.
  Önceden `400` dönüyordu ve istek yanlışmış gibi görünüyordu. Bilinmeyen sembol ve bileşik yine `400` alır.
- Değişti: `POST /api/v1/orders`, fiyatı, stoğu ya da bileşiği o an soramıyorsa `503` ve `Retry-After: 5` döner; hiçbir
  şey kaydedilmez, aynı `Idempotency-Key` ile yeniden gönderilebilir. Önceden `400` dönüyor ya da stoğun katalogdaki
  kopyasına bakıyordu. Bilinmeyen sembol ve bileşik yine `400` alır.
- Değişti: ağ geçidi, bir servis kapalıyken döndüğü `502` ve `504` yanıtlarına v1'de de JSON problem gövdesi ve
  `Retry-After: 5` ekler (v2'de gövde zaten vardı, başlık yeni). Çağıran denetlenemiyorsa (Redis kapalı) anahtarlı
  uçlar `429` yerine `503` ve `Retry-After: 5` döner. `401` ile `503` gövdelerinin `title` alanı artık farklıdır.
- Değişti: olmayan bir v1 adresi (`404`), yanlış yöntem (`405`) ve oturum isteyen adreslerdeki `401` de JSON problem
  gövdesi taşır. Önceden gövdeleri boştu; durum kodları ve başlıklar aynıdır.
- Değişti: ağ geçidinin kendisi kapalıyken (örneğin yayın sırasında) gelen `502` de bir problem gövdesi ve
  `Retry-After: 5` taşır; v2'de her siteden okunabilir.
- Düzeltme: posta sunucusu maili almazsa `POST /api/v1/auth/email/send-verification` `503` döner ve hemen yeniden
  denenebilir. Önceden `500` dönüyor, iki dakika içindeki ikinci istek de mail gitmediği hâlde "gönderildi" diyordu.
- Düzeltme: `/api/v1/market/stream` bir elementin eski fiyatını yenisinden sonra göndermez.

## 2026-12-22 — ücretsiz bilimsel API

- `q` araması ad değerlerini kullanır. Dil etiketleri ve boş alanlar sonuç üretmez. Gösterim formülleri ile alt simgeler desteklenir. Örneğin `XeF₂` ve `XeF2` aynı kaydı bulur.
- `/api/v2/compounds/24547` artık OF₂ döndürür. XeF₂ için `83674` veya `xef2` kullanın. Eski sayısal eşleşmeyi önbelleğinizden silin.
- 214 kayıt 212 farklı PubChem kimliğine karşılık gelir. `hcho` ve `formaldehyde` ile `naclo` ve `naocl` çiftlerinin tüm adresleri korunur. Tekil CID sorgusu sırasıyla `hcho` ve `naclo` getirir. Laboratuvar aynı maddenin iki yazımını birlikte açar.
- Atlas ve ağ geçidi `429` yanıtında JSON problem gövdesi verir. `Retry-After` tarayıcılardan okunabilir. OpenAPI belgesi ağ geçidinin mevcut IP sınırını 10 saniyede 60 istek olarak gösterir.

## 2026-12-04 — park edilen mesajların sayısı: `GET /api/v1/status/messages`

Kırıcı değişiklik yok; yeni, herkese açık bir durum ucu.

- Eklendi: `GET /api/v1/status/messages`, servislerin bütün denemelerden sonra işleyemeyip park
  kuyruklarına (`*_failed`, `*_error`, `*_skipped`) bıraktığı mesajların toplamını döner:
  `{"status": "ok" | "parked" | "unknown", "parkedMessages": 0, "checkedAt": "…"}`. `ok` ise `200`,
  mesaj bekliyorsa (`parked`) ya da broker'a sorulamıyorsa (`unknown`) `503`. Kuyruk adlarını vermez.
  Sayı en çok 15 saniye eskidir. Çalışma süresi izleyicileri için düşünüldü.

## 2026-11-30 — web oturumu httpOnly çerezlerde; gateway erişim token'ını kendisi doğrular

Kırıcı değişiklikler var; ayrıntı ve gerekçe ADR 0009'da.

- Değişti: `POST /api/v1/auth/login` yanıtı iki httpOnly çerez kurar: `element_session` (erişim
  token'ı, 15 dakika, `Path=/api/v1`) ve `element_refresh` (yenileme token'ı,
  `Path=/api/v1/auth/session`). İkisi de `SameSite=Strict`, https'te `Secure`. Gövdedeki `token`
  hâlâ gelir ama artık **15 dakika** yaşar (önceden 120). Gövdeye `userId`, `expiresInSeconds` ve
  `sessionExpiresAt` eklendi.
- Eklendi: `POST /api/v1/auth/session/refresh` yenileme çereziyle yeni bir çerez çifti verir;
  yanıt `{"userId": "…", "expiresInSeconds": 900, "sessionExpiresAt": "…"}`. Oturum bittiyse `401`
  döner ve çerezleri siler. Her yenilemede yenileme token'ı değişir; yerine yenisi verilmiş bir
  token 10 saniye sonra yeniden gelirse oturum kapanır.
- Eklendi: `POST /api/v1/auth/session/logout` oturumu kapatır ve çerezleri siler; her zaman `204`.
- Değişti: cüzdan, sipariş ve masa uçları (`/api/v1/me/*`, `/api/v1/orders*`, `/api/v1/desk/*`)
  API anahtarının yanında oturum çerezini de kabul eder. İkisi birden gelirse anahtar geçerlidir.
  Çerezle gelen istekler hesap başına saniyede 10 istekle sınırlıdır. `Authorization: Bearer`
  bu uçlarda kabul edilmez (önceden de edilmiyordu).
- Değişti (kırıcı): GET, HEAD ve OPTIONS dışındaki bir istek başka bir siteden geliyorsa
  (`Sec-Fetch-Site`, yoksa `Origin` izinli kaynaklar listesinde değilse) ya da oturum çereziyle
  gelip ikisini de taşımıyorsa `403` alır. API anahtarıyla ve çerezsiz çağıran betikler ve
  sunucular etkilenmez.
- Değişti (kırıcı): identity-service artık oturumu kapanmış ya da `session_id` taşımayan bir
  token'ı reddeder. Bu sürümden önce verilmiş bütün token'lar çalışmaz; kullanıcılar bir kez
  yeniden giriş yapar. Şifre değişimi ve sıfırlaması hesabın bütün oturumlarını hemen kapatır.
- Web: tarayıcı deposunda token ya da API anahtarı tutulmaz; site kendine `Web Dashboard Key`
  üretmez. Eskiden üretilmiş olanlar hesap sayfasında "Eski web anahtarı" olarak işaretlenir ve
  iptal edilebilir.

## 2026-11-30 — sipariş iptali: `POST /api/v1/orders/{id}/cancel`

Kırıcı değişiklik yok; yeni bir uç ve hesap silmede bir davranış değişikliği.

- Eklendi: `POST /api/v1/orders/{id}/cancel` kargo istenmemiş bir siparişi iptal eder. Gövde
  istemez; diğer sipariş uçları gibi API anahtarı ister.
- Ne zaman: sipariş `Submitted` ya da `StockReserved` iken. Sağlıklı bir sipariş bu iki durumu bir
  saniyeden kısa sürede geçer; uç asıl olarak bir servis yanıt vermediği için bekleyen sipariş
  içindir.
- Yanıt `200`: siparişin kendisi, `status: "Failed"`. Yeni bir durum yoktur; iptal edilen sipariş
  başarısız sipariş gibi görünür. Zaten `Failed` olan sipariş için de `200` döner, yani isteği
  tekrarlamak güvenlidir ve ikinci bir iade doğurmaz.
- Yanıt `409`: sipariş `Shipping` ya da `Completed`. Gövde problem+json'dur ve
  `"reason": "ORDER_NOT_CANCELLABLE"` ile güncel `"orderStatus"` alanlarını taşır.
- Yanıt `404`: sipariş yok ya da başka bir hesabın.
- Sonrası eşzamansızdır: ayrılan stok serbest kalır, ödeme alındıysa KREDI birkaç saniye içinde
  iade edilir (defterde `refund` satırı). Hiç ödenmemiş siparişte defter satırı oluşmaz.
- Webhook: `order.updated` gövdesinde `Status: "Failed"` ve `ErrorMessage: "Cancelled by customer"`
  gelir.
- Değişti: hesap silinirken süren siparişler artık tamamlanmayı beklemez; silme duyurulduğunda
  durdurulur (`Shipping` durumundakiler de) ve kayıtları yine yaklaşık yarım saat sonra silinir.
- Web: hesap ve mağaza sayfalarındaki sipariş tablosunda, iptal edilebilen siparişlerde "İptal et"
  düğmesi var.

## 2026-11-30 — cüzdan hareket defteri: `GET /api/v1/me/ledger`

Kırıcı değişiklik yok; yeni bir uç.

- Eklendi: `GET /api/v1/me/ledger` cüzdanın KREDI hareketlerini en yeniden eskiye döner: hoş
  geldin kredisi (`grant`), alış (`buy`), iade (`refund`) ve masaya satış (`sell`). Diğer
  `/api/v1/me/*` uçları gibi API anahtarı ister.
- Yanıt: `{"entries": [{"id": "…", "kind": "buy", "deltaElx": -12.5, "symbol": "FE", "grams": 25,
  "orderId": "…", "compoundSlug": null, "createdAt": "2026-11-30T10:00:15.123456Z"}],
  "nextCursor": "…", "currency": "KREDI"}`. `deltaElx` işaretlidir: alış eksi, diğerleri artıdır;
  satırların toplamı bakiyeyi verir. Türün taşımadığı alanlar `null` gelir: `symbol` ve `grams` hoş
  geldin kredisinde, `orderId` yalnız alış ve iadede, `compoundSlug` yalnız satışta doludur.
- Sayfalama: `limit` (1 ile 100, varsayılan 50) ve `cursor`. Sonraki sayfa için yanıttaki
  `nextCursor` değerini olduğu gibi `cursor` olarak geri ver; son sayfada `null` gelir. İmleç
  opak bir metindir, içeriğine güvenme. Aralık dışı `limit` ya da geçersiz `cursor` `400` alır.
- Hiç ödenmemiş bir siparişin iptali hareket sayılmaz ve listede görünmez.
- Web: hesap sayfasında "Kredi hareketleri" bölümü bu ucu kullanır.

## 2026-11-30 — hesap silme cüzdanı, siparişleri ve kargo kayıtlarını da siler

Kırıcı değişiklik yok. İstek ve yanıt biçimi aynı.

- Değişti: `POST /api/v1/auth/delete` artık yalnız kimlik verilerini (profil, öğrenme kayıtları,
  API anahtarları, webhook'lar) değil, cüzdanı (bakiye, holdings, hareket defteri), siparişleri ve
  kargo kayıtlarını da sildirir. Yanıttaki `message` cümlesi bunu söyler.
- Zamanlama: kimlik verileri yanıtla birlikte silinmiştir. Diğer servisler birkaç saniye içinde
  siler. Silme anında süren bir sipariş varsa o sipariş tamamlanır ya da iptal olur ve kayıtları
  yaklaşık yarım saat sonra silinir.
- API anahtarı silmeyle birlikte kapanır; silinen hesabın anahtarıyla gelen her çağrı `401` alır.
- `GET /api/v1/auth/export` hâlâ yalnız kimlik servisindeki verileri içerir; `scope` alanı bunu ve
  diğer verilerin hesapla birlikte silindiğini söyler.
- Bu değişiklikten önce silinmiş hesapların cüzdan, sipariş ve kargo kayıtları kendiliğinden
  silinmez.

## 2026-11-30 — `price.updated` webhook'u artık gönderiliyor

Kırıcı değişiklik yok. `order.updated` aynı çalışır.

- Eklendi: `price.updated` olayına kayıtlı her webhook, fiyatlar değiştikçe imzalı bir POST alır
  (yaklaşık 15 saniyede bir). Olay adı zaten kabul ediliyordu ama hiç gönderilmiyordu; hesap
  sayfasındaki form artık iki olayı da seçtirir.
- Gövde: `{"ChangedAt": "2026-11-30T10:00:15Z", "Prices": [{"Symbol": "Au", "Price": 75.6}],
  "Timestamp": 1796032817}`. `Prices` önceki gönderimden beri değişen her elementin son gram
  fiyatıdır (simülatör turunda bütün elementler). Başlıklar `order.updated` ile aynıdır:
  `X-Element-Event`, `X-Element-Signature` (gövdenin HMAC-SHA256'sı), `X-Element-Delivery`.
- Teslim: adres başına tek deneme, yeniden deneme yok; kaçan gönderimi bir sonraki telafi eder.
  Art arda 3 kez başarısız olan (2xx dönmeyen ya da 4 saniyede yanıt vermeyen) adres 10 dakika
  atlanır, sonra yeniden denenir. Sipariş webhook'unun kuralları (10 sn sonra bir yeniden deneme)
  değişmedi.
- Daha önce `price.updated` ile kaydedilmiş webhook'lar da gönderim almaya başlar. İstemiyorsan
  kaydı sil.

## 2026-11-30 — canlı fiyat akışı

Kırıcı değişiklik yok. Var olan uçlar aynı çalışır.

- Eklendi: `GET /api/v1/market/stream` fiyat değişimlerini Server-Sent Events olarak gönderir
  (`text/event-stream`, API anahtarı gerekmez). Olaylar: bağlantı açılınca bir `ready`; her
  değişimde bir `prices`; 20 saniye sessizlikte bir `ping`. `prices` gövdesi:
  `{"changedAt": "2026-11-30T10:00:15Z", "prices": [{"symbol", "last", "change24hPct", "bid",
  "ask"}]}`. Alanlar `/api/v1/market/board` satırındakilerle aynıdır; stok akışta yoktur.
- Ne zaman gelir: yaklaşık 15 saniyede bir bütün elementler tek olayda, bir sipariş ya da masa
  satışından hemen sonra yalnız o element.
- Nasıl kullanılır: başlangıç durumu için panoyu bir kez oku, sonra akışı izle. Akış geçmişi
  tekrar göndermez (`Last-Event-ID` desteklenmez); bağlantı koparsa yeniden bağlan, kaçan
  değişimi en geç bir sonraki tur düzeltir. Tarayıcıda `EventSource` yeterlidir.
- Sınırlar: bir IP aynı anda en çok 20 akış açabilir (fazlası `429`); servis doluysa `503` ve
  `Retry-After: 30` döner. İki durumda da pano ve ticker uçları çalışmaya devam eder.

## 2026-11-30 — katalogdaki stok artık gerçek stok

Kırıcı değişiklik yok. Alan adları ve tipleri aynı; değerler artık doğru.

- Değişti: katalog yanıtlarındaki stok (`stockWeightGrams`, `availableStock`; element listesi ve
  ayrıntısı, `/api/v1/elements/{symbol}/ticker`, `/api/v1/market/board`, istatistikler ve
  `inStock` filtresi) stok servisindeki gerçek stoğun kopyasıdır. Önceden bu alanlar hiç
  değişmeyen bir başlangıç değeriydi ve siparişin denetlendiği stokla uyuşmuyordu. Bir
  siparişin ayırdığı ya da düştüğü gramlar katalogda normalde bir saniye içinde görünür.
- Değerler: hiç sipariş almamış bir element 100.000 g gösterir (stok servisinin varsayılanı);
  önceden element başına 500 g ile 1.000.000 g arasında sabit bir sayıydı. Stoğu sabit bir
  sayıyla karşılaştıran istemci bunu gözden geçirmeli.
- Eklendi: `GET /api/v1/stock` rafın tamamını tek istekte döner (API anahtarı gerekmez):
  `{"defaultStockGrams": 100000.0000, "items": [{"symbol", "stockGrams", "reservedGrams",
  "availableGrams", "version"}]}`. `items` yalnız stoğu en az bir kez değişmiş sembolleri
  içerir; listede olmayan sembol `defaultStockGrams` düzeyindedir. `version` sembolün stoğu
  her değiştiğinde bir artar.
- Değişmedi: `GET /api/v1/stock/{symbol}`, sipariş öncesi stok denetimi ve fiyatların alış ve
  satışa verdiği tepki. Fiyat modeli stoğa değil, katalogdaki ayrı bir piyasa derinliğine bakar.

## 2026-11-30 — tek hata biçimi kalan uçlarda

Kırıcı değişiklik yalnız kayıt (`register`) doğrulama hatasında. Durum kodları ve v2 kayıt şeması değişmedi.

- Düzeltme: 14 Kasım'da duyurulan tek hata biçimi dört yerde eksik kalmıştı. Artık oralarda da
  gövde `application/problem+json` (`title`, `status`, `detail`): cüzdan
  (`/api/v1/me/wallet`, `/api/v1/me/holdings`, `/api/v1/desk/sell`), stok
  (`/api/v1/stock/{symbol}`), kimlik uçlarında `{"message": "…"}` dönen hatalar (hesap silme,
  şifre, e-posta doğrulama, öğrenme ilerlemesi, anahtar ve webhook sınırı) ve sipariş
  servisinin 401 yanıtları.
- Uyumluluk: eski alanlar yerinde durur. Cüzdan, stok ve sipariş cümleyi `error` alanında,
  kimlik `message` alanında da gönderir; masa satışındaki `reason` değişmedi. Yalnız bu
  alanları okuyan istemcinin bir şey yapması gerekmez.
- Değişti (kırıcı): `POST /api/v1/auth/register` Identity kurallarına takılınca hata kodları
  gövdenin kökünde değil `errors` alanında gelir (`{"errors": {"DuplicateEmail": ["…"]}}`;
  önceden `{"DuplicateEmail": ["…"]}`).
- Göç: kayıt hatasını okuyan istemci kodları `errors` nesnesinden okumalı.
- Değişti: cüzdan ve stok servislerinde çerçevenin kendi ürettiği hatalar (okunamayan gövde,
  yanlış metot) da problem gövdesi döner. Önceden Spring'in
  `{timestamp, status, error, path}` gövdesiydi; bu yanıtlarda `error` alanı artık yok.

## 2026-11-14 — tek hata biçimi, masa satışı, stok takviyesi

Kırıcı değişiklik (yalnız v1 hata gövdeleri). Durum kodları ve v2 kayıt şeması değişmedi.

- Değişti (kırıcı): v1 hata gövdeleri artık her yerde `application/problem+json`
  (RFC 7807: `type`, `title`, `status`, `detail`, `instance`). Catalog, compound ve
  identity uçlarında düz metin dönen hatalar problem gövdesi oldu; cümle `detail` alanında.
- Değişti (kırıcı): kapının 401 ve 429 gövdeleri camelCase ve `instance` istek yolunun
  kendisi. Önceden alanlar PascalCase'ti (`Title`, `Status`) ve `Instance` bir
  `{"Value", "HasValue"}` nesnesiydi.
- Değişti: sipariş servisinde kalan özel biçimli gövdeler de aynı kalıpta; eski
  istemciler için mesaj `error` alanında da durur.
- Göç: hata metnini gövdenin kendisinden ya da `Title` alanından okuyan istemci
  `detail` (yoksa `title`) okumalı.
- Yeni: `POST /api/v1/desk/sell` isteğe bağlı `Idempotency-Key` (UUID) başlığını tanır.
  Aynı anahtarla tekrarlanan istek ikinci kez satmaz, ilk satışın tutarını döner;
  UUID olmayan anahtar 400 alır.
- Düzeltme: masa satışında tutar yuvarlanmamış birim fiyattan hesaplanır ve sonda bir kez
  aşağı kesilir. Önceden birim fiyat önce yuvarlanıyordu; çok ucuz ürünlerde %1,4'e kadar
  fazla ödeme çıkıyordu.
- Yeni: stok her pazartesi 04:00'te (UTC) başlangıç düzeyine tamamlanır; yalnız eksilen
  elementler yükselir. Önceden stoğu yalnız geri satışlar yeniliyordu.

## 2026-11-14 — yayın öncesi düzeltmeler

Kırıcı değişiklik yok; v2 kayıt şeması değişmedi.

- Düzeltme: 429 yanıtları artık `Retry-After` (saniye) başlığını taşır;
  kapıda ve atlas ana bilgisayarında. Belgeler bunu zaten söylüyordu.
- Düzeltme: v2 araması Türkçe `İ` ile başlayan adları buluyor
  (`?q=iyot`, `?q=indiyum`). Önceden yalnız `q=İyot` eşleşiyordu.
- Düzeltme: v1 element araması (`/api/v1/elements/search?q=`) Türkçe adları
  Türkçe harf yazmadan da bulur (`bakir`, `iyot`); v2 ile aynı katlama kuralı.
- Düzeltme: `GET /api/v1/elements/{symbol}/ticker` içindeki `volume24hGrams`
  her zaman 0 dönüyordu; artık son 24 saatin alış ve satışlarını toplar.
- Düzeltme: atlas ana bilgisayarı ters proxy arkasında hız sınırını
  ziyaretçi başına sayar (önceden herkes tek kovayı paylaşıyordu).
- Düzeltme: sipariş ucu bozuk istekte (ör. hatalı URL kaçışı) 503 yerine 4xx
  döner. `quantity` saklanan dört ondalığa yuvarlanır; `0.1 + 0.2` gibi bir
  değerle aynı `Idempotency-Key` tekrarı artık 409 değil, tekrar yanıtı alır.
  Not: HTTPS üzerinde HTTP/2 kullanan istemcide geçersiz bir URL kaçışı (ör. `%zz`)
  uygulamaya hiç ulaşmaz; kenar sunucu onu protokol hatasıyla reddeder. HTTP/1.1'de 400 döner.
- Kaldırıldı: `GET /api/v1` keşif belgesindeki `health` ve `info` bağlantıları.
  Proxy arkasında bu yollar web sunucusuna gidiyor, API'nin durumunu göstermiyordu.
- Değişti: simüle fiyatlar artık tohum fiyatının çevresinde kalır (tik başına
  küçük bir geri çekim). Önceden çapasız rastgele yürüyüştü: haftalar içinde
  fiyatlar tohumdan kopuyor, çok ucuz elementler yuvarlamada donuyordu.
- Düzeltme: `GET /api/v1/orders/stats` içindeki `totalSpent` başarısız
  (iade edilmiş) siparişleri artık saymaz.
- Belge düzeltmesi: `price.updated` webhook olayı kabul edilir ama hiç
  gönderilmez; arayüz ve belgeler artık yalnız `order.updated` sunar.

## 2026-09-17 — istemci yüzeyi

- Yeni: `web-app/public/openapi.json`, ScientificCatalog sözleşmesinin
  statik OpenAPI 3.0 çıktısı (`/openapi.json`). Swagger UI kurulmadı;
  `/docs` tezgâhı ve bu dosya yeterli.
- Yeni: `/developers` sayfası (TR gövde + EN özet) ve site haritası girişi.
- Düzeltme: hız sınırı metni artık her ana bilgisayar için doğru:
  atlas (`:5080`) dakikada 300, kapı (`:5000`) 10 saniyede 100.
  Eski metin her yerde 300/dk diyordu.
- Belgelendi: webhook olayları (`price.updated`, `order.updated`),
  imza başlıkları (`X-Element-Signature` HMAC-SHA256 + `X-Element-Event`),
  v1 sipariş arama/istatistik ve `shipments/track` uçları.
- Karar: `GET /api/v2/coverage` kapıya eklenmedi, çünkü kapsam iki odanın
  toplamıdır ve kapı toplama yapmaz. Alternatif: atlas `:5080`'deki uç veya
  liste yanıtlarındaki `info.count`. Ayrıntı: `gateway-service/README.md`.
- Düzeltme: "Web Dashboard Key" çok cihazlı kullanım sorunu giderildi. Ölü
  anahtar 401 alınca otomatik yenilenir; 20 anahtar kotası dolunca en eski pano anahtarı
  emekli edilip tek seferlik yeniden üretilir.
- Yeni: `docs/API-TERMS.md` (toplu çekme kuralı, kaynak gösterme).
- v2 kayıt şeması değişmedi.
