# Teknoloji kılavuzu

> Hangi araç nerede kullanılıyor, neden o seçildi ve neler bilerek kullanılmıyor. Yeni bir araç eklemeden ya da sürüm yükseltmeden önce buraya bakılır.

| Özellik | Değer |
|---|---|
| Diller | C# (.NET 10), Java 21, TypeScript (Node.js 22 ve tarayıcı) |
| Site | React 19, Vite 8, Tailwind 4 |
| Veri ve mesaj | PostgreSQL 16, Redis 7, RabbitMQ 4.4 |
| Paketleme | Docker ve Docker Compose; imajlar Alpine ya da Microsoft'un .NET imajı |
| Kural | Aynı işi gören ikinci bir araç eklenmez; yeni araç bir soruna karşılık gelmelidir |

## Arka uç

| Teknoloji | Sürüm | Nerede | Neden |
|---|---|---|---|
| .NET, ASP.NET Core | 10 | gateway, identity, catalog, compound, science, shipment, notification | Hızlı, tipli ve uzun süre desteklenen bir çatı; HTTP, kimlik ve arka plan işleri içinde gelir |
| YARP | 2.3 | gateway | Ters vekil hazır gelir, yalnız kimlik ve kota kuralları yazılır |
| EF Core, Npgsql | 9.0 | identity, catalog, compound, shipment | Tablo eşlemesi ve sürümlü şema geçişleri |
| MassTransit | 8.5 | .NET servisleri | RabbitMQ bağlantısı, yeniden deneme ve outbox hazır gelir |
| ASP.NET Core Identity | 9.0 | identity | Şifre özeti ve hesap kilidi için denenmiş kod |
| Java, Spring Boot | 21, 4.1 | wallet, inventory | Kuralları sıkı iki servis; olgun JDBC ve işlem desteği |
| Spring JDBC | Boot ile | wallet, inventory | Para ve stokta hangi SQL'in çalıştığı açıkça görülsün diye; ORM yok |
| Node.js, TypeScript, Express | 22, 5, 4 | order | Saga küçük adımlardan oluşur ve çoğunlukla bekler; olay döngüsüne uyar |
| `pg`, `amqplib`, `zod` | 8, 0.10, 4 | order | Veritabanı, kuyruk ve gelen verinin şema denetimi |
| Serilog, pino | 10, 9 | .NET ve order | Satır başına bir JSON kaydı; istek numarasıyla aranır |

## Üç dil neden?

Platform bir öğrenme ve gösterim ürünüdür: aynı mesaj sözleşmesinin üç dilde de çalıştığını, servislerin birbirinin diline bağlı olmadığını gösterir. Bunun bedeli vardır: üç derleme aracı, üç test koşucusu, üç ayrı güncelleme takvimi. Java servislerini .NET'e taşımak değerlendirildi ve şimdilik gereksiz bulundu ([ADR 0002](../adr/0002-java-wallet-inventory.md)). Yeni bir servis için varsayılan dil .NET'tir; dördüncü bir dil eklenmez.

## Site

| Teknoloji | Sürüm | Neden |
|---|---|---|
| React, React Router | 19, 7 | Sayfalar ve bileşenler; sayfa başına ayrı dosya yüklenir |
| TypeScript | 6 | API cevaplarının biçimi derlemede denetlenir |
| Vite | 8 | Geliştirmede anında yenileme, yayında küçük dosyalar |
| Tailwind CSS | 4 | Renk ve ölçüler tek yerde, bileşenlerin yanında |
| Radix UI | 1 | Pencere, menü ve sekmelerde klavye ve ekran okuyucu desteği |
| Framer Motion | 13 | Geçişler; "hareketi azalt" ayarına uyar |
| nginx | stable-alpine | Derlenmiş dosyaları sunar |

Genel durum kütüphanesi (Redux gibi) ve veri çekme kütüphanesi yoktur. Oturum bir React bağlamında, sunucu verisi küçük kancalarda durur; bugünkü ihtiyaç bundan fazlası değildir.

## Veri ve mesajlaşma

| Teknoloji | Sürüm | Ne için | Neden |
|---|---|---|---|
| PostgreSQL | 16 | Yedi servisin kalıcı verisi | İşlem, satır kilidi ve `CHECK` kısıtı; para ve stok kuralları bunlara dayanır |
| Redis | 7 | Saniyelik kota, 30 saniyelik anahtar kaydı, iptal işaretleri | Hızlı ve süreli kayıt; kaybolsa da iş verisi gitmez |
| RabbitMQ | 4.4 | Servisler arası olaylar | Kalıcı kuyruk, dinleyen başına ayrı kuyruk, başarısız mesajı ayırma |
| JSON dosyaları | – | Bilimsel kayıtlar | Yalnız okunur, sürümü git'te; veritabanına gerek yok |

PostgreSQL tek sunucudur ama servis başına ayrı veritabanı ve ayrı kullanıcı vardır. Bir servisi kendi sunucusuna taşımak için yalnız bağlantı satırı değişir.

## Test ve kalite

| Araç | Ne için |
|---|---|
| xUnit, FluentAssertions, Moq | .NET birim ve bileşen testleri |
| JUnit 6, Mockito | Java testleri |
| Node test koşucusu | Sipariş servisi ve sitenin birim testleri; ayrı bir test çatısı yok |
| Testcontainers | Testin içinde gerçek PostgreSQL, Redis ve RabbitMQ; sahtesiyle sınanmaz |
| Playwright | Tarayıcıda uçtan uca testler, masaüstü ve telefon |
| ESLint, `tsc` | Site ve sipariş servisinde kod denetimi |
| GitHub Actions | Her değişiklikte derleme, test, açık taraması; Jenkins isteyen için hazırdır |

Hangi testin nasıl çalıştırıldığı [giriş sayfasındaki](README.md#test-etme) tablodadır.

## Yayına alma

| Teknoloji | Ne için |
|---|---|
| Docker Compose | Yerelde ve sunucuda aynı tanım; sunucu farkları `docker-compose.public.yml` ile eklenir |
| Caddy 2.11 | Sunucuda dışarıya açık tek kapı; HTTPS sertifikasını kendi alır ve yeniler |
| Alpine ve .NET imajları | Servisler yönetici olmayan kullanıcıyla çalışır |

## Bilerek kullanılmayanlar

| Araç | Neden yok | Ne zaman düşünülür |
|---|---|---|
| Kubernetes | Tek makineye on birkaç konteyner Compose ile yönetilir | Birden çok makine gerektiğinde |
| Prometheus, Grafana, OpenTelemetry | Okuyan biri olmadıkça bakım yüküdür ([ADR 0001](../adr/0001-observability-metrics.md)) | Nöbet tutulan gerçek bir yayın olursa |
| Kafka | Olayların geçmişini yeniden okuma ihtiyacı yok; RabbitMQ yeterli | Olay geçmişi ürün verisi olursa |
| MediatR, CQRS veri yolu | Kullanım durumu zaten bir metottur; araya bir aktarıcı eklemek yalnız iz sürmeyi zorlaştırır | Düşünülmüyor |
| Event sourcing | Defter ve durum tablosu geçmişi yeterince saklar | Düşünülmüyor |
| GraphQL, gRPC | İstemciler basit kayıt ve liste ister; REST ve OpenAPI yeterli | Dışarıdan böyle bir istek gelirse |
| Elasticsearch | 118 element ve 214 bileşikte arama bellekte yapılır | Kayıt sayısı on binleri aşarsa |

## Sürüm yükseltirken

- **MassTransit 9 ücretlidir.** Sürüm 8'de kalınır. 9'a geçmek lisans almak demektir; ondan önce doğrudan RabbitMQ istemcisi değerlendirilmelidir.
- **FluentAssertions 8 yalnız ticari olmayan ve açık kaynak kullanımda ücretsizdir.** Bu proje ticari kullanılmaz, sorun yoktur. Bu karar değişirse kütüphane değiştirilir ya da lisans alınır.
- **RabbitMQ sürüm atlamaz.** 3.13'ten 4.x'e geçişin adımları `docs/runbooks` klasöründedir; önce yedek alınır.
- **PostgreSQL ana sürümü** (16'dan 17'ye) veri dosyasını olduğu gibi açmaz; yedek alınıp geri yüklenir. Prova: `node deploy/scripts/test-backup-restore.mjs`.
- **.NET paketleri** `9.0.4` sürümünde sabittir, çalışma ortamı 10'dur. EF Core ile Npgsql sağlayıcısı birlikte yükseltilir.
- **Mesaj biçimi değişirse** üç dildeki sözleşme testleri kırılır; bu bilerek böyledir. Yeni alan eklemek serbesttir, var olan alanı silmek ya da adını değiştirmek değildir.

## Lisanslar

Kod açık kaynaktır ve şartları depo kökündeki `LICENSE` dosyasındadır. Bilimsel verinin kaynakları farklı lisanslar taşır ve ürün ticari olmayan kullanım içindir: şartlar `docs/API-TERMS.md`, kaynak listesi sitede `/data` sayfasındadır.
