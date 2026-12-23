import { Link } from "react-router-dom";
import { FileJson, SquareTerminal } from "lucide-react";
import Seo from "@/components/Seo";
import { ApiFacts } from "@/components/developer/ApiFacts";
import { EndpointGroups } from "@/components/developer/EndpointGroups";
import { ExampleRequests } from "@/components/developer/ExampleRequests";
import { InlineCode } from "@/components/developer/InlineCode";
import { LiveRequest } from "@/components/developer/LiveRequest";
import { NextSteps } from "@/components/developer/NextSteps";
import {
  BALANCE_PATH,
  COMPARE_PATH,
  CSV_PATH,
  DENSEST_PATH,
  DENSITY_PATH,
  MOLAR_MASS_PATH,
  SCIENCE_ENDPOINTS,
  SEARCH_PATH,
} from "@/components/developer/endpoints";
import { Button } from "@/components/ui/button";
import { ExternalLink } from "@/components/ui/external-link";
import { PageHeader } from "@/components/ui/page-header";
import { Section } from "@/components/ui/section";
import coverage from "@/data/coverage.json";

const TERMS_URL =
  "https://github.com/MihrimatriX/element-api/blob/main/docs/API-TERMS.md";
const CHANGELOG_URL =
  "https://github.com/MihrimatriX/element-api/blob/main/docs/API-CHANGELOG.md";

const SHOWCASE_PATHS = [
  DENSEST_PATH,
  COMPARE_PATH,
  DENSITY_PATH,
  SEARCH_PATH,
  MOLAR_MASS_PATH,
  BALANCE_PATH,
  CSV_PATH,
];
const SHOWCASE = SCIENCE_ENDPOINTS.filter((endpoint) => SHOWCASE_PATHS.includes(endpoint.path));

const AUDIENCE = [
  "Uygulama, bot veya eklentiye element ve bileşik verisi çekenler",
  "Ders materyaline kaynaklı sayı ve Türkçe anlatım taşıyanlar",
  "Sözleşme, hız sınırı ve hata gövdelerini inceleyenler",
];

const TERMS = [
  "Bütün katalog için pageSize=250 ile tek istek gönder, ETag ile 304 kullan, yanıtı bir saat önbelleğe al.",
  "Uygulamada görünür kaynak göster: “Veri: ElementAPI” ve bağlantı.",
  "API ve verisi yalnız ticari olmayan kullanım içindir: ders, araştırma, kişisel proje, ücretsiz araç.",
  "Kaynağı ECHA olan GHS kodlarını (safety.ghs.non_commercial) gösterirken ECHA’nın adını yaz.",
  "v1 cüzdan ve sipariş uçları kredi simülasyonudur; gerçek para gibi sunma.",
];

const cardTitleClass = "font-sans text-base font-semibold tracking-normal text-ink";

/** /developers: product page of the open v2 API with a live request, key facts, routes and terms. */
export default function Developers() {
  return (
    <main className="container-page pb-24 pt-10 lg:pt-14">
      <Seo
        title="API · ElementAPI"
        description={`${coverage.elements} element ve ${coverage.compounds} bileşik kaydı için ücretsiz, anahtarsız bilimsel API. Sıralama, aralık süzgeci, CSV, karşılaştırma, istatistik, molar kütle ve denklem denkleştirme.`}
        path="/developers"
      />

      <div className="grid grid-cols-1 gap-10 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.1fr)] lg:items-center lg:gap-14">
        <PageHeader
          eyebrow="ElementAPI · v2"
          title="Ücretsiz bilimsel API"
          lead={`${coverage.elements} element ve ${coverage.compounds} bileşik kaydı JSON veya CSV olarak. Süz, sırala, karşılaştır; molar kütle hesapla, denklem denkleştir. Sayılar kaynaklı, anlatım Türkçe. Kayıt olmadan tarayıcıdan veya sunucundan kullan.`}
          actions={
            <>
              <Button asChild size="lg">
                <Link to="/docs">
                  <SquareTerminal strokeWidth={1.75} />
                  Deneme tezgâhı
                </Link>
              </Button>
              <Button asChild size="lg" variant="outline">
                <a href="/openapi.json">
                  <FileJson strokeWidth={1.75} />
                  OpenAPI
                </a>
              </Button>
            </>
          }
        />
        <LiveRequest />
      </div>

      <Section
        title="Bilmen gerekenler"
        description="Bir istemci yazmadan önce bu altı kural yeter."
      >
        <ApiFacts />
      </Section>

      <Section
        title="Neler sorabilirsin"
        description="Bir örnek seç, çalıştır, kodunu kopyala."
      >
        <ExampleRequests label="Örnek istekler" examples={SHOWCASE} />
      </Section>

      <Section
        title="Uçlar"
        description={
          <>
            Hepsi GET ve HEAD ile çalışır. <InlineCode>view</InlineCode>,{" "}
            <InlineCode>include</InlineCode> ve <InlineCode>fields</InlineCode>{" "}
            kayıt ve liste uçlarında geçerlidir.
          </>
        }
        actions={
          <Button asChild variant="link">
            <Link to="/docs#parameters">Bütün parametreler</Link>
          </Button>
        }
      >
        <EndpointGroups />
      </Section>

      <Section title="Kim kullanır, hangi şartla">
        <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_minmax(0,1.25fr)]">
          <div className="panel p-6">
            <h3 className={cardTitleClass}>Kim kullanır</h3>
            <ul className="mt-4 grid gap-3 text-[15px] leading-7 text-ink-2">
              {AUDIENCE.map((item) => (
                <li key={item} className="flex gap-3">
                  <span
                    aria-hidden="true"
                    className="mt-[11px] size-1.5 shrink-0 rounded-full bg-ink-4"
                  />
                  {item}
                </li>
              ))}
            </ul>
          </div>
          <div className="panel p-6">
            <h3 className={cardTitleClass}>Şartlar (özet)</h3>
            <ol className="mt-4 grid gap-3 text-[15px] leading-7 text-ink-2">
              {TERMS.map((term, index) => (
                <li key={term} className="flex gap-3">
                  <span className="mt-px font-mono text-[13px] text-ink-3 tabular">
                    0{index + 1}
                  </span>
                  {term}
                </li>
              ))}
            </ol>
            <p className="mt-5 flex flex-wrap gap-x-5 gap-y-2 border-t border-line pt-4 text-sm">
              <ExternalLink href={TERMS_URL}>Tam metin: API-TERMS.md</ExternalLink>
              <ExternalLink href={CHANGELOG_URL}>Değişiklik kaydı</ExternalLink>
            </p>
          </div>
        </div>
      </Section>

      <Section title="Sonraki adım">
        <NextSteps />
      </Section>
    </main>
  );
}
