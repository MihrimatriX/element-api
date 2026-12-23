# API kullanım şartları (v2 bilimsel + v1 simülasyon)

Kısa tüketici metni; repo lisansının yerini tutmaz. Web özeti: `/developers`.

## Açık olan

- `GET /api/v2/**` ücretsiz ve herkese açıktır. Hesap ve API anahtarı gerekmez.
- **Yalnız ticari olmayan kullanım içindir.** Proje ticari değildir; satılan bir üründe ya da gelir getiren bir
  hizmette kullanma. Ders, araştırma, kişisel proje ve ücretsiz araçlar serbesttir. Kodun kendisi MIT lisanslıdır,
  bu şart API'yi ve verisini bağlar.

## Hız sınırları (ana bilgisayara göre)

- Bağımsız atlas (`:5080`): IP başına dakikada 300.
- Kapı (`:5000`, tam platform / public Caddy arkasında):
  - kayıt, şifre sıfırlama isteği ve doğrulama e-postası (`POST`): IP başına toplam 5 / dk
  - diğer `POST /api/v1/auth/*`: IP başına 15 / dk (identity: 5 hatalı girişten sonra 15 dk kilit)
  - kalan istekler: IP başına 60 / 10 sn
  - `/api/v2`: aynı anda IP başına en çok 40 açık yanıt
- Anahtarlı v1 uçları: anahtar başına saniyede 1 ile 10 arası (anahtar kaydındaki değer;
  yanıt başlıkları `X-RateLimit-Limit` / `X-RateLimit-Remaining`).
- v2 isteklerinde 429 alınca `Retry-After` başlığındaki saniye kadar bekle. Tarayıcılar bu başlığı ve `ETag` değerini okuyabilir.
- Stock Caddy imajında `rate_limit` eklentisi yok; kenar sınırı gateway'de uygulanır, Caddy security header'ları ekler.
- Kayıt/giriş: isteğe bağlı Turnstile (`CAPTCHA_SECRET_KEY`); boşsa kapalı.

## Toplu çekme kuralı

1. Bütün listeyi tek istekle al: `pageSize=250`. Kayıtları tek tek dolaşma.
2. ETag gönder (`If-None-Match`), 304'ü normal karşıla.
3. Başarılı yanıtı en az 1 saat önbelleğe al (`max-age=3600`).
4. Paralel istek sağanağı yapma. Kayıt sayısını ve verinin tarihini `/api/v2/coverage` söyler.

## Kaynak gösterme

- Uygulamada, sayfada veya çıktı veride görünür şekilde "Veri: ElementAPI"
  yaz ve `https://github.com/MihrimatriX/element-api` bağlantısını ver.
- Türkçe editoryal cümleleri alıntılarken aynı kaynak satırı şart.
- Fotoğraf ve yapı görselleri kendi lisansını taşır; görselin yanındaki
  üretici/lisans satırını koru.
- Bilimsel veriler ve alıntılar başka kaynaklardandır. Bir kaydı gösterirken kaynağını da göster: her
  alıntının `source` ve `source_url` alanları yanındadır; lisanslar kaydın `provenance.quoted_sources`
  (alıntılar) ve `provenance.sources` (öteki veriler) alanlarındadır.

### Kaynakların istedikleri

Ticari olmamak kaynak göstermeyi kaldırmaz: aşağıdaki koşullar her kullanımda geçerlidir. Lisansı ticari kullanımı
yasaklayan kaynağın ifadesi yine de kayıtlara alınmaz, en çok bağlantısı verilir; böylece alıntılar başka bir yere
taşındığında da serbest kalır. Tek istisna aşağıdaki ECHA kodlarıdır.

| Kaynak | Lisans | Senden istediği |
| --- | --- | --- |
| HSDB (ABD Ulusal Tıp Kütüphanesi) | kamu malı | "Source: National Library of Medicine" |
| PubChem, OSHA, PAC (ABD Enerji Bakanlığı) | kamu malı | Kurumu kaynak göster |
| NIOSH / CDC | kamu malı | Kurumu yaz, onayladığını ima etme, anlamı değiştirme; içerik kurumun sitesinde ücretsizdir |
| ICSC kartları | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), © ILO and WHO | Ad, bağlantı, lisans, değişiklik notu |
| HCIS (Safe Work Australia) | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), © Commonwealth of Australia | Ad, bağlantı, lisans, değişiklik notu |
| UniProt | [CC BY 4.0](https://www.uniprot.org/help/license) | Ad, bağlantı, lisans, değişiklik notu |
| ChEMBL (sekiz bileşiğin ayrışma sabitleri) | [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/) | Yukarıdakiler; alıntıyı değiştirirsen aynı lisansla paylaş |
| ECHA (GHS kodları) | [ECHA yasal uyarısı](https://echa.europa.eu/legal-notice) | Yalnız ticari olmayan kullanım; ECHA'yı kaynak göster |
| NITE-CMC (Japonya) | [NITE-CHRIP koşulları](https://www.chem-info.nite.go.jp/en/chem/chrip/chrip_search/html/condUse.html) | Kaynak göster, düzenlendiğini yaz |
| AB tüzükleri (1272/2008, 231/2012, 872/2012) | [EUR-Lex yeniden kullanım kuralı](https://eur-lex.europa.eu/content/legal-notice/legal-notice.html) | Kaynak göster |
| CAMEO Chemicals (NOAA) | [kendi koşulları](https://cameochemicals.noaa.gov/help/reference/terms_and_conditions.htm) | Kaynak göster |
| NIST izotop verisi | [NIST veri lisansı](https://www.nist.gov/open/license) | NIST'i yaz, değişikliği belirt |
| CIAAW (Li, S, Br atom ağırlığı) | [© CIAAW/IUPAC, 2007-2026](https://www.ciaaw.org/impressum.htm) | Kaynağı, © satırını ve yılı yaz |
| mendeleev | MIT, Copyright (c) 2015 Lukasz Mentel | Bu telif satırını koru |
| pymatgen-core | MIT, Copyright (c) 2011-2012 MIT & The Regents of the University of California, through Lawrence Berkeley National Laboratory | Bu telif satırını koru |
| chemicals | MIT, Copyright (C) 2016-2021 Caleb Bell | Bu telif satırını koru |
| Crystallography Open Database, Wikidata | CC0 | Zorunlu bir koşul yok |

**Yaptığımız değişiklikler.** Alıntılarda boşluklar düzeltilir, çıplak sayının önüne adı yazılır, alan başına en
çok dört alıntı kalır, GHS kodları tehlike cümlelerinden ayrılır ve kaynakların kodları birleştirilir
(`measurement_policy`). Sayılarda birim dönüşümleri `provenance.conversions` içindedir. Kaynak kurumlar bu
projeyi onaylamaz. RSC'den yalnız sayısal değerler alınır, metni alınmaz.

Üç derlemenin MIT metni, telif satırı dışında, depodaki `LICENSE` dosyasıyla aynıdır.

### ECHA'nın GHS kodları

Bazı maddelerin tehlikesini yalnız Avrupa Kimyasallar Ajansı (ECHA) bildirir; UO₂ ve SO₃ bunlardandır. Bu
yüzden kodları kayıtlarda durur. ECHA verisinin yeniden kullanımına yalnız ticari olmayan amaçla ve kaynağı
gösterilerek izin verir.

- **Nasıl tanınır:** `safety.ghs.sources` içinde "European Chemicals Agency (ECHA)" varsa kodların bir kısmı
  ya da tamamı ECHA'dandır. `provenance.quoted_sources` onu `"commercial_use": "no"` ile gösterir.
- **Hangi kod:** `safety.ghs.non_commercial`, yalnız ECHA'nın bildirdiği tehlike ve önlem kodlarını, uyarı
  sözcüklerini ve piktogramları sayar. Listelerde kalan öteki kodları en az bir serbest kaynak da bildirir.
- **Kodları gösterirken** ECHA'yı kaynak yaz. Bir kodu göstermiyorsan yerine "tehlike yok" yazma; maddenin ECHA
  sayfasına bağlantı ver (`safety.ghs.sources[].source_url`).

## Yasak

- API'yi ya da verisini ticari amaçla kullanmak.
- Sınırı delmek için IP/anahtar döndürmek, servisi kilitlemek.
- API anahtarını istemci kodunda, herkese açık depoda veya URL'de paylaşmak.
- v1 cüzdan/sipariş simülasyonunu gerçek para, yatırım veya teslimat gibi sunmak
  (para birimi KREDI; `*Elx` alan adları tarihsel uyumluluktur).
- `null` alanları sıfır gibi doldurup "ölçüm" diye sunmak.

## Değişiklik politikası

- v2 kayıt şeması eklemeyle büyür; alan silme veya anlam değiştirme yeni
  sürüm ister. Kırıcı değişiklikler `docs/API-CHANGELOG.md`'de duyurulur.
- SLA yok; kesinti ve veri düzeltmesi önceden haber verilmeden yapılabilir.

## English summary

This is a non-commercial project: v2 reads are free for non-commercial use only (the code itself is MIT). Name
ECHA when you show GHS codes that come from it: `safety.ghs.sources` names it, and
`safety.ghs.non_commercial` lists the codes that only ECHA reports. No key or registration required. Respect per-host rate limits (300/min atlas `:5080`,
gateway: register and mail requests 5/min, other auth POST 15/min, else 60/10s), fetch a
whole list in one request (`pageSize=250`), honor ETag/304, cache one hour, attribute visibly ("Data: ElementAPI" + repo link),
keep image licenses, pass on the credit and licence of every quoted source (`source`/`source_url` next to
each statement, licences in `provenance.quoted_sources` and `provenance.sources`; ChEMBL statements are
share-alike), never expose API keys, never present v1 KREDI simulation as
real money. Null means "not in this snapshot", not zero. An empty GHS list does not mean that a
substance is safe.
