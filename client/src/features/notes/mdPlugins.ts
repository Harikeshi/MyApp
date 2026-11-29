// Небольшие плагины для remark: цвет и шрифт текста, подсветка найденного, врезки (callout). Библиотек для разбора HTML не нужно:
// сырой HTML из заметки по-прежнему не выполняется, а нужный нам <span style="color:..."> узнаётся строгим шаблоном.

interface MdNode {
  type: string;
  value?: string;
  children?: MdNode[];
  data?: Record<string, unknown>;
}

/** Размеры шрифта, которые умеет редактор (px). Любой другой размер в тексте заметки игнорируется. */
export const FONT_SIZES = [12, 14, 16, 18, 20, 24, 28, 32] as const;

/**
 * Семейства шрифта: в тексте заметки пишется короткое имя (serif), а на странице подставляется полный список
 * шрифтов. Произвольное имя шрифта нельзя: так заметка не сможет, например, подгрузить чужой шрифт по ссылке.
 */
export const FONT_FAMILIES: Record<string, string> = {
  "sans-serif": "system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif",
  serif: "Georgia, 'Times New Roman', serif",
  monospace: "ui-monospace, Consolas, 'Courier New', monospace",
};

const OPEN_SPAN = /^<span\s+style="([^"]*)">$/i;
const ANY_OPEN_SPAN = /^<span\b/i;
const CLOSE_SPAN = /^<\/span>$/i;
const COLOR_VALUE = /^(#[0-9a-f]{3,8}|[a-z]{3,20})$/i;

/**
 * Проверяет содержимое style="..." по белому списку: color, font-size (из FONT_SIZES), font-family (из FONT_FAMILIES).
 * Возвращает готовую безопасную строку стиля или null, если есть хоть что-то постороннее (тогда тег не применяется).
 */
function safeStyle(raw: string): string | null {
  const out: string[] = [];
  for (const declaration of raw.split(";")) {
    const text = declaration.trim();
    if (!text) continue;

    const colon = text.indexOf(":");
    if (colon < 0) return null;
    const property = text.slice(0, colon).trim().toLowerCase();
    const value = text.slice(colon + 1).trim();

    if (property === "color" && COLOR_VALUE.test(value)) {
      out.push(`color:${value}`);
    } else if (property === "font-size") {
      const m = /^(\d{2})px$/.exec(value);
      if (!m || !(FONT_SIZES as readonly number[]).includes(Number(m[1]))) return null;
      out.push(`font-size:${value}`);
    } else if (property === "font-family") {
      const key = value.toLowerCase();
      if (!Object.prototype.hasOwnProperty.call(FONT_FAMILIES, key)) return null;
      out.push(`font-family:${FONT_FAMILIES[key]}`);
    } else {
      return null;
    }
  }
  return out.length > 0 ? out.join(";") : null;
}

/**
 * `<span style="color:#c62828;font-size:20px;font-family:serif">текст</span>` -> оформленный текст.
 * Работает и для вложенных тегов (размер снаружи, цвет внутри). Любой другой HTML остаётся обычным текстом.
 */
export function remarkStyledSpans() {
  const walk = (node: MdNode) => {
    const kids = node.children;
    if (!kids) return;

    const out: MdNode[] = [];
    for (let i = 0; i < kids.length; i++) {
      const open = kids[i].type === "html" && kids[i].value ? OPEN_SPAN.exec(kids[i].value!.trim()) : null;
      const style = open ? safeStyle(open[1]) : null;

      if (style) {
        // ищем парный </span> с учётом вложенных <span>
        let depth = 1;
        let close = -1;
        for (let j = i + 1; j < kids.length; j++) {
          const value = kids[j].type === "html" ? kids[j].value?.trim() ?? "" : "";
          if (ANY_OPEN_SPAN.test(value)) depth++;
          else if (CLOSE_SPAN.test(value) && --depth === 0) {
            close = j;
            break;
          }
        }
        if (close > i) {
          out.push({
            type: "styledText",
            data: { hName: "span", hProperties: { style } },
            children: kids.slice(i + 1, close),
          });
          i = close;
          continue;
        }
      }
      out.push(kids[i]);
    }
    node.children = out;
    out.forEach(walk);
  };
  return (tree: MdNode) => walk(tree);
}

const SKIP = new Set(["code", "inlineCode", "html", "image", "imageReference"]);
const escapeRegExp = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

/** Оборачивает вхождения query в обычном тексте в <mark>. */
export function remarkHighlight(options: { query: string }) {
  const q = options.query.trim();
  const re = q ? new RegExp(escapeRegExp(q), "gi") : null;

  const walk = (node: MdNode) => {
    if (!node.children || SKIP.has(node.type)) return;

    const out: MdNode[] = [];
    for (const child of node.children) {
      if (child.type !== "text" || !child.value || !re) {
        walk(child);
        out.push(child);
        continue;
      }

      let last = 0;
      re.lastIndex = 0;
      for (let m = re.exec(child.value); m; m = re.exec(child.value)) {
        if (m[0] === "") break;
        if (m.index > last) out.push({ type: "text", value: child.value.slice(last, m.index) });
        out.push({
          type: "highlight",
          data: { hName: "mark" },
          children: [{ type: "text", value: m[0] }],
        });
        last = m.index + m[0].length;
      }
      if (last === 0) out.push(child);
      else if (last < child.value.length) out.push({ type: "text", value: child.value.slice(last) });
    }
    node.children = out;
  };
  return (tree: MdNode) => {
    if (re) walk(tree);
  };
}

const CALLOUT = /^\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\][ \t]*\r?\n?/i;
const CALLOUT_TITLES: Record<string, string> = {
  NOTE: "Заметка",
  TIP: "Совет",
  IMPORTANT: "Важно",
  WARNING: "Внимание",
  CAUTION: "Осторожно",
};

/**
 * Врезки как на GitHub: цитата, первая строка которой `[!NOTE]`, `[!TIP]`, `[!IMPORTANT]`, `[!WARNING]` или `[!CAUTION]`,
 * превращается в цветную рамку с заголовком. Плагин ставится ДО remark-breaks, пока перенос строки ещё часть текста.
 */
export function remarkCallouts() {
  const walk = (node: MdNode) => {
    if (node.type === "blockquote" && node.children?.[0]?.type === "paragraph") {
      const paragraph = node.children[0];
      const first = paragraph.children?.[0];
      const match = first?.type === "text" && first.value ? CALLOUT.exec(first.value) : null;

      if (match && first) {
        const kind = match[1].toUpperCase();
        first.value = first.value!.slice(match[0].length);
        if (first.value === "") paragraph.children!.shift();
        if (paragraph.children!.length === 0) node.children.shift();

        node.data = { hName: "div", hProperties: { className: ["nt-callout", `nt-callout-${kind.toLowerCase()}`] } };
        node.children.unshift({
          type: "calloutTitle",
          data: { hName: "p", hProperties: { className: ["nt-callout-title"] } },
          children: [{ type: "text", value: CALLOUT_TITLES[kind] }],
        });
      }
    }
    node.children?.forEach(walk);
  };
  return (tree: MdNode) => walk(tree);
}
