import { requestPath } from "../../services/apiDocs.ts";
import { categoryLabels } from "../../services/elementData.ts";

/**
 * Static API catalogue shared by /developers and /docs: runnable requests, endpoint groups,
 * query-builder forms, parameters and property keys. tests/free-api.test.mjs compares all of
 * it with public/openapi.json.
 */

/** Docs section that runs an example, so each section can pick its own from SCIENCE_ENDPOINTS. */
export type ExampleSection = "examples" | "lists" | "analysis" | "search" | "tools";

/** A GET request the pages can send. `keyed` requests need the v1 API key. */
export interface PlaygroundEndpoint {
  path: string;
  label: string;
  keyed?: boolean;
  /** Section that shows the request with `note`; without it the request is only in the bench. */
  section?: ExampleSection;
  /** What the request shows, in one or two sentences. */
  note?: string;
}

/** The full iron record: the playground's first request and a preset. */
export const IRON_PATH = "/api/v2/elements/fe";
/** Water trimmed with `fields`: the second preset and the docs' field-selection example. */
export const WATER_PATH =
  "/api/v2/compounds/h2o?fields=slug,names,display_formula,composition,editorial.summary";
/** Densest five elements: sorting, paging and field selection in one request. */
export const DENSEST_PATH =
  "/api/v2/elements?sort=-density&pageSize=5&fields=symbol,names.tr,thermodynamic_properties.density_g_cm3.reported";
/** Three metals side by side. */
export const COMPARE_PATH =
  "/api/v2/elements/compare?ids=fe,cu,al&properties=density,melting_point,electronegativity";
/** Density statistics per block. */
export const DENSITY_PATH = "/api/v2/properties/density?group_by=block";
/** Both catalogues searched for one word. */
export const SEARCH_PATH = "/api/v2/search?q=demir&limit=5";
/** Copper sulphate pentahydrate, 10 g converted to moles. */
export const MOLAR_MASS_PATH = requestPath("/api/v2/tools/molar-mass", {
  formula: "CuSO4·5H2O",
  mass_g: "10",
});
/** Rusting iron, balanced. */
export const BALANCE_PATH = requestPath("/api/v2/tools/balance", {
  equation: "Fe + O2 -> Fe2O3",
});
/** All elements as a spreadsheet-ready table. */
export const CSV_PATH =
  "/api/v2/elements?fields=atomic_number,symbol,names.tr,atomic_properties.atomic_mass&pageSize=250&format=csv";

/** Keyless scientific v2 requests by topic, ending with the 400, 404 and 422 error bodies. */
export const SCIENCE_ENDPOINTS: readonly PlaygroundEndpoint[] = [
  {
    path: IRON_PATH,
    label: "Demir · tam kayıt",
    section: "examples",
    note: "Tek kayıt bütün bölümleriyle gelir. Kimlik sembol (fe), atom numarası (26) veya fe-26 olabilir.",
  },
  {
    path: WATER_PATH,
    label: "Su · seçili alanlar",
    section: "examples",
    note: "fields yalnız yazdığın yolları döndürür. Nokta iç alanı seçer, dizi bütün gelir.",
  },
  {
    path: "/api/v2/elements/fe?view=summary&include=isotopes,provenance",
    label: "Demir · özete izotop ekle",
    section: "examples",
    note: "view=summary kısa özeti verir, include ona bölüm ekler.",
  },
  {
    path: "/api/v2/elements/fe/neighbors",
    label: "Demir · komşular",
    section: "examples",
    note: "Önceki ve sonraki element, üstteki ve alttaki element, aynı grup ve periyottakiler.",
  },
  {
    path: "/api/v2/elements/fe/compounds?fields=slug,names.tr,display_formula&pageSize=5",
    label: "Demir · bileşikleri",
    section: "examples",
    note: "Bileşik listesinin demir içerenlere daraltılmış hâli. Bileşik listesinin bütün parametreleri burada da çalışır.",
  },
  {
    path: "/api/v2/elements/random?category=noble&fields=symbol,names.tr",
    label: "Rastgele bir soy gaz",
    section: "examples",
    note: "Süzgeçlere uyan tek kayıt döner. Yanıt önbelleğe alınmaz, her istekte değişebilir.",
  },
  {
    path: DENSEST_PATH,
    label: "En yoğun 5 element",
    section: "lists",
    note: "sort en çok üç anahtar alır; baştaki eksi büyükten küçüğe sıralar. Değeri olmayan kayıt iki yönde de sona kalır.",
  },
  {
    path: "/api/v2/elements?melting_point_min=1500&melting_point_max=2000&sort=melting_point&fields=symbol,names.tr,thermodynamic_properties.melting_point.k",
    label: "1500–2000 K’de eriyenler",
    section: "lists",
    note: "Her sayısal özelliğin _min ve _max süzgeci vardır. Sınırlar dahildir; değeri bilinmeyen kayıt sonuca girmez.",
  },
  {
    path: "/api/v2/elements?ids=au,ag,cu&fields=symbol,names.tr",
    label: "Altın, gümüş, bakır",
    section: "lists",
    note: "ids yalnız yazdığın kayıtları, yazdığın sırayla döndürür. Tanınmayan kimlik 400 verir ve yanıtta adı geçer.",
  },
  {
    path: "/api/v2/elements?category=noble,halogen&state=gas&fields=symbol,names.tr,classification.category",
    label: "Gaz hâldeki soy gaz ve halojenler",
    section: "lists",
    note: "Virgül “veya” demektir: soy gaz veya halojen. Farklı süzgeçler birlikte uygulanır: ayrıca gaz olanlar.",
  },
  {
    path: "/api/v2/compounds?contains=fe,o&fields=slug,names.tr,display_formula",
    label: "Demir ve oksijen içerenler",
    section: "lists",
    note: "contains yazdığın elementlerin hepsini arar. made_of ise bu küme dışında element içeren bileşikleri eler.",
  },
  {
    path: "/api/v2/compounds?made_of=c,h,o&hazard=H302,H319&fields=slug,names.tr,safety.ghs.hazard_codes",
    label: "Yalnız C, H, O · tehlike kodu",
    section: "lists",
    note: "Yalnız karbon, hidrojen ve oksijenden oluşan ve H302 veya H319 kodu bildirilenler. Kodu olmayan kayıt güvenli demek değildir; kaynak bildirmemiş olabilir.",
  },
  {
    path: "/api/v2/elements?has=media.photo&state=liquid&fields=symbol,names.tr,media.photo.url",
    label: "Fotoğrafı olan sıvılar",
    section: "lists",
    note: "has yalnız yazdığın yolların hepsinde veri bulunan kayıtları bırakır.",
  },
  {
    path: CSV_PATH,
    label: "118 element · CSV",
    section: "lists",
    note: "format=csv aynı sayfayı tablo olarak verir. pageSize en çok 250; element listesinin tamamı tek istekte gelir.",
  },
  {
    path: COMPARE_PATH,
    label: "Demir, bakır, alüminyum",
    section: "analysis",
    note: "2–10 elementi yan yana koyar, her özellikte en yüksek ve en düşük olanı söyler. properties boşsa bütün özellikler gelir.",
  },
  {
    path: DENSITY_PATH,
    label: "Yoğunluk · bloklara göre",
    section: "analysis",
    note: "En küçük, en büyük, ortalama, ortanca ve standart sapma; ardından 118 elementin değeri ve sırası. group_by aynı özeti kategori, blok, grup, periyot veya hâl başına verir.",
  },
  {
    path: "/api/v2/properties",
    label: "Özellik listesi",
    section: "analysis",
    note: "Sıralanabilen, aralıkla süzülebilen ve karşılaştırılabilen özellikler: birimi ve kaç elementte değeri olduğu.",
  },
  {
    path: SEARCH_PATH,
    label: "demir araması",
    section: "search",
    note: "Element ve bileşikler birlikte aranır. Tam eşleşme önce, sözcük başı sonra, içinde geçenler en sonda gelir.",
  },
  {
    path: requestPath("/api/v2/search", { q: "demir oksit" }),
    label: "demir oksit araması",
    section: "search",
    note: "Birden çok sözcükte hepsi aranır; ad içinde yan yana olmaları gerekmez. Demir(II) ve Demir(III) oksit gelir.",
  },
  {
    path: "/api/v2/search?q=H2O&limit=5",
    label: "H2O araması",
    section: "search",
    note: "Formül, sembol, atom numarası ve PubChem CID de aranır. H₂O yazımı aynı sonucu verir.",
  },
  {
    path: "/api/v2/classifications",
    label: "Kategori, blok, grup, periyot",
    section: "search",
    note: "Element süzgeçlerinin alabileceği değerler: her birinin element sayısı, sembolleri ve hazır liste adresi.",
  },
  {
    path: MOLAR_MASS_PATH,
    label: "CuSO₄·5H₂O · 10 g",
    section: "tools",
    note: "Molar kütle, her elementin kütlece ve atomca payı, 10 gramın kaç mol olduğu. Parantez, hidrat noktası ve yük okunur.",
  },
  {
    path: requestPath("/api/v2/tools/molar-mass", { formula: "SO4^2-" }),
    label: "Sülfat iyonu",
    section: "tools",
    note: "Yükü ^2- biçiminde yaz. SO42- iki türlü okunabildiği için 400 döner ve iki doğru yazımı gösterir. Elektron kütlesi hesaba katılmaz.",
  },
  {
    path: BALANCE_PATH,
    label: "Demirin paslanması",
    section: "tools",
    note: "En küçük tam sayı katsayılar. Denklemde yazılı katsayılar yok sayılır, baştan hesaplanır.",
  },
  {
    path: requestPath("/api/v2/tools/balance", {
      equation: "MnO4^- + Fe^2+ + H^+ -> Mn^2+ + Fe^3+ + H2O",
    }),
    label: "Permanganat ve demir(II)",
    section: "tools",
    note: "İyonlu denklemde atomlarla birlikte yük de denkleştirilir.",
  },
  {
    path: "/api/v2/elements/fe?fields=symbol,names,editorial,media,external_links",
    label: "Demir · anlatım ve görseller",
  },
  { path: "/api/v2/compounds/aspirin", label: "Aspirin · tam kayıt" },
  { path: "/api/v2/coverage", label: "Veri kapsamı" },
  { path: "/api/v2", label: "Giriş ucu · bütün yollar" },
  { path: "/api/v2/elements?fields=not_a_field", label: "Geçersiz alan · 400" },
  { path: "/api/v2/compounds/yok", label: "Olmayan bileşik · 404" },
  {
    path: requestPath("/api/v2/tools/balance", { equation: "H2O -> CO2" }),
    label: "Denkleşmeyen denklem · 422",
  },
];

/** The runnable examples of one docs section. */
export function examplesOf(section: ExampleSection): PlaygroundEndpoint[] {
  return SCIENCE_ENDPOINTS.filter((endpoint) => endpoint.section === section);
}

/** v1 credit-simulation requests; shown only when the build has accounts. */
export const SIMULATION_ENDPOINTS: readonly PlaygroundEndpoint[] = [
  { path: "/api/v1/elements/au", label: "Altın · v1 fiyat kaydı" },
  { path: "/api/v1/elements/au/ticker", label: "Altın · anlık fiyat" },
  { path: "/api/v1/market/movers", label: "Piyasa · en çok değişenler" },
  { path: "/api/v1/market/board", label: "Piyasa · fiyat tahtası" },
  { path: "/api/v1/compounds?element=au", label: "Mağaza · altın ürünleri" },
  { path: "/api/v1/compounds/h2o", label: "Mağaza · su ürünü" },
  { path: "/api/v1/elements/au/history?limit=5", label: "Altın · fiyat geçmişi", keyed: true },
  { path: "/api/v1/me/wallet", label: "Cüzdan · bakiye", keyed: true },
  { path: "/api/v1/orders", label: "Siparişler · liste", keyed: true },
];

/** True for the open scientific API; everything else is the v1 simulation. */
export function isSciencePath(path: string): boolean {
  return path.startsWith("/api/v2");
}

/** Playground entry for a path (undefined for paths outside the catalogue). */
export function findEndpoint(path: string): PlaygroundEndpoint | undefined {
  return [...SCIENCE_ENDPOINTS, ...SIMULATION_ENDPOINTS].find(
    (endpoint) => endpoint.path === path,
  );
}

/** Every v2 route, grouped like the OpenAPI tags (`tag` is the name in openapi.json). */
export const ROUTE_GROUPS = [
  {
    tag: "Elements",
    title: "Elementler",
    routes: [
      { path: "/api/v2/elements", returns: "Element listesi", accepts: "q, süzgeçler, sort, page, format" },
      { path: "/api/v2/elements/{kimlik}", returns: "Tek element", accepts: "fe, 26 veya fe-26" },
      { path: "/api/v2/elements/{kimlik}/neighbors", returns: "Tablodaki komşular", accepts: "fe, 26 veya fe-26" },
      { path: "/api/v2/elements/{kimlik}/compounds", returns: "Bu elementi içeren bileşikler", accepts: "bileşik listesinin parametreleri" },
      { path: "/api/v2/elements/random", returns: "Rastgele bir element", accepts: "element süzgeçleri" },
    ],
  },
  {
    tag: "Compounds",
    title: "Bileşikler",
    routes: [
      { path: "/api/v2/compounds", returns: "Bileşik listesi", accepts: "q, süzgeçler, sort, page, format" },
      { path: "/api/v2/compounds/{kimlik}", returns: "Tek bileşik", accepts: "h2o veya PubChem CID (2244)" },
      { path: "/api/v2/compounds/random", returns: "Rastgele bir bileşik", accepts: "bileşik süzgeçleri" },
    ],
  },
  {
    tag: "Search",
    title: "Arama ve sınıflama",
    routes: [
      { path: "/api/v2/search", returns: "İki katalogda birden arama", accepts: "q, limit" },
      { path: "/api/v2/classifications", returns: "Kategori, blok, grup, periyot ve hâl değerleri", accepts: "" },
    ],
  },
  {
    tag: "Properties",
    title: "Özellikler ve karşılaştırma",
    routes: [
      { path: "/api/v2/properties", returns: "Sayısal özelliklerin listesi", accepts: "" },
      { path: "/api/v2/properties/{özellik}", returns: "İstatistik, değerler ve sıralama", accepts: "group_by, format" },
      { path: "/api/v2/elements/compare", returns: "2–10 element yan yana", accepts: "ids, properties" },
    ],
  },
  {
    tag: "Tools",
    title: "Araçlar",
    routes: [
      { path: "/api/v2/tools/molar-mass", returns: "Molar kütle ve bileşim", accepts: "formula, mass_g veya moles" },
      { path: "/api/v2/tools/balance", returns: "Denkleştirilmiş denklem", accepts: "equation" },
    ],
  },
  {
    tag: "Service",
    title: "Servis",
    routes: [
      { path: "/api/v2", returns: "Giriş ucu: sürüm, kayıt sayıları, yollar", accepts: "" },
      { path: "/api/v2/coverage", returns: "Kapsam: sayılar ve boş bölümler", accepts: "" },
      { path: "/api/v2/openapi.json", returns: "OpenAPI belgesi", accepts: "" },
    ],
  },
] as const;

/** A numeric property the API can sort, filter, compare or summarise. */
export interface ApiProperty {
  key: string;
  label: string;
  /** Unit as the API prints it; empty for counts and scales. */
  unit: string;
}

/** Element property keys, in table-of-properties order. */
export const ELEMENT_PROPERTIES: readonly ApiProperty[] = [
  { key: "atomic_number", label: "Atom numarası", unit: "" },
  { key: "atomic_mass", label: "Atom kütlesi", unit: "u" },
  { key: "electronegativity", label: "Elektronegatiflik (Pauling)", unit: "" },
  { key: "first_ionization_energy", label: "Birinci iyonlaşma enerjisi", unit: "kJ/mol" },
  { key: "electron_affinity", label: "Elektron ilgisi", unit: "kJ/mol" },
  { key: "atomic_radius", label: "Atom yarıçapı (deneysel)", unit: "pm" },
  { key: "covalent_radius", label: "Kovalent yarıçap (tek bağ)", unit: "pm" },
  { key: "van_der_waals_radius", label: "Van der Waals yarıçapı", unit: "pm" },
  { key: "melting_point", label: "Erime noktası", unit: "K" },
  { key: "boiling_point", label: "Kaynama noktası", unit: "K" },
  { key: "density", label: "Yoğunluk", unit: "g/cm³" },
  { key: "fusion_enthalpy", label: "Erime entalpisi", unit: "kJ/mol" },
  { key: "vaporization_enthalpy", label: "Buharlaşma entalpisi", unit: "kJ/mol" },
  { key: "specific_heat", label: "Özgül ısı kapasitesi", unit: "J/(g·K)" },
  { key: "molar_heat_capacity", label: "Molar ısı kapasitesi", unit: "J/(mol·K)" },
  { key: "thermal_conductivity", label: "Isıl iletkenlik", unit: "W/(m·K)" },
  { key: "bulk_modulus", label: "Hacim modülü", unit: "GPa" },
  { key: "youngs_modulus", label: "Young modülü", unit: "GPa" },
  { key: "shear_modulus", label: "Kayma modülü", unit: "GPa" },
  { key: "crust_abundance", label: "Yer kabuğundaki bolluk", unit: "mg/kg" },
  { key: "ocean_abundance", label: "Okyanustaki bolluk", unit: "mg/L" },
  { key: "discovered_year", label: "Keşif yılı", unit: "" },
];

/** Compound property keys: sorting and ranges only. */
export const COMPOUND_PROPERTIES: readonly ApiProperty[] = [
  { key: "molecular_weight", label: "Molekül ağırlığı", unit: "g/mol" },
  { key: "exact_mass", label: "Tam kütle", unit: "Da" },
  { key: "xlogp", label: "XLogP", unit: "" },
  { key: "polar_surface_area", label: "Polar yüzey alanı", unit: "Å²" },
  { key: "hydrogen_bond_donors", label: "Hidrojen bağı vericisi", unit: "" },
  { key: "hydrogen_bond_acceptors", label: "Hidrojen bağı alıcısı", unit: "" },
  { key: "rotatable_bonds", label: "Dönebilen bağ", unit: "" },
  { key: "complexity", label: "Karmaşıklık", unit: "" },
  { key: "formal_charge", label: "Biçimsel yük", unit: "" },
];

/** One choice of a select field. */
export interface FieldOption {
  value: string;
  label: string;
}

/** One input of a query-builder form. */
export interface RequestField {
  /** Query parameter or `{name}` part of the path; `direction`, `range`, `min` and `max` are the shorthand of requestPath. */
  name: string;
  label: string;
  hint?: string;
  placeholder?: string;
  /** Fixed choices: the field becomes a select. */
  options?: readonly FieldOption[];
  /** Value the form opens with. */
  initial?: string;
  required?: boolean;
  maxLength?: number;
  /** A number: a typed decimal comma becomes the point the API reads. */
  numeric?: boolean;
  /** Columns out of six from `sm`. Default 3. */
  span?: 2 | 3 | 4 | 6;
}

/** A request the visitor fills in. */
export interface RequestForm {
  id: string;
  label: string;
  path: string;
  fields: readonly RequestField[];
  /** Fields behind the "Süz, sırala, CSV al" switch. */
  more?: readonly RequestField[];
}

const ANY: FieldOption = { value: "", label: "Fark etmez" };
const FORMATS: readonly FieldOption[] = [
  { value: "", label: "JSON" },
  { value: "csv", label: "CSV" },
];

function propertyOptions(properties: readonly ApiProperty[]): FieldOption[] {
  return properties.map(({ key, label, unit }) => ({
    value: key,
    label: unit ? `${label} (${unit})` : label,
  }));
}

function listFields(resource: "elements" | "compounds"): readonly RequestField[] {
  const elements = resource === "elements";
  return [
    {
      name: "q",
      label: "Aranacak değer",
      hint: "Boş bırakırsan tüm kayıtlar listelenir.",
      placeholder: elements ? "Bakır, Cu, 29" : "Su, H₂O, 962",
      maxLength: 120,
      span: 4,
    },
    {
      name: "pageSize",
      label: "Sayfa boyutu",
      initial: "5",
      options: ["5", "10", "30", "100", "250"].map((value) => ({ value, label: value })),
      span: 2,
    },
    {
      name: "fields",
      label: "Yanıt alanları",
      hint: "Alanları virgülle ayır. Boş bırakırsan özet gelir.",
      placeholder: elements ? "symbol,names.tr" : "slug,names.tr,display_formula",
      maxLength: 2048,
      span: 6,
    },
  ];
}

function moreListFields(resource: "elements" | "compounds"): readonly RequestField[] {
  const elements = resource === "elements";
  const properties = propertyOptions(elements ? ELEMENT_PROPERTIES : COMPOUND_PROPERTIES);
  const filters: RequestField[] = elements
    ? [
        {
          name: "category",
          label: "Kategori",
          options: [ANY, ...Object.entries(categoryLabels).map(([value, label]) => ({ value, label }))],
        },
        {
          name: "state",
          label: "Standart hâl",
          options: [
            ANY,
            { value: "solid", label: "Katı" },
            { value: "liquid", label: "Sıvı" },
            { value: "gas", label: "Gaz" },
            { value: "expected", label: "Beklenen (ölçülmemiş)" },
          ],
        },
      ]
    : [
        {
          name: "contains",
          label: "İçerdiği elementler",
          hint: "Hepsini içerenler.",
          placeholder: "fe,o",
        },
        {
          name: "made_of",
          label: "Yalnız bu elementlerden",
          hint: "Başka element içermeyenler.",
          placeholder: "h,c,o",
        },
      ];
  return [
    {
      name: "sort",
      label: "Sırala",
      options: [
        { value: "", label: "Katalog sırası" },
        { value: "name", label: "Ad" },
        ...properties,
      ],
      span: 4,
    },
    {
      name: "direction",
      label: "Yön",
      options: [
        { value: "", label: "Küçükten büyüğe" },
        { value: "-", label: "Büyükten küçüğe" },
      ],
      span: 2,
    },
    {
      name: "range",
      label: "Aralık",
      options: [{ value: "", label: "Yok" }, ...properties],
      span: 2,
    },
    { name: "min", label: "En az", placeholder: "1500", numeric: true, span: 2 },
    { name: "max", label: "En çok", placeholder: "2000", numeric: true, span: 2 },
    ...filters,
    {
      name: "ids",
      label: "Yalnız bu kayıtlar",
      placeholder: elements ? "fe,cu,29" : "h2o,aspirin,2519",
    },
    {
      name: "has",
      label: "Verisi olan alanlar",
      placeholder: elements ? "media.photo,isotopes" : "media.structure",
    },
    { name: "format", label: "Biçim", options: FORMATS },
  ];
}

/** Query-builder forms of the bench, in menu order. */
export const REQUEST_FORMS: readonly RequestForm[] = [
  {
    id: "elements",
    label: "Element ara",
    path: "/api/v2/elements",
    fields: listFields("elements"),
    more: moreListFields("elements"),
  },
  {
    id: "compounds",
    label: "Bileşik ara",
    path: "/api/v2/compounds",
    fields: listFields("compounds"),
    more: moreListFields("compounds"),
  },
  {
    id: "search",
    label: "İki katalogda ara",
    path: "/api/v2/search",
    fields: [
      { name: "q", label: "Aranacak değer", initial: "demir", placeholder: "demir, Fe, H₂O, 2244", required: true, maxLength: 120, span: 4 },
      { name: "limit", label: "En çok sonuç", options: ["5", "10", "25", "50"].map((value) => ({ value, label: value })), initial: "10", span: 2 },
    ],
  },
  {
    id: "compare",
    label: "Element karşılaştır",
    path: "/api/v2/elements/compare",
    fields: [
      { name: "ids", label: "Elementler", hint: "2–10 sembol veya atom numarası, virgülle.", initial: "fe,cu,al", required: true },
      { name: "properties", label: "Özellikler", hint: "Boş bırakırsan bütün özellikler gelir.", placeholder: "density,melting_point" },
    ],
  },
  {
    id: "property",
    label: "Özellik istatistiği",
    path: "/api/v2/properties/{key}",
    fields: [
      { name: "key", label: "Özellik", options: propertyOptions(ELEMENT_PROPERTIES), initial: "density", span: 6 },
      {
        name: "group_by",
        label: "Grupla",
        options: [
          { value: "", label: "Gruplama yok" },
          { value: "category", label: "Kategori" },
          { value: "block", label: "Blok" },
          { value: "group", label: "Grup" },
          { value: "period", label: "Periyot" },
          { value: "state", label: "Standart hâl" },
        ],
      },
      { name: "format", label: "Biçim", options: FORMATS },
    ],
  },
  {
    id: "molar-mass",
    label: "Molar kütle hesapla",
    path: "/api/v2/tools/molar-mass",
    fields: [
      { name: "formula", label: "Formül", hint: "Büyük küçük harf önemlidir: Co kobalt, CO karbonmonoksit. Yükü SO4^2- gibi yaz.", initial: "CuSO4·5H2O", required: true, maxLength: 200, span: 4 },
      { name: "mass_g", label: "Kütle (g)", hint: "İsteğe bağlı: mole çevirir.", placeholder: "10", numeric: true, span: 2 },
    ],
  },
  {
    id: "balance",
    label: "Denklem denkleştir",
    path: "/api/v2/tools/balance",
    fields: [
      { name: "equation", label: "Denklem", hint: "Okun iki yanındaki maddeleri + ile ayır. Yükü Fe^2+ gibi yaz.", initial: "Fe + O2 -> Fe2O3", required: true, maxLength: 500, span: 6 },
    ],
  },
];

/** Query parameters of the v2 API; ranges are one row for the whole `_min` / `_max` family. */
export const QUERY_PARAMETERS = [
  {
    name: "view",
    scope: "liste ve kayıt",
    meaning:
      "summary = kısa özet (listelerde varsayılan). full = bütün bölümler (tek kayıtta varsayılan). Başka değer 400.",
  },
  {
    name: "include",
    scope: "özet kayıt",
    meaning:
      "summary üzerine bölüm ekler: isotopes, provenance, editorial, media. Virgülle birden fazla. fields varsa include yok sayılır.",
  },
  {
    name: "fields",
    scope: "liste ve kayıt",
    meaning:
      "Yalnız bu yollar döner; view ve include’u ezer. Noktalı yol: names.tr, composition. En fazla 32 yol, 6 seviye. Dizi bütün gelir. Bilinmeyen yol 400.",
  },
  {
    name: "q",
    scope: "liste ve arama",
    meaning:
      "Türkçe/İngilizce ad, sembol, atom numarası, formül veya PubChem CID. Yazdığın her sözcük kayıtta geçmelidir, sırası önemsiz: demir oksit, Demir(III) oksit’i bulur. bakır ve bakir aynıdır. En fazla 120 karakter.",
  },
  {
    name: "ids",
    scope: "liste ve karşılaştırma",
    meaning:
      "Yalnız bu kayıtlar, verdiğin sırayla: fe,cu,29. Tekrar eden kimlik bir kez döner. Tanınmayan kimlik 400.",
  },
  {
    name: "sort",
    scope: "liste",
    meaning:
      "1–3 anahtar: -density,name. Eksi büyükten küçüğe sıralar. Özellik anahtarlarına ek olarak name, name_en, elementlerde symbol, bileşiklerde slug. Değeri olmayan kayıt sona kalır.",
  },
  {
    name: "<özellik>_min, <özellik>_max",
    scope: "liste",
    meaning:
      "Sayısal aralık, sınırlar dahil: density_min=10. Ondalık ayırıcı nokta. Değeri olmayan kayıt elenir. Bilinmeyen özellik 400.",
  },
  {
    name: "category, block, group, period",
    scope: "yalnız element listesi",
    meaning:
      "classification altındaki değerler. Virgül veya demektir (category=transition,noble); farklı süzgeçler birlikte uygulanır. Bileşik listesinde 400.",
  },
  {
    name: "state",
    scope: "yalnız element listesi",
    meaning:
      "solid, liquid, gas veya expected. expected: kaynağın yalnız öngördüğü hâl; bu elementler solid ve gas ile gelmez.",
  },
  {
    name: "contains, made_of",
    scope: "yalnız bileşik listesi",
    meaning:
      "contains=fe,o: hepsini içerenler. made_of=h,c,o: bu küme dışında element içermeyenler. Element listesinde 400.",
  },
  {
    name: "hazard",
    scope: "yalnız bileşik listesi",
    meaning:
      "Bu GHS tehlike kodlarından en az biri bildirilenler: H314,H319. Kodu olmayan bileşik güvenli demek değildir.",
  },
  {
    name: "has",
    scope: "liste",
    meaning:
      "Yalnız bu yolların hepsinde veri bulunan kayıtlar: media.photo,isotopes. null, boş metin ve boş dizi veri sayılmaz.",
  },
  {
    name: "page, pageSize",
    scope: "liste",
    meaning:
      "Sayfa 1’den başlar. pageSize varsayılan 30, en fazla 250; iki katalog da tek istekte alınabilir. info.next / info.prev aynı parametreleri korur.",
  },
  {
    name: "format",
    scope: "liste ve özellik",
    meaning:
      "json (varsayılan) veya csv. CSV aynı sayfayı ve alanları verir; sütun adı noktalı yoldur, null boş hücredir.",
  },
  {
    name: "limit",
    scope: "arama",
    meaning: "En çok kaç sonuç döneceği: 1–50, varsayılan 10. count bütün eşleşmeleri sayar.",
  },
  {
    name: "properties, group_by",
    scope: "karşılaştırma, özellik",
    meaning:
      "properties=density,melting_point karşılaştırmayı daraltır. group_by=category, block, group, period veya state istatistiği böler.",
  },
  {
    name: "formula, mass_g, moles",
    scope: "molar kütle",
    meaning:
      "Formül en fazla 200 karakter; yük ^2- biçiminde. mass_g veya moles dönüşüm ekler, ikisi birlikte 400. URL’yi elle yazıyorsan + yerine %2B koy.",
  },
  {
    name: "equation",
    scope: "denkleştirme",
    meaning:
      "Ok olarak ->, =>, =, →, ⟶, <->, ↔ veya ⇌. En fazla 500 karakter, 20 madde. Yükü ^2- biçiminde yaz; e- elektrondur.",
  },
] as const;

/** v1 simulation routes with whether they need the API key. */
export const SIMULATION_ROUTES = [
  { method: "GET", path: "/api/v1/elements/au/ticker", keyed: false, purpose: "Son fiyat, alış, satış" },
  { method: "GET", path: "/api/v1/market/board", keyed: false, purpose: "118 satır fiyat" },
  { method: "GET", path: "/api/v1/elements/au/history", keyed: true, purpose: "Fiyat geçmişi" },
  { method: "GET", path: "/api/v1/compounds", keyed: false, purpose: "Mağaza SKU listesi" },
  { method: "POST", path: "/api/v1/orders", keyed: true, purpose: "{ elementSymbol, quantity, compoundSlug? }" },
  { method: "GET", path: "/api/v1/orders", keyed: true, purpose: "Sipariş listesi" },
  { method: "GET", path: "/api/v1/orders/:id", keyed: true, purpose: "Tek sipariş ve takip numarası" },
  { method: "POST", path: "/api/v1/orders/:id/cancel", keyed: true, purpose: "Kargodan önce iptal; sonrası 409" },
  { method: "GET", path: "/api/v1/orders/search", keyed: true, purpose: "Duruma göre ara" },
  { method: "GET", path: "/api/v1/shipments/track/:no", keyed: true, purpose: "Kargo takibi" },
  { method: "POST", path: "/api/v1/desk/sell", keyed: true, purpose: "{ symbol, grams, compoundSlug? } satış" },
  { method: "GET", path: "/api/v1/me/wallet", keyed: true, purpose: "Bakiye (balanceElx, currency: KREDI)" },
  { method: "GET", path: "/api/v1/me/holdings", keyed: true, purpose: "Ürün, gram ve ortalama maliyet (avgCostElx)" },
  { method: "GET", path: "/api/v1/me/ledger", keyed: true, purpose: "Kredi hareketleri (deltaElx işaretli); limit ve cursor ile sayfalanır" },
] as const;
