import { Link } from "react-router-dom";
import { CodeBlock } from "@/components/ui/code-block";
import {
  Disclosure,
  DisclosureContent,
  DisclosureTrigger,
} from "@/components/ui/disclosure";
import { KeyValue } from "@/components/ui/key-value";
import { Section } from "@/components/ui/section";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { publicApiUrl } from "@/config";
import { DefinitionRows } from "./DefinitionRows";
import { proseClass } from "./docText";
import { EndpointGroups } from "./EndpointGroups";
import {
  COMPOUND_PROPERTIES,
  ELEMENT_PROPERTIES,
  QUERY_PARAMETERS,
  examplesOf,
  type ApiProperty,
  type ExampleSection,
} from "./endpoints";
import { ExampleRequests } from "./ExampleRequests";
import { InlineCode } from "./InlineCode";

const ETAG_PATH = "/api/v2/elements/fe?fields=symbol,names";

/** Every route by group, the machine-readable contracts and the identifier rules. */
export function ReferenceSection() {
  return (
    <Section
      id="reference"
      title="v2 referans"
      description="Bütün yollar GET ve HEAD ile çalışır, hiçbiri anahtar istemez."
    >
      <div className="grid grid-cols-1 gap-6">
        <EndpointGroups />
        <p className={proseClass}>
          Tam kayıt şemaları:{" "}
          <a href="/schema/elements.schema.json" className="text-link">
            Element JSON Schema
          </a>
          ,{" "}
          <a href="/schema/compounds.schema.json" className="text-link">
            Bileşik JSON Schema
          </a>{" "}
          ve{" "}
          <a href="/openapi.json" className="text-link">
            v2 OpenAPI
          </a>
          . Alan seçimi bazı anahtarları düşürür; şema “her özet yanıt bunu
          içerir” demez. Eksik değer <InlineCode>null</InlineCode> kalır, sıfır
          yapılmaz. Ayrıca:{" "}
          <Link to="/data" className="text-link">
            veri kapsamı
          </Link>{" "}
          ve{" "}
          <Link to="/developers" className="text-link">
            API ürün özeti
          </Link>
          .
        </p>
        <KeyValue
          items={[
            {
              label: "Element kimliği",
              value: (
                <>
                  <InlineCode>fe</InlineCode>, <InlineCode>26</InlineCode> veya{" "}
                  <InlineCode>fe-26</InlineCode>
                </>
              ),
            },
            {
              label: "Bileşik kimliği",
              value: (
                <>
                  Slug (<InlineCode>h2o</InlineCode>, <InlineCode>nacl</InlineCode>,{" "}
                  <InlineCode>aspirin</InlineCode>) veya PubChem CID (
                  <InlineCode>2244</InlineCode> aspirin)
                </>
              ),
            },
            {
              label: "v1 mağaza SKU’su",
              value: "Bilimsel katalog değildir; v2 kimliği yerine kullanma.",
            },
          ]}
        />
      </div>
    </Section>
  );
}

const EXAMPLE_TOPICS: readonly { id: ExampleSection; title: string; description: string }[] = [
  {
    id: "examples",
    title: "Tek kayıt",
    description: "Bir elementi veya bileşiği oku, yalnız gereken alanları al, komşularına ve bileşiklerine geç.",
  },
  {
    id: "lists",
    title: "Listeler",
    description: "Sırala, aralıkla süz, kayıtları tek tek seç veya listeyi CSV olarak al.",
  },
  {
    id: "analysis",
    title: "Karşılaştırma ve istatistik",
    description: "Elementleri yan yana koy; bir özelliğin dağılımını ve element sıralamasını gör.",
  },
  {
    id: "search",
    title: "Arama ve sınıflama",
    description: "İki katalogda birden ara veya süzgeçlerin alabileceği değerleri listele.",
  },
  {
    id: "tools",
    title: "Molar kütle ve denkleştirme",
    description: "Formül ve denklem okuyan iki hesap ucu. Kendi formülünü yazmak için canlı istekte “Molar kütle hesapla” veya “Denklem denkleştir” seç.",
  },
];

/** One section per topic, each with switchable examples that run in place. */
export function ExampleSections() {
  return EXAMPLE_TOPICS.map(({ id, title, description }) => (
    <Section key={id} id={id} title={title} description={description}>
      <ExampleRequests label={`${title} örnekleri`} examples={examplesOf(id)} />
    </Section>
  ));
}

/** Weak ETags, the one-hour cache and conditional requests answered with 304. */
export function EtagSection() {
  const url = publicApiUrl(ETAG_PATH);
  return (
    <Section id="etag" title="ETag ve 304">
      <p className={proseClass}>
        Başarılı v2 yanıtı zayıf ETag ve{" "}
        <InlineCode>Cache-Control: public, max-age=3600</InlineCode> taşır. Aynı
        gövdenin parmak izini <InlineCode>If-None-Match</InlineCode> ile geri
        gönderirsen 304 gelir; JSON yok. Farklı <InlineCode>fields</InlineCode>{" "}
        farklı ETag üretir. Rastgele kayıt uçları önbelleğe alınmaz ve ETag taşımaz. CORS her kökene açıktır;{" "}
        <InlineCode>ETag</InlineCode>, <InlineCode>Link</InlineCode>,{" "}
        <InlineCode>X-Total-Count</InlineCode>, <InlineCode>Retry-After</InlineCode> ve{" "}
        <InlineCode>X-Request-Id</InlineCode> tarayıcıdan okunabilir.
      </p>
      <CodeBlock
        className="mt-5"
        title="Önce başlığı al, sonra aynı ETag ile sor"
        code={`url="${url}"
etag=$(curl -fsS -D - -o /dev/null "$url" | awk 'tolower($1) == "etag:" {print $2}' | tr -d '\\r')
curl -sS -i -H "If-None-Match: $etag" "$url"`}
      />
    </Section>
  );
}

/** A closed list of property keys with their Turkish name and unit. */
function PropertyKeys({ title, properties }: { title: string; properties: readonly ApiProperty[] }) {
  return (
    <Disclosure className="rounded-xl border border-line bg-surface px-5 shadow-xs sm:px-6">
      <DisclosureTrigger className="py-4">
        {title} ({properties.length})
      </DisclosureTrigger>
      <DisclosureContent>
        <div className="border-t border-line pt-1 pb-3">
          <Table>
            <TableHeader>
              <TableRow className="hover:bg-transparent">
                <TableHead>Anahtar</TableHead>
                <TableHead>Özellik</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {properties.map(({ key, label, unit }) => (
                <TableRow key={key}>
                  <TableCell>
                    <code className="font-mono text-[13px] text-ink">{key}</code>
                  </TableCell>
                  <TableCell>{unit ? `${label}, ${unit}` : label}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </DisclosureContent>
    </Disclosure>
  );
}

/** Query parameters of the v2 API, where each applies, and the property keys sorting and ranges take. */
export function ParametersSection() {
  return (
    <Section
      id="parameters"
      title="Parametreler"
      description="Tanınmayan parametre yok sayılır. Tanınmayan bir _min veya _max ise 400 döner, çünkü yazım hatası süzülmemiş liste verirdi."
    >
      <DefinitionRows
        rows={QUERY_PARAMETERS.map(({ name, scope, meaning }) => ({
          key: name,
          term: name,
          note: scope,
          text: meaning,
        }))}
      />
      <p className={`${proseClass} mt-8`}>
        <InlineCode>sort</InlineCode>, <InlineCode>_min</InlineCode> ve{" "}
        <InlineCode>_max</InlineCode> aşağıdaki anahtarlarla çalışır. Element anahtarları
        karşılaştırma ve istatistik uçlarında da geçerlidir.
      </p>
      <div className="mt-4 grid gap-3">
        <PropertyKeys title="Element özellikleri" properties={ELEMENT_PROPERTIES} />
        <PropertyKeys title="Bileşik özellikleri" properties={COMPOUND_PROPERTIES} />
      </div>
    </Section>
  );
}
