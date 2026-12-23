import { Badge } from "@/components/ui/badge";
import { CodeBlock } from "@/components/ui/code-block";
import { KeyValue } from "@/components/ui/key-value";
import { Section } from "@/components/ui/section";
import { ACCOUNTS_ENABLED, publicApiUrl } from "@/config";
import { statusTone } from "@/services/apiDocs";
import { DefinitionRows } from "./DefinitionRows";
import { proseClass } from "./docText";
import { InlineCode } from "./InlineCode";

/** What `view=summary` returns for elements, compounds and list bodies. */
export function SummarySection() {
  return (
    <Section
      id="summary"
      title="Özet ne içerir"
      description={
        <>
          Liste <InlineCode>view=summary</InlineCode> ile gelir; tek kayıtta
          varsayılan <InlineCode>full</InlineCode>’dur.
        </>
      }
    >
      <KeyValue
        items={[
          {
            label: "Element özeti",
            value:
              "Kimlik, sınıflama, yerleşim, atom kütlesi, kısa elektron dizilimi, elektronegatiflik, hâl, erime ve kaynama noktası, yoğunluk, keşif yılı.",
          },
          {
            label: "Bileşik özeti",
            value: (
              <>
                Slug, adlar, CID, molekül formülü, ağırlık,{" "}
                <InlineCode>display_formula</InlineCode>,{" "}
                <InlineCode>composition</InlineCode>, kısa anlatım ve medya.
              </>
            ),
          },
          {
            label: "Liste gövdesi",
            value: (
              <>
                <InlineCode>{"{ info, results }"}</InlineCode>.{" "}
                <InlineCode>info.count</InlineCode> eşleşen kayıt sayısıdır;{" "}
                <InlineCode>page_size</InlineCode> bu sayfanın boyudur. Aynı sayı{" "}
                <InlineCode>X-Total-Count</InlineCode>, önceki ve sonraki sayfa{" "}
                <InlineCode>Link</InlineCode> başlığında da gelir; CSV’de yalnız bu başlıklar vardır.
              </>
            ),
          },
        ]}
      />
    </Section>
  );
}

/** Error statuses, their problem+json titles and when they happen. */
export function ErrorsSection() {
  const errors = [
    { status: 304, title: "Not Modified", when: "Hata değil: ETag tuttu, gövde yok." },
    {
      status: 400,
      title: "Invalid scientific query",
      when: (
        <>
          Bilinmeyen alan, sıralama anahtarı veya kimlik; <InlineCode>pageSize=251</InlineCode>;{" "}
          bileşikte <InlineCode>block=</InlineCode>; tablosu olmayan uçta{" "}
          <InlineCode>format=csv</InlineCode>. Okunamayan formül ve denklemde başlık{" "}
          <InlineCode>Invalid formula</InlineCode> veya <InlineCode>Invalid equation</InlineCode>{" "}
          olur, <InlineCode>detail</InlineCode> hatalı karakterin yerini söyler.
        </>
      ),
    },
    {
      status: 404,
      title: "Scientific record not found",
      when: (
        <>
          Kimlik tanınmadı; <InlineCode>detail</InlineCode> kabul edilen biçimleri ve kaydı
          bulabilecek aramayı yazar. Rastgele
          kayıtta süzgeçlere uyan kayıt yoksa ve özellik anahtarı bilinmiyorsa da 404 gelir.
        </>
      ),
    },
    {
      status: 405,
      title: "Method not allowed",
      when: "API salt okunur: yalnız GET ve HEAD. Allow başlığı kabul edilen yöntemleri yazar.",
    },
    {
      status: 414,
      title: "URI Too Long",
      when: "İstek satırı yaklaşık 8 KB’ı aştı; gövde boş gelir. fields veya ids listesini kısalt.",
    },
    {
      status: 422,
      title: "Equation cannot be balanced",
      when: (
        <>
          Denklem okundu ama tek bir cevabı yok: denkleşmiyor veya birden çok bağımsız çözümü var (
          <InlineCode>Equation has no unique solution</InlineCode>).
        </>
      ),
    },
    {
      status: 429,
      title: "Rate Limit Exceeded",
      when: "IP başına sınır bağımsız atlasta dakikada 300, ağ geçidinde 10 saniyede 60 istek; HEAD de sayılır. Bir IP'nin aynı anda en çok 40 açık yanıtı olabilir; yanıt, okunup bitene kadar açıktır. Retry-After başlığında belirtilen saniye kadar bekle.",
    },
    {
      status: 500,
      title: "Scientific catalog unavailable",
      when: (
        <>
          Sunucu hatası. Yeniden dene; sürerse yanıttaki <InlineCode>X-Request-Id</InlineCode>{" "}
          değeriyle bildir.
        </>
      ),
    },
    {
      status: 502,
      title: "Bad Gateway",
      when: "Yalnız ağ geçidinde: bilim servisi kapalı veya yeniden başlıyor. Birkaç saniye sonra yeniden dene. 30 saniye yanıt gelmezse durum 504 olur.",
    },
    {
      status: 503,
      title: "Too many answers at once",
      when: (
        <>
          Servis taşıyabildiği kadar yanıt gönderiyor; sınır yalnız senin için değil, herkes içindir.{" "}
          <InlineCode>Retry-After</InlineCode> kadar bekleyip yeniden iste. Küçük sayfalar ve{" "}
          <InlineCode>Accept-Encoding: br, gzip</InlineCode> yükü azaltır. Yanıtı ortalama
          saniyede yaklaşık 4 KB’tan yavaş okuyan bağlantı, yanıt bitmeden kapatılır.
        </>
      ),
    },
  ];

  return (
    <Section
      id="errors"
      title="Hatalar"
      description={
        <>
          Hata gövdesi <InlineCode>application/problem+json</InlineCode>:{" "}
          <InlineCode>title</InlineCode>, <InlineCode>status</InlineCode>,{" "}
          <InlineCode>detail</InlineCode>, <InlineCode>instance</InlineCode>. İsteğin nasıl
          düzeltileceği <InlineCode>detail</InlineCode> içinde yazar.
        </>
      }
    >
      <DefinitionRows
        rows={errors.map(({ status, title, when }) => ({
          key: status,
          term: (
            <Badge variant={statusTone(status)} className="font-mono">
              {status}
            </Badge>
          ),
          note: title,
          text: when,
        }))}
      />
      <CodeBlock
        className="mt-4"
        title="400 ve 404 gövdelerini gör"
        code={`curl -s "${publicApiUrl("/api/v2/elements?fields=not_a_field")}"\ncurl -s "${publicApiUrl("/api/v2/compounds/yok")}"`}
      />
    </Section>
  );
}

/** Short English overview for non-Turkish readers; its heading and text carry `lang="en"`. */
export function EnglishSection() {
  return (
    <Section id="english" title={<span lang="en">English summary</span>}>
      <p lang="en" className={proseClass}>
        Free public REST API. <InlineCode>GET /api/v2/elements/fe</InlineCode>{" "}
        and <InlineCode>/api/v2/compounds/h2o</InlineCode>. No account or key.
        Shape responses with <InlineCode>view</InlineCode>,{" "}
        <InlineCode>include</InlineCode> and <InlineCode>fields</InlineCode>,
        filter, <InlineCode>sort</InlineCode> and page lists (JSON or CSV, up to
        250 records per request). There are endpoints to search both catalogues,
        compare elements, summarise a property, compute a molar mass and balance
        an equation. Weak ETags (
        <InlineCode>If-None-Match</InlineCode> → 304), one-hour cache, missing
        values are <InlineCode>null</InlineCode>. Rate limits per IP: 300 a minute on
        the standalone atlas, 60 per 10 seconds behind the gateway; both serve
        every path. Machine contract:{" "}
        <a href="/openapi.json" className="text-link">
          /openapi.json
        </a>
        .
        {ACCOUNTS_ENABLED && " Wallet, orders and webhooks belong to the separate v1 simulation."}
      </p>
    </Section>
  );
}
