# Yerelde çalıştırma

Bütün platformu kendi makinende Docker ile açmak için gereken her şey bu sayfada: env dosyası, komutlar, adresler ve sık görülen sorunlar. Servislerin ne yaptığı için [servis kılavuzu](SERVIS-KILAVUZU.md), public host için [PUBLIC-HOST.md](PUBLIC-HOST.md).

## Gerekenler

- Docker Desktop (Compose v2 ile). Başka bir şey kurman gerekmez; .NET, Java ve Node imajların içinde derlenir.
- Boş portlar: 5000 (gateway), 6241 (web), 5432 (Postgres), 6380 (Redis), 5672 ve 15672 (RabbitMQ), 5001 ile 5009 arası (servisler, yalnız 127.0.0.1).
- Yalnız arayüz üzerinde Vite ile çalışacaksan Node 22+.

## 1. Env dosyası

```powershell
# Repo kökünde. docker/.env zaten varsa üzerine yazma.
Copy-Item docker/.env.example docker/.env
```

Linux ve macOS'ta `cp docker/.env.example docker/.env`. [docker/.env.example](../docker/.env.example) compose'un okuduğu bütün değişkenleri gruplar halinde ve açıklamalarıyla tutar; yerel için hiçbirini değiştirmen gerekmez. `docker/.env` gitignore'da, commit edilmez.

## 2. Başlat

```powershell
./deploy/scripts/present-platform.ps1
# ya da aynısı doğrudan:
docker compose --env-file docker/.env up -d --build
```

`present-platform.ps1` `docker/.env` yoksa örnekten kendisi oluşturur. İlk derleme imajları sıfırdan kurduğu için birkaç dakika sürer; sonraki açılışlarda `-NoBuild` ekle.

Durumu izlemek için:

```powershell
docker compose --env-file docker/.env ps
docker compose --env-file docker/.env logs -f gateway-service identity-service
```

Servisler açılırken gateway birkaç saniye 502 dönebilir; arka servisler hazır olunca kendiliğinden bağlanır.

## 3. Aç

http://localhost:6241 adresini **localhost** ile aç. Kayıt ol; yeni hesap 10.000 KREDI ile başlar (`WALLET_WELCOME_GRANT`).

| Adres | Ne |
|---|---|
| http://localhost:6241 | Web arayüzü |
| http://localhost:5000 | API gateway (`/api/v1` ve bilim API'si `/api/v2`) |
| http://localhost:5000/swagger | Katalog servisinin OpenAPI sayfası |
| http://localhost:5000/info | Gateway'in adı, sürümü ve örnek bağlantılar |
| http://localhost:15672 | RabbitMQ yönetimi (`RABBITMQ_DEFAULT_USER` / `RABBITMQ_DEFAULT_PASS`) |

## Ön yüz geliştirme (Vite)

Platform açıkken yalnız arayüzü değiştiriyorsan web imajını yeniden derleme:

```powershell
Copy-Item web-app/.env.example web-app/.env   # isteğe bağlı; varsayılanlar zaten yerel
npm --prefix web-app ci
npm --prefix web-app run dev -- --host localhost --port 5173 --strictPort
```

http://localhost:5173 adresini aç. Gateway'in CORS listesinde bu adres var.

## Durdur ve sıfırla

```powershell
./deploy/scripts/stop-local.ps1                      # durdurur, veriler kalır
docker compose --env-file docker/.env down -v        # durdurur ve bütün verileri siler
```

## Sorun giderme

| Belirti | Neden ve çözüm |
|---|---|
| Giriş başarılı görünüyor ama hesap sayfası 401 veriyor ya da hemen çıkış yapıyor | Sayfayı `127.0.0.1` ile açtın. Oturum iki httpOnly, `SameSite=Strict` çerezde ve çerezler `localhost:5000`'deki gateway'e ait; tarayıcı `127.0.0.1`'i başka site sayıp çerezi göndermez. `http://localhost:6241` ya da `http://localhost:5173` kullan ([ADR 0009](adr/0009-web-session-in-httponly-cookies.md)). |
| Eski bir kurulumdan sonra oturum düştü | Beklenen durum: ADR 0009'dan önceki token'lar kabul edilmez. Bir kez yeniden giriş yap. |
| `gateway-service` açılmıyor, logda `JWT Secret not configured` | `JWT_SECRET` boş. identity ve gateway aynı değişkeni okur; değer en az 32 karakter olmalı, yoksa giriş token üretirken hata verir. |
| Postgres açılmıyor, port hatası | 5432'yi makinedeki başka bir Postgres kullanıyor. `docker/.env` içinde `POSTGRES_HOST_PORT=5434` yap. |
| Servisler veritabanına bağlanamıyor (`password authentication failed`) | `DB_PASSWORD_*` değerlerini volume oluştuktan sonra değiştirdin. Eski değere dön ya da `down -v` ile verileri silip yeniden başlat. |
| `VITE_*` değiştirdim ama arayüz eski adresi kullanıyor | Bu değerler web imajına derleme anında girer: `docker compose --env-file docker/.env up -d --build web-app`. |
| Konteynerler bellek yüzünden yeniden başlıyor | Docker Desktop'a daha fazla bellek ver ya da `docker/.env` içindeki `*_MEM_LIMIT` değerlerini ayarla. |
| Şifre sıfırlama e-postası gelmiyor | Yerelde SMTP kapalı (`SMTP_HOST` boş). Gerekirse `docker/.env` içindeki SMTP satırlarını doldur. |
