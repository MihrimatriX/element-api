# Açık işler ve sınırlar — 23 Aralık 2026

Sıradaki ürün işleri [yol haritasında](../PRODUCT-ROADMAP.md), yayın adımları [kontrol listesinde](../DEPLOY-CHECKLIST.md). Burada yalnız bilinmesi gereken riskler ve bilinçli sınırlar durur.

## Yayın öncesi

- **Büyük değişiklik henüz yayınlanmadı.** Bilim API'si science-service'e taşındı, her servisin kuralları sıkılaştı ve her veritabanına ek bir migration geldi. Yayın sırası: [kontrol listesi](../DEPLOY-CHECKLIST.md#one-time-science-service-owns-v2-and-the-services-got-stricter).
- **DNS ve TLS** operatör işidir. Durumu `deploy/scripts/probe-dns.ps1` gösterir; adımlar [ops/DNS-TLS.md](../ops/DNS-TLS.md).
- **Turnstile** anahtarları boşsa captcha kapalıdır. Bot kayıtlarına karşı asıl engel odur: [ops/TURNSTILE.md](../ops/TURNSTILE.md).
- **E-posta kapalı.** Şifresini unutan kullanıcı hesabına dönemez; arayüz bunu söyler.
- **Eski demo şifresi** git geçmişindedir (`register_payload.json`, dosya silindi). Gerçek bir sunucuda kullanıldıysa değiştir.
- **`CI result`** kontrolü GitHub'da zorunlu kılınmadıkça kırmızı bir pull request birleştirilebilir.

## Bilinen zayıf noktalar

- Bütün servisler arası çağrılar tek ortak anahtarla (`INTERNAL_API_KEY`) korunur. Biri sızarsa hepsi değişmelidir: [ops/INTERNAL-API-KEY.md](../ops/INTERNAL-API-KEY.md).
- httpOnly çerez token çalınmasını önler; sayfaya sızan kötü kod açık sayfada kullanıcı adına istek atabilir: [AUTH-XSS.md](../runbooks/AUTH-XSS.md).
- Bir servisin ikinci kopyası Postgres'te kendi bağlantı payını ister. Toplam 100 bağlantı paylaştırılmıştır (`docker-compose.yml`, `postgres` girdisinin üstü).
- Webhook teslimat geçmişi yoktur. Başarısız sipariş bildirimi bir kez yeniden denenir, fiyat bildirimi denenmez.
- Yanıtı hiç okumayan yaklaşık 1.000 bağlantı Caddy'nin 512 MB belleğini doldurur ve Caddy yeniden başlar. Çok sayıda adresten gelen saldırıya karşı Cloudflare gerekir: [PUBLIC-HOST.md](../PUBLIC-HOST.md).
- Gateway portu (5000) ve science-service portu sunucuda dışarıya açılmamalıdır; bağlantı sınırları önlerinde Caddy olduğunu varsayar. İki yığın da onları açmaz: yerelde bütün portlar `127.0.0.1`'dedir, public yığında yalnız Caddy açıktır.
- Site tek sayfalık uygulamadır. JavaScript çalıştırmayan tarayıcı botları derin sayfalarda `index.html`'deki genel başlığı görür.
- Türkçe açıklamalar bir uzman tarafından bütünüyle incelenmedi.

## Bilinçli sınırlar (düzeltme değil)

- İzleme yığını yok; `/metrics` ve `/health-ui` 404 döner (ADR 0001). İsteği `X-Request-Id` ile izle.
- wallet ve inventory Java'da kalır (ADR 0002).
- `*Elx` alan adları kalır; değerler KREDI'dir ([liste](../../README.md#api-sözleşmesinde-bilerek-eski-kalan-adlar)).
- Element fotoğraflarının bir kısmı bilerek boştur; lisansı ya da konusu uygun olmayan görselle doldurulmaz ([envanter](../ELEMENT-MEDIA-INVENTORY.md)).
- Bilimsel kayıtta kaynağı olmayan değer `null` kalır.
