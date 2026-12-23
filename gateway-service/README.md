# Kapı (`gateway-service`)

gateway-service dışarıdan gelen bütün isteklerin girdiği tek adrestir. Element verisi tutmaz; her isteği yoluna bakarak ilgili servise iletir.

Tarayıcı, dokümantasyon sayfasındaki deneme alanı ve API anahtarlı istemciler http://localhost:5000 adresine bağlanır.

| | |
|--|--|
| **Port** | `5000` (konteyner içi 8080) |
| **Teknoloji** | .NET 10, **YARP** |
| **Veritabanı** | Yok. Redis: API anahtarı ve oturumlu hesap başına saniyelik hız sayacı, hatırlanan anahtarlar, kapanan oturum işaretleri |
| **Komşular** | Tüm HTTP servisleri (YARP) · identity (anahtar doğrulama, ortak JWT sırrı) · Redis |

## Bu kutu ne yapar?

İsteğin yoluna bakar ve onu doğru kümeye (cluster) yollar:

- `/api/v2/**` (elementler, bileşikler, `coverage`, `tools`, `openapi.json`) → science
- `/api/v1/elements`, `/market`, `/categories`, `/statistics` → catalog
- `/api/v1/compounds` → compound
- `/api/v1/auth/login` → identity
- `/api/v1/me/**`, `/desk/**` → wallet
- `/api/v1/stock/**` → inventory
- `/api/v1/orders` → order (API anahtarı ya da oturum şart)

`X-API-Key` başlığını da doğrular. Doğruladığı anahtarı Redis'te 30 saniye hatırlar ve bu sürede identity’ye sormaz. identity bir anahtarı iptal ettiği anda aynı kaydı işaretler, bu yüzden iptal edilen anahtar yine bir sonraki istekte reddedilir (ADR 0007).

Web sitesi anahtar kullanmaz; oturumu iki httpOnly çerezdedir (ADR 0009). Kapı `element_session` çerezindeki 15 dakikalık JWT'yi identity ile paylaştığı `JwtSettings:Secret` ile kendisi doğrular ve korumalı rotalarda API anahtarı yerine kabul eder (hesap başına 10 istek/sn). identity çıkışta, şifre değişince ve hesap silinince Redis'e `session:<id> = ended` yazar; kapı o token'ı süresi dolmadan da reddeder. identity rotalarına çerezi `Authorization: Bearer` olarak iletir, diğer servislere `Cookie` ve `Authorization` başlıklarını hiç göndermez. `X-API-Key` hiçbir servise gitmez; arka servis çağıranı kapının eklediği `X-User-Id`'den bilir.

Çerezli oturum CSRF'e karşı `SameSite=Strict` ve `CrossOriginGuardMiddleware` ile korunur: GET dışındaki istek `Sec-Fetch-Site`'a ya da `Origin`'e göre başka bir siteden geliyorsa (ya da çerezle gelip ikisini de taşımıyorsa) `403` alır. API anahtarlı, çerezsiz betikler etkilenmez.

IP başına hız sınırları: kayıt, şifre sıfırlama ve doğrulama e-postası için 5/dk, diğer auth POST istekleri için 15/dk, geri kalan istekler için (oturum yenileme ve çıkış dahil) 60 / 10 sn (ayrıntı `RateLimitPolicy`). Canlı fiyat akışı (`GET /api/v1/market/stream`) açık kaldığı sürece ayrıca sayılır: IP başına aynı anda en çok 20 akış, fazlası `429`. Bilimsel API'nin (`/api/v2/**`) yanıtları da açıkken sayılır: IP başına en çok 40, fazlası `429` ve `Retry-After: 1`; böylece yanıtı çok yavaş okuyan bir istemci science-service'in belleğini dolduramaz. Anahtarlı uçlarda ayrıca Redis üzerinden TPS sınırı uygulanır. Sınırı aşan istek 429 alır. IPv6'da sınır `/64` ağına uygulanır. Captcha (Turnstile) identity’de çalışır. Caddy’de stock `rate_limit` yok; Caddy security headers ekler ve body boyutunu 1MB ile sınırlar.

Bilimsel uçlar (GET ve HEAD) herkese ve her siteye açıktır. Tarayıcıdaki betik `ETag`, `Retry-After`, `Link`, `X-Total-Count` ve `X-Request-Id` başlıklarını okuyabilir. HEAD isteği sınıra sayılır, CORS ön isteği sayılmaz. İstek satırı en çok 8 KB olabilir.

Bir arka servis yoksa kapı 2 saniyede `502` döner. İsteği alıp susan servis 30 saniye (catalog 60 saniye) sonra `504` olur. İkisi de `Retry-After: 5` ile gelir. Redis yoksa korumalı uçlar hemen `503` alır, açık uçlar çalışmaya devam eder. Duran bir bağlantı en çok birkaç yüz KB tutar (soket tamponları 64 KB) ve kapı aynı anda en çok 3000 bağlantı kabul eder.

## Kod nerede?

| Klasör | Ne var |
|---|---|
| `Callers/` | "Bu isteği kim gönderiyor, geçebilir mi?" kuralları. Redis, HTTP ve ASP.NET tanımaz. |
| `Adapters/` | Kuralların kullandığı Redis, identity ve JWT bağdaştırıcıları. |
| `Middleware/` | HTTP çevirisi: başlık temizliği, durum kodları, başka site denetimi. |
| kök | `Program.cs` (hattın sırası), `RateLimitPolicy`, `ClientIp`, `UpstreamConnection`, `appsettings.json` (rotalar). |

Ayrıntılı anlatım, tasarım ilkeleri ve sınırlar: [docs/kilavuz/gateway.md](../docs/kilavuz/gateway.md).

## Ne yapmaz?

Ödeme ve kargo işlemlerine HTTP yolu açmaz. Bunlar yalnız kuyruk üzerinden yürür (wallet event’leri, shipment worker’ı).

Başarısız isteği yeniden denemez, yanıtları önbelleğe almaz ve birden çok servisten veri toplamaz. `GET /api/v2/coverage` artık kapıdan da çalışır; hesabı science-service yapar, kapı yalnız iletir.

## Nasıl açılır?

Tam platform: `./deploy/scripts/present-platform.ps1`. Kapı çalışmazsa diğer servislere tarayıcıdan ulaşılamaz.

Yalnız bu servis: `docker compose --env-file docker/.env up -d --build gateway-service`

Yalnız kapıyı host’ta yeniden başlatmak için (Redis ve arkadaki servisler ayaktayken):

```powershell
dotnet run --project gateway-service/Element.Gateway.csproj
```

Küçük bir arayüz değişikliği için bütün imajları `--build` ile yeniden derleme. Vite ve CSS işi için `npm --prefix web-app run dev` yeterli.

## Sık bakılan kapılar

| Yol | Kime gider | Kim girebilir |
|-----|------------|----------------|
| `GET /info` | kendisi | herkes |
| `GET /api/v2/**` | science | herkes |
| `GET /api/v1/elements/{sembol}/ticker` | catalog | herkes |
| `GET /api/v1/market/**` | catalog | herkes |
| `GET /api/v1/stock/**` | inventory | herkes |
| `/api/v1/auth/**` | identity | kayıt/giriş açık; oturum yenileme ve çıkış çerezle; öğrenme ve hesap oturum çerezi ya da JWT |
| `/api/v1/api-keys/**`, `/webhooks/**` | identity | oturum çerezi ya da JWT |
| `/api/v1/me/**`, `/desk/**` | wallet | API anahtarı ya da oturum çerezi |
| `/api/v1/orders/**` | order | API anahtarı ya da oturum çerezi |
| `GET /api/v1/shipments/track/**` | shipment | API anahtarı ya da oturum çerezi |
| `GET /api/v1/status/messages` | notification | herkes (park edilen mesaj sayısı; bekleyen varsa 503) |
| `/swagger` | catalog OpenAPI | herkes |

## Ortam

| Değişken | Ne işe yarar |
|----------|----------------|
| `RedisConnection` | hız sayaçları, hatırlanan anahtarlar, iptal ve oturum kapandı işaretleri (identity aynı Redis'e yazar) |
| `IdentityServiceInternalUrl` | Anahtarın kime ait olduğunu sormak için identity adresi |
| `INTERNAL_API_KEY` | identity’ye iç sorgu |
| `PUBLIC_WEB_ORIGIN` | ekstra CORS kökeni (public host); çerezli değişiklik isteklerinin kabul edildiği kökenlerden biri |
| `JwtSettings__Secret` | web oturumunun JWT'sini doğrulama sırrı; identity ile aynı (`JWT_SECRET`), yoksa kapı açılmaz |
| `TRUSTED_PROXY_CIDRS` | `X-Forwarded-For` başlığına yalnız bu ağlardan inanılır (boşsa loopback ve özel ağlar). Liste **sağdan sola** okunur, güvenilen vekil olmayan ilk adres istemcidir; soldakiler istemcinin iddiasıdır. Bozuk liste kapıyı açtırmaz |
| `ReverseProxy__Clusters__*` | servislerin adresi (Docker DNS veya localhost) |

Compose, Redis’i host’ta genelde 6380 portunda yayınlar; `localhost:6379` başka bir uygulamaya ait olabilir.

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| Vite `/docs` Failed to fetch | Dev’de bilim proxy’si kapıya değil `:5080`’e gider; science kapalıysa deneme alanı çalışmaz |
| 401 sipariş / cüzdan | `X-API-Key` yok, iptal edilmiş ya da oturum bitmiş |
| 503 sipariş / cüzdan | identity’ye ulaşılamıyor ve anahtar son 30 saniyede kullanılmamış; ya da kapı ile identity’nin `INTERNAL_API_KEY` değerleri farklı (kapının logunda `Error`: `INTERNAL_API_KEY must be the same in both services`) |
| 502 | Arkadaki servis ayağa kalkmamış; `GET :5002/health` veya `:5009/health` gibi doğrudan dene |
| 503 `The gateway cannot check callers right now.` | Redis’e ulaşılamıyor; `GET :5000/health` `Degraded` der |
| Bütün ziyaretçiler birlikte 429 alıyor | Kapının önündeki bir vekil `TRUSTED_PROXY_CIDRS` içinde değil ya da Cloudflare ağları Caddyfile’da `trusted_proxies` olarak yazılmamış; ikisi birlikte gerekir ([PUBLIC-HOST](../docs/PUBLIC-HOST.md)) |
| Kapı `TRUSTED_PROXY_CIDRS` hatasıyla açılmıyor | Listedeki bir parça CIDR değil |

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md)
