import { Section } from "@/components/ui/section";
import { formatRetrievedAt, type SourceLink } from "./record";
import { SourceList } from "./SourceList";

const hostOf = (url: string) => {
  try {
    return new URL(url).hostname.replace(/^www\./, "");
  } catch {
    return url;
  }
};

/** "Kaynaklar ve veri kapsamı": retrieval date and every source of the record with its licence. */
export function RecordSources({
  sources,
  retrievedAt,
}: {
  sources: SourceLink[];
  /** `provenance.retrieved_at`: an ISO date, or "catalog" for the offline copy. */
  retrievedAt: unknown;
}) {
  const date = formatRetrievedAt(retrievedAt);
  return (
    <Section
      id="sources"
      title="Kaynaklar ve veri kapsamı"
      description={
        date
          ? `Bilimsel veri ${date} tarihinde alındı. Türkçe anlatım editöryeldir; sayısal verinin kaynakları ve lisansları aşağıda.`
          : "Bu kayıt çevrimdışı katalog kopyasından gösteriliyor. Türkçe anlatım editöryeldir; sayısal verinin kaynakları ve lisansları aşağıda."
      }
    >
      <SourceList
        sources={sources.map((source) => ({
          ...source,
          detail: source.url ? hostOf(source.url) : "Alıntılandı; bağlantısı alıntının yanında",
        }))}
      />
    </Section>
  );
}
