import { useCallback, useEffect, useId, useState, type FormEvent } from "react";
import { CircleAlert, Webhook } from "lucide-react";
import { Button } from "@/components/ui/button";
import { ChipGroup, type ChipOption } from "@/components/ui/chip-group";
import { ConfirmDialog } from "@/components/ui/confirm-dialog";
import { Field } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import { Notice } from "@/components/ui/notice";
import { Skeleton } from "@/components/ui/skeleton";
import { toast } from "@/components/ui/toast";
import { apiError } from "../../lib/apiError";
import { webhookService, type WebhookRow } from "../../services/api";
import { webhookUrlProblem } from "./model";

type HooksState =
  | { status: "loading" }
  | { status: "error" }
  | { status: "ready"; hooks: WebhookRow[] };

type WebhookEvent = "order.updated" | "price.updated";

/** The events a webhook can subscribe to; both are delivered. */
const EVENT_OPTIONS: readonly ChipOption<WebhookEvent>[] = [
  { value: "order.updated", label: <span className="font-mono">order.updated</span> },
  { value: "price.updated", label: <span className="font-mono">price.updated</span> },
];

/** What a new webhook subscribes to until the user chooses otherwise. */
const DEFAULT_EVENTS: WebhookEvent[] = ["order.updated"];

/**
 * Webhooks of the account: register an HTTPS URL with an HMAC secret for order
 * and/or price events, list them, and delete one after a confirmation.
 */
export function WebhooksPanel() {
  const headingId = useId();
  const [state, setState] = useState<HooksState>({ status: "loading" });
  const [url, setUrl] = useState("");
  const [secret, setSecret] = useState("");
  const [events, setEvents] = useState<WebhookEvent[]>(DEFAULT_EVENTS);
  const [urlError, setUrlError] = useState<string | null>(null);
  const [eventsError, setEventsError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState<string | null>(null);

  const reload = useCallback(
    () =>
      webhookService.list().then(
        (hooks) => setState({ status: "ready", hooks: hooks ?? [] }),
        () => setState({ status: "error" }),
      ),
    [],
  );
  useEffect(() => {
    void reload();
  }, [reload]);

  async function register(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const problem = webhookUrlProblem(url);
    const eventsProblem = events.length === 0 ? "En az bir olay seç." : null;
    setUrlError(problem);
    setEventsError(eventsProblem);
    if (problem || eventsProblem) return;

    setBusy(true);
    setFailure(null);
    try {
      await webhookService.create(url.trim(), events, secret);
      toast("Webhook kaydedildi", { tone: "success" });
      setUrl("");
      setSecret("");
      setEvents(DEFAULT_EVENTS);
      await reload();
    } catch (error) {
      setFailure(apiError(error, "İşlem tamamlanamadı. Lütfen yeniden deneyin."));
    } finally {
      setBusy(false);
    }
  }

  async function remove(hook: WebhookRow) {
    try {
      await webhookService.remove(hook.id);
    } catch (error) {
      toast("Webhook silinemedi", {
        tone: "danger",
        description: apiError(error, "Lütfen yeniden deneyin."),
      });
      throw error;
    }
    toast("Webhook silindi", { tone: "success" });
    await reload();
  }

  return (
    <section aria-labelledby={headingId} className="panel flex flex-col">
      <header className="border-b border-line px-5 py-4">
        <h3 id={headingId} className="text-base font-semibold text-ink">
          Webhook
        </h3>
        <p className="mt-1 text-[13px] leading-5 text-ink-3">
          HTTPS URL. İmza: <code className="font-mono text-ink-2">X-Element-Signature</code>{" "}
          HMAC-SHA256.
        </p>
      </header>

      <div className="grid gap-5 p-5">
        <form onSubmit={register} noValidate className="grid gap-4">
          <Field label="URL" error={urlError}>
            <Input
              type="url"
              inputMode="url"
              placeholder="https://…"
              value={url}
              onChange={(event) => {
                setUrl(event.target.value);
                setUrlError(null);
              }}
            />
          </Field>
          <Field label="Gizli anahtar" hint="İmzayı doğrulamak için sunucunda aynı değeri kullan.">
            <Input
              type="password"
              autoComplete="new-password"
              value={secret}
              onChange={(event) => setSecret(event.target.value)}
            />
          </Field>
          <div className="grid gap-2">
            <p className="text-sm font-medium text-ink">Olaylar</p>
            <ChipGroup
              type="multiple"
              label="Webhook olayları"
              options={EVENT_OPTIONS}
              value={events}
              onValueChange={(next) => {
                setEvents(next);
                setEventsError(null);
              }}
            />
            <p className="text-[13px] leading-5 text-ink-3">
              Sipariş durumu değişince, fiyatlar değişince (yaklaşık 15 saniyede bir) ya da ikisi.
            </p>
            {eventsError && (
              <p role="alert" className="flex items-start gap-1.5 text-[13px] leading-5 text-danger">
                <CircleAlert aria-hidden="true" strokeWidth={1.75} className="mt-0.5 size-3.5 shrink-0" />
                {eventsError}
              </p>
            )}
          </div>
          <div className="flex justify-end">
            <Button type="submit" variant="outline" disabled={busy} aria-busy={busy || undefined}>
              Kaydet
            </Button>
          </div>
        </form>

        {failure && <Notice tone="danger">{failure}</Notice>}
        <HookList state={state} onRetry={() => void reload()} onRemove={remove} />
      </div>
    </section>
  );
}

interface HookListProps {
  state: HooksState;
  onRetry: () => void;
  onRemove: (hook: WebhookRow) => Promise<void>;
}

/** Registered webhooks with their events; each can be deleted after a confirmation. */
function HookList({ state, onRetry, onRemove }: HookListProps) {
  if (state.status === "loading")
    return <Skeleton className="h-12" aria-hidden="true" />;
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
        Webhook listesi yüklenemedi.
      </Notice>
    );
  if (state.hooks.length === 0)
    return (
      <p className="flex items-center gap-2 text-sm text-ink-3">
        <Webhook aria-hidden="true" strokeWidth={1.75} className="size-4" />
        Kayıtlı webhook yok.
      </p>
    );

  return (
    <ul className="divide-y divide-line border-y border-line">
      {state.hooks.map((hook) => (
        <li key={hook.id} className="flex items-center justify-between gap-3 py-3">
          <div className="min-w-0">
            <p className="font-mono text-[13px] break-all text-ink">{hook.url}</p>
            <p className="mt-0.5 font-mono text-xs text-ink-3">{hook.events?.join(", ")}</p>
          </div>
          <ConfirmDialog
            title="Webhook silinsin mi?"
            description={`${hook.url} adresine artık bildirim gönderilmez.`}
            confirmLabel="Sil"
            onConfirm={() => onRemove(hook)}
            trigger={
              <Button variant="ghost" size="xs">
                Sil
              </Button>
            }
          />
        </li>
      ))}
    </ul>
  );
}
