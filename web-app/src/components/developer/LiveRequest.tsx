import { Loader2, Play } from "lucide-react";
import { API_SAMPLE_PATH as SAMPLE_PATH, API_SAMPLE_RESPONSE } from "@/components/landing/apiSample";
import { Button } from "@/components/ui/button";
import { CodeBlock } from "@/components/ui/code-block";
import { publicApiUrl } from "@/config";
import { jsonSource } from "@/lib/highlightJson";
import { requestSnippets } from "@/services/apiDocs";
import { track } from "@/services/diagnostics";
import { MethodBadge } from "./MethodBadge";
import { ResponsePanel } from "./ResponsePanel";
import { useApiRequest } from "./useApiRequest";

// Keep the offline preview and the landing page on the same tested projection.
const OFFLINE_SAMPLE = jsonSource(API_SAMPLE_RESPONSE);

interface LiveRequestProps {
  /** Request to show; without it the iron sample, which also loads on mount and has an offline answer. */
  path?: string;
  /** Accessible name of the console. */
  label?: string;
}

/**
 * Request console: one GET as curl, JavaScript and Python, and its live response
 * (status, ETag, body). "Çalıştır" sends it. Used as the hero of /developers and
 * for every runnable example.
 */
export function LiveRequest({ path = SAMPLE_PATH, label = "Canlı örnek" }: LiveRequestProps) {
  const isHero = path === SAMPLE_PATH;
  const { response, error, pending, send, sentPath } = useApiRequest(isHero ? path : null);

  function run() {
    track("api_example_run");
    send(path);
  }

  let caption = "";
  if (error) caption = "API’ye ulaşılamadı. Kayıtlı bir örnek gösteriliyor.";
  else if (response?.status === 200) caption = "Canlı API yanıtı.";

  return (
    <section aria-label={label} className="grid min-w-0 grid-cols-1 gap-3">
      <div className="flex items-center gap-3 rounded-lg border border-line-strong bg-surface py-1.5 pr-1.5 pl-3 shadow-sm">
        <MethodBadge method="GET" />
        <code className="min-w-0 flex-1 truncate font-mono text-[13px] text-ink">
          {path}
        </code>
        <Button size="sm" onClick={run} disabled={pending}>
          {pending ? (
            <Loader2 aria-hidden="true" strokeWidth={1.75} className="animate-spin" />
          ) : (
            <Play aria-hidden="true" strokeWidth={1.75} />
          )}
          Çalıştır
        </Button>
      </div>
      <CodeBlock samples={requestSnippets(publicApiUrl(path))} />
      {sentPath !== null && (
        <ResponsePanel
          response={response}
          error={error}
          pending={pending}
          onRetry={run}
          maxHeight={300}
          fallback={
            isHero && (
              <CodeBlock title="Örnek yanıt · çevrimdışı" language="json" code={OFFLINE_SAMPLE} />
            )
          }
        />
      )}
      {isHero && <p className="min-h-5 text-[13px] text-ink-3">{caption}</p>}
    </section>
  );
}
