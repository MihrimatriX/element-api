# Docker — env ve init

Bu klasör sırları, örnek env dosyalarını, Postgres init script’ini ve özel Postgres Dockerfile’ını tutar. Compose dosyaları burada değil, repo kökünde.

Çalıştırma script’leri: [deploy/README.md](../deploy/README.md). Public host: [PUBLIC-HOST.md](../docs/PUBLIC-HOST.md).

## Bu klasörde ne var?

| Dosya / klasör | Ne |
|----------------|----|
| `.env.example` | Yerel tam platform şablonu; `docker/.env` olarak kopyala |
| `.env` | Yerel sırlar (commit etme; gitignore’da) |
| `.env.public.example` | Eski, tek dosyalık public şablon (prod-local’e yakın) |
| `.env.public.{dev,test,prod}.example` | Üç ortamlı public şablonlar |
| `.env.public.{dev,test,prod}` | Üretilmiş public env’ler (gitignore) |
| `Dockerfile.postgres` | Init script’i gömülü Postgres imajı |
| `init-scripts/init.sh` | Her servis için bir veritabanı ve bir giriş rolü oluşturur (identity, market, order, wallet, inventory, shipment, compound); `Dockerfile.postgres` imaja gömer |

Kökteki compose dosyaları:

| Dosya | Ne |
|-------|----|
| `docker-compose.yml` | Tam platform (web + tüm servisler + Postgres/Redis/Rabbit) |
| `docker-compose.science.yml` | Bağımsız atlas: yalnız science-service, `:5080` |
| `docker-compose.public.yml` | Caddy overlay; host portlarını kapatır |

## İlk kurulum (yerel)

Adım adım rehber ve sorun giderme: [docs/YEREL-CALISTIRMA.md](../docs/YEREL-CALISTIRMA.md). `.env.example` compose'un okuduğu bütün değişkenleri açıklamalarıyla tutar.

```powershell
# Repo kökünden
Copy-Item docker/.env.example docker/.env   # zaten varsa dokunma
./deploy/scripts/present-platform.ps1
```

Aynı işi doğrudan compose ile yapmak için:

```powershell
docker compose --env-file docker/.env up -d --build
```

`present-platform.ps1`, `.env` yoksa örneği kendisi kopyalar.

## Önemli değişkenler (yerel `.env`)

| Değişken | Ne işe yarar |
|----------|----------------|
| `POSTGRES_USER` / `POSTGRES_PASSWORD` | Süper kullanıcı: ilk kurulum, yedek ve elle bakım. Servisler bununla bağlanmaz |
| `DB_PASSWORD_<SERVİS>` | Her servisin kendi veritabanı rolünün şifresi (`IDENTITY`, `CATALOG`, `COMPOUND`, `ORDER`, `WALLET`, `INVENTORY`, `SHIPMENT`). Yerelde yazmana gerek yok, compose geliştirme varsayılanı verir; public env'de yedisi de zorunlu |
| `POSTGRES_HOST_PORT` | Host’taki Postgres portu (5432 doluysa `5434`) |
| `JWT_SECRET` | identity oturum token'ını bununla imzalar, gateway aynı değerle doğrular; en az 32 karakter |
| `INTERNAL_API_KEY` | Servislerin birbirini tanıdığı iç anahtar (identity, order, wallet, shipment, notification, gateway) |
| `TRUSTED_PROXY_CIDRS` | Gateway'in `X-Forwarded-For` başlığına güvendiği ağlar. Boşsa bütün özel ağlara güvenir; hatalı yazılmış bir değer gateway'i açılışta durdurur |
| `PUBLIC_WEB_ORIGIN` | Sitenin adresi: CORS, çerezli isteklerde izin verilen köken, e-posta bağlantıları; `https` ise çerezler `Secure` olur |
| `VITE_API_BASE_URL` | Web imajına derleme anında gömülen API kökü |
| `VITE_PUBLIC_SITE_URL` | Canonical / OG / sitemap |
| `VITE_CAPTCHA_SITE_KEY` | Turnstile site key (derlemede gömülür); secret için `CAPTCHA_SECRET_KEY` |
| `PUBLIC_API_BASE` | catalog ve compound yanıtlarındaki bağlantıların kökü (gateway adresi, `/api/v1` olmadan) |
| `RABBITMQ_DEFAULT_USER` / `_PASS` | Broker |
| `SMTP_*` | Boşsa şifre kurtarma kapalı (bilinçli) |
| `CAPTCHA_SECRET_KEY` | Boşsa captcha kapalı; doluysa register/login’de zorunlu |

Web kodu veya `VITE_*` değişkenleri değişince web-app imajını yeniden derle; imaja gömülen değerler çalışma anında değişmez.

## Public env

Üç public ortamı yerelde HTTP ile yan yana açmak için:

```powershell
Copy-Item docker/.env.public.dev.example docker/.env.public.dev
./deploy/scripts/present-public.ps1 -Environment Dev
# -All → Dev :8080, Test :8081, Prod-local :8082
```

Ortam dosyasında dikkat edilecekler:

- `CADDY_SITE`, `CADDY_HTTP_PORT` / HTTPS
- `VITE_API_BASE_URL=/api/v1` (aynı origin)
- `ELEMENT_ENV`, `ASPNETCORE_ENVIRONMENT`, `NODE_ENV`
- `TRUSTED_PROXY_CIDRS` (örneklerde Docker'ın özel ağları; gateway gerçek istemci adresini bununla bulur)
- Gerçek sırları `replace-with-...` yerlerine koy (`openssl rand -hex 32`); örnekleri commit’le, gerçek `.env.public.*` dosyalarını commit’leme
- `SMTP_*` boşsa e-postasız beta (kurtarma kapalı)
- `CAPTCHA_SECRET_KEY` / `VITE_CAPTCHA_SITE_KEY` boşsa captcha kapalı; prod’da Turnstile için doldur ve web’i yeniden derle ([PUBLIC-HOST.md](../docs/PUBLIC-HOST.md))

Gerçek domain ve 80/443 ile sunucuda çalıştırmak için `present-public.ps1 -Server` kullan; `CADDY_SITE`, 80/443 ayarı veya sırlar eksikse script durur. Adımlar: [PUBLIC-HOST.md](../docs/PUBLIC-HOST.md).

## Portlar (yerel compose)

| Host port | Servis |
|-----------|--------|
| 6241 | web-app (konteyner içi 80; `WEB_HOST_PORT` ile değişir) |
| 5000 | gateway |
| 5001 | identity |
| 5002 | catalog |
| 5003 | order |
| 5004 | shipment |
| 5005 | wallet (Java) |
| 5006 | notification |
| 5007 | compound |
| 5008 | inventory (Java) |
| 5009 | science (`/api/v2`) |
| 5432* | Postgres (`POSTGRES_HOST_PORT`) |
| 6380 | Redis (konteyner içi 6379) |
| 5672 / 15672 | RabbitMQ / yönetim |

\* Host’ta çakışma varsa `.env` içinde portu değiştir.

Bütün portlar yalnız `127.0.0.1` üzerinde açılır. Bağımsız atlas 5080 portunu kullanır; bu tablodaki veritabanı ve broker onda yoktur.

## Init / DB

Postgres boş bir volume ile ilk kez açıldığında `init-scripts/init.sh` veritabanlarını oluşturur (`element_identity_db`, `element_market_db`, `element_order_db`, `element_wallet_db`, `element_inventory_db`, `element_shipment_db`, `element_compound_db`). science, notification ve gateway veritabanı kullanmaz. Her veritabanının sahibi o servisin kendi rolüdür (`element_identity`, `element_catalog`, …) ve başka hiçbir servis rolü ona bağlanamaz. Servisler kendi migration'larını kendi rolleriyle uygular. Postgres'in 100 bağlantısının servislere nasıl bölündüğü `docker-compose.yml` içinde `postgres` servisinin üstünde yazar. Yalıtımı sınamak için: `node deploy/scripts/test-db-roles.mjs`.

`down` komutunu `-v` olmadan çalıştırırsan volume silinmez ve veriler kalır. Sıfırdan başlamak için: `docker compose --env-file docker/.env down -v`.

## Bozulursa

| Belirti | Muhtemel neden |
|---------|----------------|
| “password authentication failed” | Volume eski şifreyle oluşturulmuş, `.env` farklı; `down -v` çalıştır veya şifreyi eski haline getir |
| `role "element_…" does not exist` | Volume, servis başına roller gelmeden önce oluşturulmuş; init script'i yalnız boş volume'da çalışır. `down -v` ile sıfırla |
| Redis bağlantı hatası | Host’ta `localhost:6379` yanlış; compose 6380’i yayınlar |
| Web eski API adresi | `VITE_API_BASE_URL` değişti ama imaj yeniden derlenmedi |
| Public’te port çakışması | `-All` iken 8080/8081/8082 dolu; `stop-local.ps1 -Public` |

[← Ana README](../README.md) · [Deploy](../deploy/README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md)
