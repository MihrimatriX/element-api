import { ScrollText } from "lucide-react";
import { Button } from "@/components/ui/button";
import { EmptyState } from "@/components/ui/empty-state";
import { Formula } from "@/components/ui/formula";
import { Notice } from "@/components/ui/notice";
import { Skeleton } from "@/components/ui/skeleton";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { cn } from "@/lib/utils";
import { formatDateTime, formatGrams, formatSigned } from "../../lib/format";
import type { LedgerEntry, OrderRow } from "../../services/api";
import type { ElementItem } from "../../services/elementData";
import { panelTableClass } from "./classes";
import type { LedgerState } from "./data";
import { describeLedgerEntry, trendOf, type Trend } from "./model";

const amountClass: Record<Trend, string> = {
  up: "text-success",
  down: "text-danger",
  flat: "text-ink-3",
};

interface LedgerTableProps {
  state: LedgerState;
  elements: readonly ElementItem[];
  /** Orders already on the page; a purchase line takes its compound formula from its order. */
  orders: readonly OrderRow[];
  onRetry: () => void;
  onLoadMore: () => void;
}

/**
 * The wallet's KREDI movements, newest first: what happened, to which product, when and by
 * how much (signed and coloured). Older lines come a page at a time through the button under
 * the table. Handles its own loading, error and empty states.
 */
export function LedgerTable({ state, elements, orders, onRetry, onLoadMore }: LedgerTableProps) {
  if (state.status === "loading")
    return (
      <div className="panel divide-y divide-line px-4" aria-hidden="true">
        {[0, 1, 2].map((index) => (
          <div key={index} className="flex items-center gap-4 py-3.5">
            <Skeleton className="h-5 w-24" />
            <Skeleton className="h-4 w-28" />
            <Skeleton className="ml-auto h-4 w-20" />
          </div>
        ))}
      </div>
    );

  if (state.status === "error")
    return (
      <Notice
        tone="danger"
        action={
          <Button variant="outline" size="sm" onClick={onRetry}>
            Yeniden dene
          </Button>
        }
      >
        Kredi hareketleri yüklenemedi.
      </Notice>
    );

  if (state.rows.length === 0)
    return (
      <EmptyState icon={ScrollText} title="Henüz hareket yok">
        Hoş geldin kredisi, alışlar, iadeler ve satışlar burada listelenir.
      </EmptyState>
    );

  return (
    <>
      <div className={cn("panel overflow-hidden", panelTableClass)}>
        <Table>
          <TableHeader>
            <TableRow className="hover:bg-transparent">
              <TableHead>İşlem</TableHead>
              <TableHead className="hidden text-right sm:table-cell">Miktar</TableHead>
              <TableHead className="hidden md:table-cell">Tarih</TableHead>
              <TableHead className="text-right">Tutar, kredi</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {state.rows.map((entry) => (
              <LedgerRowView key={entry.id} entry={entry} elements={elements} orders={orders} />
            ))}
          </TableBody>
        </Table>
      </div>
      {state.more === "error" && (
        <Notice tone="danger" className="mt-3">
          Daha eski hareketler yüklenemedi.
        </Notice>
      )}
      {state.nextCursor && (
        <div className="mt-3 flex justify-center">
          <Button
            variant="outline"
            size="sm"
            onClick={onLoadMore}
            disabled={state.more === "loading"}
          >
            {state.more === "loading" ? "Yükleniyor…" : "Daha eski hareketler"}
          </Button>
        </div>
      )}
    </>
  );
}

/** One movement: kind with its product and note, grams, time and the signed amount. */
function LedgerRowView({
  entry,
  elements,
  orders,
}: {
  entry: LedgerEntry;
  elements: readonly ElementItem[];
  orders: readonly OrderRow[];
}) {
  const info = describeLedgerEntry(entry, elements, orders);
  const when = formatDateTime(entry.createdAt);
  return (
    <TableRow>
      <TableCell>
        <div className="flex items-baseline gap-2">
          <span className="font-semibold text-ink">{info.label}</span>
          {info.product && <Formula value={info.product.formula} className="text-ink-2" />}
          {info.product && (
            <span className="hidden truncate text-[13px] text-ink-3 sm:inline">
              {info.product.elementName}
            </span>
          )}
        </div>
        <p className="mt-0.5 font-mono text-xs break-all text-ink-3">
          {info.note}
          {/* The date column is hidden on narrow screens, so the time moves under the label there. */}
          <time dateTime={entry.createdAt} className="block md:hidden">
            {when}
          </time>
        </p>
      </TableCell>
      <TableCell className="hidden text-right font-mono text-ink tabular sm:table-cell">
        {entry.grams == null ? "—" : formatGrams(entry.grams, 4)}
      </TableCell>
      <TableCell className="hidden whitespace-nowrap text-ink-2 md:table-cell">
        <time dateTime={entry.createdAt}>{when}</time>
      </TableCell>
      <TableCell
        className={cn(
          "text-right font-mono whitespace-nowrap tabular",
          amountClass[trendOf(entry.deltaElx)],
        )}
      >
        {formatSigned(entry.deltaElx)}
      </TableCell>
    </TableRow>
  );
}
