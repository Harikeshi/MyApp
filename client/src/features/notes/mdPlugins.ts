// Два небольших плагина для remark: цвет текста и подсветка найденного. Библиотек для разбора HTML не нужно:
// сырой HTML из заметки по-прежнему не выполняется, а нужный нам <span style="color:..."> узнаётся строгим шаблоном.

interface MdNode {
  type: string;
  value?: string;
  children?: MdNode[];
  data?: Record<string, unknown>;
}

const COLOR_OPEN = /^<span style="color:\s*(#[0-9a-f]{3,8}|[a-z]{3,20})\s*;?">$/i;
const SPAN_CLOSE = /^<\/span>$/i;

/** `<span style="color:#c62828">текст</span>` -> окрашенный текст. Любой другой HTML остаётся обычным текстом. */
export function remarkColorSpans() {
  const walk = (node: MdNode) => {
    const kids = node.children;
    if (!kids) return;

    const out: MdNode[] = [];
    for (let i = 0; i < kids.length; i++) {
      const open = kids[i].type === "html" && kids[i].value ? COLOR_OPEN.exec(kids[i].value!.trim()) : null;
      if (open) {
        const close = kids.findIndex((k, j) => j > i && k.type === "html" && !!k.value && SPAN_CLOSE.test(k.value.trim()));
        if (close > i) {
          out.push({
            type: "coloredText",
            data: { hName: "span", hProperties: { style: `color:${open[1]}` } },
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
