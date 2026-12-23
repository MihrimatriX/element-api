import { useState, type ReactNode } from "react";
import { Link } from "react-router-dom";
import { Loader2, Send } from "lucide-react";
import { Button } from "@/components/ui/button";
import { CodeBlock } from "@/components/ui/code-block";
import {
  Disclosure,
  DisclosureContent,
  DisclosureTrigger,
} from "@/components/ui/disclosure";
import { Field } from "@/components/ui/field";
import { Input } from "@/components/ui/input";
import {
  NativeSelect,
  NativeSelectOptGroup,
  NativeSelectOption,
} from "@/components/ui/native-select";
import { Section } from "@/components/ui/section";
import { ACCOUNTS_ENABLED, publicApiUrl } from "@/config";
import { cn } from "@/lib/utils";
import { API_KEY_ENV, catalogQuery, requestPath, requestSnippets } from "@/services/apiDocs";
import { track } from "@/services/diagnostics";
import { sessionUser } from "@/services/webSession";
import {
  DENSEST_PATH,
  IRON_PATH,
  REQUEST_FORMS,
  SCIENCE_ENDPOINTS,
  SIMULATION_ENDPOINTS,
  WATER_PATH,
  findEndpoint,
  isSciencePath,
  type RequestField,
  type RequestForm,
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

type FormValues = Readonly<Record<string, string>>;

function initialValues(form: RequestForm | undefined): FormValues {
  const fields = form ? [...form.fields, ...(form.more ?? [])] : [];
  return Object.fromEntries(fields.map((field) => [field.name, field.initial ?? ""]));
}

function formPath(form: RequestForm, values: FormValues, page: number): string {
  if (form.id !== "elements" && form.id !== "compounds") return requestPath(form.path, values);
  const { q, fields, pageSize, ...filters } = values;
  return catalogQuery(form.id, q, fields, Number(pageSize), page, filters);
}

const SPAN_CLASS = {
  2: "sm:col-span-2",
  3: "sm:col-span-3",
  4: "sm:col-span-4",
  6: "sm:col-span-6",
} as const;

interface FormFieldsProps {
  fields: readonly RequestField[];
  values: FormValues;
  onChange: (name: string, value: string) => void;
}

/** The inputs of one builder form on a six-column grid; one column on phones. */
function FormFields({ fields, values, onChange }: FormFieldsProps) {
  return (
    <div className="grid grid-cols-1 gap-4 sm:grid-cols-6">
      {fields.map((field) => (
        <Field
          key={field.name}
          label={field.label}
          hint={field.hint}
          required={field.required}
          className={cn("content-start", SPAN_CLASS[field.span ?? 3])}
        >
          {field.options ? (
            <NativeSelect
              value={values[field.name]}
              onChange={(event) => onChange(field.name, event.target.value)}
            >
              {field.options.map((option) => (
                <NativeSelectOption key={option.value} value={option.value}>
                  {option.label}
                </NativeSelectOption>
              ))}
            </NativeSelect>
          ) : (
            <Input
              maxLength={field.maxLength}
              spellCheck={false}
              inputMode={field.numeric ? "decimal" : undefined}
              placeholder={field.placeholder}
              value={values[field.name]}
              onChange={(event) => {
                const { value } = event.target;
                onChange(field.name, field.numeric ? value.replace(",", ".") : value);
              }}
            />
          )}
        </Field>
      ))}
    </div>
  );
}

/**
 * Interactive request bench of /docs: pick a request or fill in a form (list, search,
 * comparison, statistics, molar mass, balancing), read it as curl, JavaScript or Python,
 * send it and inspect status, ETag and body. Revalidates with If-None-Match to show a 304.
 * Every manual send is tracked as `api_example_run`.
 */
export function ApiPlayground() {
  const [selection, setSelection] = useState(IRON_PATH);
  const [values, setValues] = useState<FormValues>({});
  const [page, setPage] = useState(1);
  const form = REQUEST_FORMS.find((item) => item.id === selection);
  const path = form ? formPath(form, values, page) : selection;
  const signedIn = ACCOUNTS_ENABLED && sessionUser() !== null;
  const { response, error, pending, send, sentPath } = useApiRequest(IRON_PATH);
  const keyed = findEndpoint(path)?.keyed ?? false;
  const canRevalidate = !pending && response?.path === path && Boolean(response.etag);

  // Pager of a list answer. A CSV body has no info block, so the count comes from the header.
  const isListAnswer = form?.more && response?.path === path && response.status === 200;
  const count = isListAnswer
    ? ((response.body as { info?: { count: number } }).info?.count ?? Number(response.totalCount))
    : null;
  const pages = count === null ? 1 : Math.max(1, Math.ceil(count / Number(values.pageSize)));

  function select(next: string) {
    setSelection(next);
    setValues(initialValues(REQUEST_FORMS.find((item) => item.id === next)));
    setPage(1);
  }

  function changeValue(name: string, value: string) {
    setValues((current) => ({ ...current, [name]: value }));
    setPage(1);
  }

  function run(target: string, extraHeaders: Record<string, string> = {}) {
    track("api_example_run");
    send(target, extraHeaders);
  }

  function runPreset(target: string) {
    select(target);
    run(target);
  }

  function changePage(target: number) {
    if (!form) return;
    setPage(target);
    run(formPath(form, values, target));
  }

  return (
    <Section
      id="playground"
      title="Canlı istek"
      description="Hazır bir isteği dene, liste sorgusu kur ya da kendi formülünü ve denklemini gönder. Kod örneği seçimlerine göre güncellenir."
    >
      <form className="panel grid grid-cols-1 gap-5 p-4 sm:p-5" onSubmit={(event) => {
        event.preventDefault();
        if (!pending) run(path);
      }}>
        <Field label="GET isteği" hint={keyHint(path, keyed, signedIn)}>
          <NativeSelect value={selection} onChange={(event) => select(event.target.value)}>
            <NativeSelectOptGroup label="Kendi sorgunu oluştur">
              {REQUEST_FORMS.map((item) => (
                <NativeSelectOption key={item.id} value={item.id}>
                  {item.label}
                </NativeSelectOption>
              ))}
            </NativeSelectOptGroup>
            <NativeSelectOptGroup label="Hazır örnekler">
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
        {form && <FormFields fields={form.fields} values={values} onChange={changeValue} />}
        {form?.more && (
          <Disclosure key={form.id} className="border-t border-line pt-1">
            <DisclosureTrigger>Süz, sırala, CSV al</DisclosureTrigger>
            <DisclosureContent>
              {/* Room for the focus rings the animated height would clip. */}
              <div className="px-1 pt-1 pb-2">
                <FormFields fields={form.more} values={values} onChange={changeValue} />
              </div>
            </DisclosureContent>
          </Disclosure>
        )}
        <div className="flex flex-wrap items-center gap-2">
          <span className="mr-1 text-[13px] text-ink-3">Hızlı örnek</span>
          <Button type="button" size="sm" variant="secondary" onClick={() => runPreset(IRON_PATH)}>
            Demir
          </Button>
          <Button type="button" size="sm" variant="secondary" onClick={() => runPreset(WATER_PATH)}>
            Su
          </Button>
          <Button type="button" size="sm" variant="secondary" onClick={() => runPreset(DENSEST_PATH)}>
            En yoğun 5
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
        {count !== null && (
          <div className="flex flex-wrap items-center gap-2">
            <span role="status" className="mr-auto text-sm text-ink-2">
              {count === 0 ? "Kayıt bulunamadı." : `${count} kayıt · Sayfa ${page} / ${pages}`}
            </span>
            {pages > 1 && (
              <>
                <Button size="sm" variant="outline" disabled={pending || page === 1} onClick={() => changePage(page - 1)}>Önceki</Button>
                <Button size="sm" variant="outline" disabled={pending || page >= pages} onClick={() => changePage(page + 1)}>Sonraki</Button>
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
