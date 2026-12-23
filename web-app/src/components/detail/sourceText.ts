import type { ScientificRecord } from "@/services/science";

/**
 * Turkish display of the few source texts the record page prints. The API and the
 * downloaded JSON keep the source wording. No React here, so the node tests can import it.
 */

/** Applied in order: longer phrases stand before the words they contain. */
const PHRASES: readonly (readonly [RegExp, string])[] = [
  [/^stable$/, "kararlı"],
  [/^solid$/, "katı"],
  [/^liquid$/, "sıvı"],
  [/^gas$/, "gaz"],
  [/^expected to be a solid$/, "katı olması bekleniyor"],
  [/^expected to be a gas$/, "gaz olması bekleniyor"],
  [/^Ancient$/, "antik çağ"],
  [/\(soft\)/, "(yumuşak)"],
  [/\(hard\)/, "(sert)"],
  [/\(cast\)/, "(döküm)"],
  [
    /^PubChem periodic-table reference conditions; not asserted to be STP\.$/,
    "PubChem periyodik tablosunun koşulları; STP olduğu varsayılmaz.",
  ],
  [/Temperature not stated in the source entry/, "Kaynak sıcaklığı belirtmiyor"],
  [/ axes/, " eksenler"],
  [/double hexagonal close-packed/, "çift hekzagonal sıkı paket"],
  [/hexagonal close-packed/, "hekzagonal sıkı paket"],
  [/body-centered/, "hacim merkezli"],
  [/face-centered/, "yüzey merkezli"],
  [/simple cubic/, "basit kübik"],
  [/diamond cubic/, "elmas kübik"],
  [/cubic/, "kübik"],
  [/hexagonal/, "hekzagonal"],
  [/rhombohedral/, "rombohedral"],
  [/orthorhombic/, "ortorombik"],
  [/monoclinic/, "monoklinik"],
  [/triclinic/, "triklinik"],
  [/layers of (\w+)/, "$1 katmanları"],
  [/helical chains/, "sarmal zincirler"],
  [/ type\b/, " tipi"],
  [/β-boron/, "β-bor"],
  [/graphite/, "grafit"],
  [/white phosphorus/, "beyaz fosfor"],
  [/gray selenium/, "gri selenyum"],
  [/white tin/, "beyaz kalay"],
];

/** Record keys whose text is one of the phrases above; everything else is printed as it is. */
const PHRASE_KEY =
  /^(structure_name|conditions|standard_state|discovery_reported|half_life|\w+_modulus_reported)$/;

const TIME_UNITS: Record<string, string> = {
  y: "yıl",
  d: "gün",
  h: "saat",
  min: "dakika",
  s: "saniye",
  ms: "milisaniye",
};

const SUPERSCRIPTS: Record<string, string> = Object.fromEntries(
  [..."-0123456789"].map((char, index) => [char, [..."⁻⁰¹²³⁴⁵⁶⁷⁸⁹"][index]]),
);

/** "9,61" and -8 → "9,61 × 10⁻⁸". */
export function powerOfTen(mantissa: string, exponent: number): string {
  return `${mantissa} × 10${[...String(exponent)].map((char) => SUPERSCRIPTS[char]).join("")}`;
}

/** `safety.ghs.note`, the same in every compound record. */
const GHS_NOTE = /^An empty list means that no hazard code was reported,.*/;
const GHS_NOTE_TR =
  "Boş liste, tehlike kodu bildirilmediğini gösterir; maddenin güvenli olduğunu göstermez. Gösterilen bütün kaynakların kodları birleştirilir; kodlar üreticiye, biçime, derişime ve ülkeye göre değişebilir. Kaynağa ve ürünün güncel güvenlik bilgi formuna bakın.";

/** A source text in Turkish: known phrases translated, half-lives as "4,463 × 10⁹ yıl" with the source's digits. */
export function formatPropertyText(value: string, key = ""): string {
  if (key === "note") return value.replace(GHS_NOTE, GHS_NOTE_TR);
  if (!PHRASE_KEY.test(key)) return value;
  const time = /^([\d.]+)(?:e([+-]?\d+))? (y|d|h|min|s|ms)$/.exec(value);
  if (time) {
    const digits = time[1].replace(".", ",");
    return `${time[2] ? powerOfTen(digits, Number(time[2])) : digits} ${TIME_UNITS[time[3]]}`;
  }
  return PHRASES.reduce((text, [phrase, turkish]) => text.replace(phrase, turkish), value);
}

/** Turkish wording of the licences that are not known by a name such as "CC BY 4.0" or by their copyright line. */
const LICENSES: Record<string, string> = {
  "Public domain (US government)": "Kamu malı (ABD federal kurumu)",
  "CAMEO Chemicals terms and conditions": "CAMEO Chemicals kullanım koşulları",
  "NITE-CHRIP terms of use": "NITE-CHRIP kullanım koşulları",
  "EUR-Lex reuse (Decision 2011/833/EU), consolidated texts CC BY 4.0":
    "EUR-Lex yeniden kullanım kuralı (2011/833/EU); birleştirilmiş metinler CC BY 4.0",
  "ECHA legal notice, non-commercial use only": "Yalnız ticari olmayan kullanım (ECHA yasal uyarısı)",
  "Personal, non-commercial, non-public use only":
    "Yalnız kişisel, ticari olmayan kullanım; buradan yalnız sayılar alındı",
  "NIST data licence, royalty-free": "NIST veri lisansı (ücretsiz)",
  "© CIAAW/IUPAC, 2007-2026, reuse with acknowledgement":
    "© CIAAW/IUPAC, 2007-2026; kaynak gösterilerek kullanılır",
};

/** The name of a licence on the page; a known short name or a copyright line stays as written. */
export const licenseLabel = (license: string) => LICENSES[license] ?? license;

/** The notes that list what a compound record lacks, and the properties they can name. */
const MISSING_NOTE = /^No usable value in PubChem: (.+)\.$/;
const LICENCE_NOTE = /^Left out, because the licence of the source excludes commercial use: (.+)\.$/;
const MISSING: Record<string, string> = {
  "CAS number": "CAS numarası",
  "melting point": "erime noktası",
  "boiling point": "kaynama noktası",
  density: "yoğunluk",
  solubility: "çözünürlük",
  "dissociation constants": "ayrışma sabitleri",
  "GHS classification": "GHS sınıflandırması",
};

/**
 * Turkish text of `provenance.notes`. `null`: true of every record with that value, so the
 * note of the section (`SECTION_NOTES`) already says it.
 */
const NOTES: readonly (readonly [RegExp, string | null])[] = [
  [
    /^GHS: the cited sources report "Not Classified",.*/,
    "Gösterilen kaynaklar GHS’ye göre “sınıflandırılmadı” der; bu, maddenin güvenli olduğunu kanıtlamaz.",
  ],
  [
    /^PubChem draws diborane as two separate BH3 units,.*/,
    "PubChem diboranı iki ayrı BH₃ birimi olarak çizer; bu yüzden IUPAC adı, InChI, SMILES, yapı görseli ve yapıdan hesaplanan değerler kullanılmadı. CAS numarası PubChem’de CID 6328200 altındadır.",
  ],
  [
    /^The CAS number is from PubChem's second record for tungsten carbide.*/,
    "CAS numarası, PubChem’in tungsten karbür için tuttuğu ikinci kayıttandır (CID 25504). O kayıt iyon olarak çizildiği için yapı CID 2724274’ten alındı.",
  ],
  [/^Enthalpy of vaporization: at the normal boiling point/, null],
  [/^Thermal conductivity: about 300 K/, null],
  [/^Thermal expansion: linear coefficient/, null],
  [/^Electrical resistivity: about 293 K/, null],
  [/^Refractive index: gas at 0 °C/, null],
  [/^Half-life, spin and parity, decay mode: nuclear ground state/, null],
  [/^Speed of sound: the source gives no wave type/, null],
  [
    /^Speed of sound: in the gas;.*/,
    "Ses hızı gaz içindir; kaynak sıcaklığı vermez, değer 0–20 °C’ye uyar.",
  ],
  [
    /^Enthalpies and molar heat capacity are per mole of ([A-Z][a-z]?)2 molecules\.$/,
    "Entalpiler ve molar ısı kapasitesi bir mol $1₂ molekülü içindir.",
  ],
  [
    /^Values describe graphite,.*/,
    "Aksi yazmadıkça değerler grafit içindir. Özdirenç ve ısıl iletkenlik, kristal yönüne ve grafitin türüne göre çok değişir.",
  ],
  [
    /^Values describe white phosphorus\..*/,
    "Değerler beyaz fosfor içindir. Buharlaşma entalpisi ve molar ısı kapasitesi bir mol P atomu içindir.",
  ],
  [
    /^Values describe rhombic sulfur,.*/,
    "Değerler rombik kükürt içindir; özdirenç ve ısıl iletkenlik amorf kükürde aittir. Molar değerler bir mol S atomu içindir.",
  ],
  [
    /^Values describe gray arsenic\..*/,
    "Değerler gri arsenik içindir. 1 atm’de süblimleşir; erime noktası basınç altında ölçülür, bu yüzden kaynama noktasından yüksektir. Molar değerler bir mol As atomu içindir.",
  ],
  [
    /^Values describe gray selenium,.*/,
    "Değerler gri selenyum içindir; ısıl iletkenlik amorf selenyuma aittir. Molar değerler bir mol Se atomu içindir.",
  ],
  [/^Values describe white tin\.$/, "Değerler beyaz kalay içindir."],
  [
    /^Resistivity and thermal conductivity: liquid bromine\..*/,
    "Özdirenç ve ısıl iletkenlik sıvı brom, kristal yapı donmuş brom içindir.",
  ],
  [
    /^Speed of sound, resistivity and thermal conductivity: liquid mercury\..*/,
    "Ses hızı, özdirenç ve ısıl iletkenlik sıvı cıva, kristal yapı donmuş cıva içindir.",
  ],
  [
    /^Triple point: lower lambda point.*/,
    "Üçlü nokta, alt lambda noktasıdır (He I, He II ve buhar). Helyumun katı, sıvı ve buharının bir arada bulunduğu bir nokta yoktur.",
  ],
  [
    /^Thermal conductivity and expansion: at about 100 °C.*/,
    "Isıl iletkenlik ve genleşme yaklaşık 100 °C’de, Curie sıcaklığının üstünde ölçülmüştür.",
  ],
  [
    /^Ta-180: the natural nuclide is the long-lived isomer.*/,
    "Doğadaki Ta-180 uzun ömürlü izomerdir; kaynağın temel hâl verisi bu yüzden kullanılmadı.",
  ],
  [
    /^Elastic moduli: the RSC page shows 46, 18 and 33 GPa.*/,
    "RSC sayfasındaki 46, 18 ve 33 GPa esneklik değerleri prometyuma aittir. Sayısal alanlar pymatgen’den düzeltildi.",
  ],
  [
    /^Year of discovery: isolation of the metal.*/,
    "Keşif yılı, metalin ayrıştırıldığı yıldır; PubChem “antik çağ” yazar.",
  ],
  [
    /^Oxidation states: mendeleev also counts (.+) among the main states;.*/,
    "Yaygın yükseltgenme basamakları PubChem’dendir; mendeleev derlemesi şunu da yaygın sayar: $1.",
  ],
];

/** What the numbers of this record refer to (allotrope, phase, molar basis), in Turkish; unknown notes as written. */
export function recordNotes(record: ScientificRecord): string[] {
  const provenance = record.provenance as { notes?: string[] } | null | undefined;
  return (provenance?.notes ?? []).flatMap((note) => {
    const missing = MISSING_NOTE.exec(note)?.[1].split(", ").map((name) => MISSING[name] ?? name);
    if (missing) return [`PubChem’de kullanılabilir değer yok: ${missing.join(", ")}.`];
    // "melting point (DrugBank); dissociation constants (DrugBank)"
    const withheld = LICENCE_NOTE.exec(note)?.[1].split("; ").map((item) => item.replace(/^[^(]+(?= \()/, (name) => MISSING[name] ?? name));
    if (withheld) return [`Kaynağının lisansı ticari kullanıma izin vermediği için alınmadı: ${withheld.join("; ")}.`];
    const known = NOTES.find(([pattern]) => pattern.test(note));
    if (!known) return [note];
    return known[1] === null ? [] : [note.replace(known[0], known[1])];
  });
}
