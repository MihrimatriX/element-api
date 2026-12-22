import { useState, type ReactNode } from "react";
import { Link } from "react-router-dom";
import { Loader2, Send } from "lucide-react";
import { Button } from "@/components/ui/button";
import { CodeBlock } from "@/components/ui/code-block";
import { Field } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import {
  NativeSelect,
  NativeSelectOptGroup,
  NativeSelectOption,
} from "@/components/ui/native-select";
import { Section } from "@/components/ui/section";
import { ACCOUNTS_ENABLED, publicApiUrl } from "@/config";
import { API_KEY_ENV, catalogQuery, requestSnippets } from "@/services/apiDocs";
import { track } from "@/services/diagnostics";
import { sessionUser } from "@/services/webSession";
import {
  IRON_PATH,
  SCIENCE_ENDPOINTS,
  SIMULATION_ENDPOINTS,
  WATER_PATH,
  findEndpoint,
  isSciencePath,
} from "./endpoints";
import { InlineCode } from "./InlineCode";
import { ResponsePanel } from "./ResponsePanel";
import { useApiRequest } from "./useApiRequest";

/** Explains whether the selected request needs a key and where it comes from. */
function keyHint(path: string, keyed: boolean, signedIn: boolean): ReactNode {
  if (isSciencePath(path)) return "Ücretsiz. Hesap veya API anahtarı gerekmez.";
  if (!keyed) return "Bu v1 ucu anahtar istemez.";
  if (signedIn) return "Burada oturumunla gönderilir; kendi kodunda API anahtarı gerekir.";
  return (
    <>
      Bu uç için{" "}
      <Link to="/account" className="text-link">
        hesap sayfasından
      </Link>{" "}
      API anahtarı oluştur.
    </>
  );
}

/**
 * Interactive request bench of /docs: pick a request, read it as curl,
 * JavaScript or Python, send it and inspect status, ETag and JSON. Revalidates
 * with If-None-Match to show a 304. Every manual send is tracked as
 * `api_example_run`.
 */
export function ApiPlayground() {
  const [selection, setSelection] = useState(IRON_PATH);
  const [search, setSearch] = useState("");
  const [fields, setFields] = useState("");
  const [pageSize, setPageSize] = useState(5);
  const [page, setPage] = useState(1);
  const custom = selection === "elements" || selection === "compounds";
  const path = custom ? catalogQuery(selection, search, fields, pageSize, page) : selection;
  const signedIn = ACCOUNTS_ENABLED && sessionUser() !== null;
  const { response, error, pending, send, sentPath } = useApiRequest(IRON_PATH);
  const keyed = findEndpoint(path)?.keyed ?? false;
  const canRevalidate = !pending && response?.path === path && Boolean(response.etag);
  const pageInfo = custom && response?.path === path && response.status === 200
    ? (response.body as { info?: { count: number; pages: number } } | null)?.info
    : undefined;

  function run(target: string, extraHeaders: Record<string, string> = {}) {
    track("api_example_run");
    send(target, extraHeaders);
  }

  function runPreset(target: string) {
    setSelection(target);
    run(target);
  }

  function changePage(target: number) {
    if (selection !== "elements" && selection !== "compounds") return;
    setPage(target);
    run(catalogQuery(selection, search, fields, pageSize, target));
  }

  return (
    <Section
      id="playground"
      title="Canlı istek"
      description="Hazır bir isteği dene veya kendi sorgunu oluştur. Kod örneği seçimlerine göre güncellenir."
    >
      <form className="panel grid grid-cols-1 gap-5 p-4 sm:p-5" onSubmit={(event) => {
        event.preventDefault();
        if (!pending) run(path);
      }}>
        <Field label="GET isteği" hint={keyHint(path, keyed, signedIn)}>
          <NativeSelect value={selection} onChange={(event) => {
            setSelection(event.target.value);
            setFields("");
            setPage(1);
          }}>
            <NativeSelectOptGroup label="Kendi sorgunu oluştur">
              <NativeSelectOption value="elements">Element ara</NativeSelectOption>
              <NativeSelectOption value="compounds">Bileşik ara</NativeSelectOption>
            </NativeSelectOptGroup>
            <NativeSelectOptGroup label="v2 bilimsel">
              {SCIENCE_ENDPOINTS.map((endpoint) => (
                <NativeSelectOption key={endpoint.path} value={endpoint.path}>
                  {endpoint.label}
                </NativeSelectOption>
              ))}
            </NativeSelectOptGroup>
            {ACCOUNTS_ENABLED && (
              <NativeSelectOptGroup label="v1 kredi simülasyonu">
                {SIMULATION_ENDPOINTS.map((endpoint) => (
                  <NativeSelectOption key={endpoint.path} value={endpoint.path}>
                    {endpoint.keyed ? `${endpoint.label} (anahtar)` : endpoint.label}
                  </NativeSelectOption>
                ))}
              </NativeSelectOptGroup>
            )}
          </NativeSelect>
        </Field>
        {custom && (
          <div className="grid grid-cols-1 gap-4 sm:grid-cols-[minmax(0,1fr)_9rem]">
            <Field label="Aranacak değer" hint="Boş bırakırsan tüm kayıtlar listelenir.">
              <Input
                type="search"
                maxLength={120}
                placeholder={selection === "elements" ? "Bakır, Cu, 29" : "Su, H₂O, 962"}
                value={search}
                onChange={(event) => { setSearch(event.target.value); setPage(1); }}
              />
            </Field>
            <Field label="Sayfa boyutu">
              <NativeSelect value={pageSize} onChange={(event) => {
                setPageSize(Number(event.target.value));
                setPage(1);
              }}>
                {[5, 10, 30, 100].map((n) => (
                  <NativeSelectOption key={n} value={String(n)}>{n}</NativeSelectOption>
                ))}
              </NativeSelect>
            </Field>
            <Field className="sm:col-span-2" label="Yanıt alanları" hint="Alanları virgülle ayır. Boş bırakırsan özet gelir.">
              <Input
                maxLength={2048}
                spellCheck={false}
                placeholder={selection === "elements" ? "symbol,names.tr" : "slug,names.tr,display_formula"}
                value={fields}
                onChange={(event) => { setFields(event.target.value); setPage(1); }}
              />
            </Field>
          </div>
        )}
        <div className="flex flex-wrap items-center gap-2">
          <span className="mr-1 text-[13px] text-ink-3">Hızlı örnek</span>
          <Button type="button" size="sm" variant="secondary" onClick={() => runPreset(IRON_PATH)}>
            Demir
          </Button>
          <Button type="button" size="sm" variant="secondary" onClick={() => runPreset(WATER_PATH)}>
            Su
          </Button>
          <div className="mt-2 flex w-full flex-wrap gap-2 sm:mt-0 sm:ml-auto sm:w-auto">
            <Button
              type="button"
              variant="outline"
              disabled={!canRevalidate}
              onClick={() => run(path, { "If-None-Match": response?.etag ?? "" })}
            >
              Aynı ETag ile sor
            </Button>
            <Button type="submit" disabled={pending}>
              {pending ? (
                <Loader2 aria-hidden="true" strokeWidth={1.75} className="animate-spin" />
              ) : (
                <Send aria-hidden="true" strokeWidth={1.75} />
              )}
              İsteği gönder
            </Button>
          </div>
        </div>
      </form>

      <div className="mt-4 grid grid-cols-1 gap-4">
        <CodeBlock samples={requestSnippets(publicApiUrl(path), keyed)} />
        {keyed && (
          <p className="text-[13px] leading-5 text-ink-3">
            Anahtarı koda yazma: örnekler onu <InlineCode>{API_KEY_ENV}</InlineCode>{" "}
            ortam değişkeninden okur. Oturum açtıysan tezgâh isteği oturumunla gönderir.
          </p>
        )}
        {pageInfo && (
          <div className="flex flex-wrap items-center gap-2">
            <span role="status" className="mr-auto text-sm text-ink-2">
              {pageInfo.count === 0 ? "Kayıt bulunamadı." : `${pageInfo.count} kayıt · Sayfa ${page} / ${pageInfo.pages}`}
            </span>
            {pageInfo.pages > 1 && (
              <>
                <Button size="sm" variant="outline" disabled={pending || page === 1} onClick={() => changePage(page - 1)}>Önceki</Button>
                <Button size="sm" variant="outline" disabled={pending || page >= pageInfo.pages} onClick={() => changePage(page + 1)}>Sonraki</Button>
              </>
            )}
          </div>
        )}
        {sentPath === path ? (
          <ResponsePanel
            response={response}
            error={error}
            pending={pending}
            onRetry={() => run(path)}
          />
        ) : (
          <p className="text-sm text-ink-2">Yanıtı görmek için isteği gönder.</p>
        )}
      </div>
    </Section>
  );
}
