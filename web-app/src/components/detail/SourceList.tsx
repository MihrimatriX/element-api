import { ExternalLink } from "@/components/ui/external-link";
import { licenseLabel } from "./sourceText";

/** A source with its licence; sources without one (editorial reading) show only their name. */
export interface SourceRow {
  name: string;
  /** Where the source is, or how often it is quoted. */
  detail: string;
  url?: string;
  license?: string;
  license_url?: string;
}

/** Sources one below the other: the name, linked when there is one address, and the linked licence. */
export function SourceList({ sources }: { sources: readonly SourceRow[] }) {
  return (
    <ul className="panel divide-y divide-line">
      {sources.map((source) => (
        <li
          key={source.url ?? source.name}
          className="grid gap-1 p-5 sm:grid-cols-2 sm:items-baseline sm:gap-6"
        >
          <p className="min-w-0 text-[15px] text-ink">
            {source.url ? (
              <ExternalLink href={source.url}>{source.name}</ExternalLink>
            ) : (
              source.name
            )}
            <span className="mt-0.5 block text-xs text-ink-3">{source.detail}</span>
          </p>
          {source.license && source.license_url && (
            <p className="min-w-0 text-[15px] text-ink-2">
              <span className="sr-only">Lisans: </span>
              <ExternalLink href={source.license_url}>
                {licenseLabel(source.license)}
              </ExternalLink>
            </p>
          )}
        </li>
      ))}
    </ul>
  );
}
