import type { ReactNode } from "react";

/** One row: what is defined, a short note next to it and the explanation. */
export interface DefinitionRow {
  key: string | number;
  term: ReactNode;
  note: ReactNode;
  text: ReactNode;
}

/** Reference list (parameters, errors): three columns from `lg`, stacked below it so the explanation never hides behind a sideways scroll. */
export function DefinitionRows({ rows }: { rows: readonly DefinitionRow[] }) {
  return (
    <dl className="panel px-5 py-1 sm:px-6">
      {rows.map((row) => (
        <div
          key={row.key}
          className="grid grid-cols-1 gap-x-6 gap-y-1.5 border-b border-line py-4 last:border-0 lg:grid-cols-[minmax(0,19rem)_minmax(0,1fr)]"
        >
          <dt className="min-w-0">
            <span className="block font-mono text-[13px] leading-6 break-words text-ink">
              {row.term}
            </span>
            <span className="block text-[13px] leading-6 break-words text-ink-3">{row.note}</span>
          </dt>
          {/* No ligatures: Geist draws -> as an arrow, and the reader has to type what is shown. */}
          <dd className="min-w-0 text-sm leading-6 break-words text-ink-2 [font-variant-ligatures:none]">
            {row.text}
          </dd>
        </div>
      ))}
    </dl>
  );
}
