import { useEffect, useState } from "react";
import { Link, useLocation } from "react-router-dom";
import { FileJson } from "lucide-react";
import Seo from "@/components/Seo";
import {
  KeyedEndpointsSection,
  WebhooksSection,
} from "@/components/developer/AccountSections";
import { ApiPlayground } from "@/components/developer/ApiPlayground";
import { DocsToc, type OutlineGroup } from "@/components/developer/DocsToc";
import {
  EtagSection,
  ExampleSections,
  ParametersSection,
  ReferenceSection,
} from "@/components/developer/ReferenceSections";
import {
  EnglishSection,
  ErrorsSection,
  SummarySection,
} from "@/components/developer/ResponseSections";
import { SimulationSection } from "@/components/developer/SimulationSection";
import { useScrollSpy } from "@/components/developer/useScrollSpy";
import { Button } from "@/components/ui/button";
import {
  Disclosure,
  DisclosureContent,
  DisclosureTrigger,
} from "@/components/ui/disclosure";
import { PageHeader } from "@/components/ui/page-header";
import { ACCOUNTS_ENABLED, getPublicSiteUrl } from "@/config";
import { safeDecode } from "@/lib/text";

const OUTLINE: readonly OutlineGroup[] = [
  {
    title: "Bilimsel API · v2",
    items: [
      { id: "playground", label: "Canlı istek" },
      { id: "reference", label: "Uçlar" },
      { id: "examples", label: "Tek kayıt" },
      { id: "lists", label: "Listeler" },
      { id: "analysis", label: "Karşılaştırma, istatistik" },
      { id: "search", label: "Arama ve sınıflama" },
      { id: "tools", label: "Molar kütle, denklem" },
      { id: "etag", label: "ETag ve 304" },
      { id: "parameters", label: "Parametreler" },
      { id: "summary", label: "Özet ne içerir" },
      { id: "errors", label: "Hatalar" },
      { id: "english", label: "English summary" },
    ],
  },
  {
    title: "Hesaplı uçlar · v1",
    items: [
      { id: "v1-auth", label: "Anahtar ve sınırlar" },
      { id: "webhooks", label: "Webhooklar" },
      { id: "simulation", label: "Simülasyon ve hesap" },
    ],
  },
];

const visibleOutline = ACCOUNTS_ENABLED ? OUTLINE : OUTLINE.slice(0, 1);
const SECTION_IDS = visibleOutline.flatMap((group) => group.items.map((item) => item.id));
const SIMULATION_HASH = "#simulation";

/**
 * /docs: two-column API reference. A sticky table of contents follows the
 * section in view; the content holds the live playground, the v2 reference and
 * the keyed v1 endpoints. Anchors such as `#etag` scroll into place, and
 * `#simulation` also opens the collapsed simulation section.
 */
export default function ApiDocs() {
  const { hash } = useLocation();
  const activeId = useScrollSpy(SECTION_IDS);
  const [simulationOpen, setSimulationOpen] = useState(hash === SIMULATION_HASH);
  const [seenHash, setSeenHash] = useState(hash);
  const origin = getPublicSiteUrl();

  // A later navigation to #simulation (from the TOC or another page) opens it too.
  if (hash !== seenHash) {
    setSeenHash(hash);
    if (hash === SIMULATION_HASH) setSimulationOpen(true);
  }

  // The route loads lazily, so the browser's own jump to the anchor misses; redo it.
  useEffect(() => {
    if (!hash) return;
    document.getElementById(safeDecode(hash.slice(1)))?.scrollIntoView();
  }, [hash]);

  // Following the TOC link again after closing the section reopens it (the hash stays the same).
  function handleNavigate(id: string) {
    if (`#${id}` === SIMULATION_HASH) setSimulationOpen(true);
  }

  return (
    <main className="container-page pb-24 pt-10 lg:pt-14">
      <Seo
        title="Bilimsel API · ElementAPI"
        description="Element ve bileşik uçları, sıralama, aralık süzgeci, CSV, karşılaştırma, istatistik, molar kütle ve denklem denkleştirme. Örnekler sayfada çalışır, anahtar gerekmez."
        path="/docs"
        jsonLd={{
          "@type": "WebAPI",
          name: "ElementAPI",
          isAccessibleForFree: true,
          url: `${origin}/docs`,
          documentation: `${origin}/docs`,
          description:
            "Element ve bileşik verilerine ücretsiz erişim sağlayan bilimsel REST API.",
          provider: {
            "@type": "Organization",
            name: "ElementAPI",
            url: origin,
          },
        }}
      />

      <PageHeader
        eyebrow="API dokümanları"
        title="Deneme tezgâhı"
        lead={
          <>
            Bilimsel API ücretsiz. Hesap açmadan istek gönder, yanıtı oku, kodu kopyala. Ürün
            özeti için{" "}
            <Link to="/developers" className="text-link">
              API sayfası
            </Link>
            , terimler için{" "}
            <Link to="/sozluk" className="text-link">
              sözlük
            </Link>
            .
          </>
        }
        actions={
          <Button asChild variant="outline">
            <a href="/openapi.json">
              <FileJson strokeWidth={1.75} />
              OpenAPI
            </a>
          </Button>
        }
      />

      <div className="mt-10 grid gap-10 lg:mt-14 lg:grid-cols-[12.5rem_minmax(0,1fr)] lg:gap-14">
        <aside className="hidden lg:block">
          <div className="sticky top-24 max-h-[calc(100dvh-8rem)] overflow-y-auto pb-6">
            <DocsToc groups={visibleOutline} activeId={activeId} onNavigate={handleNavigate} />
          </div>
        </aside>

        <div className="min-w-0">
          <Disclosure
            className="mb-12 rounded-lg border border-line bg-surface px-4 lg:hidden"
          >
            <DisclosureTrigger>Bu sayfada</DisclosureTrigger>
            <DisclosureContent>
              <div className="pt-1 pb-5">
                <DocsToc groups={visibleOutline} activeId={activeId} onNavigate={handleNavigate} />
              </div>
            </DisclosureContent>
          </Disclosure>

          <div>
            <ApiPlayground />
            <ReferenceSection />
            <ExampleSections />
            <EtagSection />
            <ParametersSection />
            <SummarySection />
            <ErrorsSection />
            <EnglishSection />
            {ACCOUNTS_ENABLED && (
              <>
                <KeyedEndpointsSection />
                <WebhooksSection />
                <SimulationSection open={simulationOpen} onOpenChange={setSimulationOpen} />
              </>
            )}
          </div>
        </div>
      </div>
    </main>
  );
}
