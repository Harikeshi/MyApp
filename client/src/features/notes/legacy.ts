import { uploadNoteImage } from "../../api/notes";
import { sanitizeHtml } from "./sanitize";

// Старые записи хранились как HTML. При первой правке такая запись переводится в Markdown: форматирование
// сохраняется (жирный, курсив, списки, заголовки, цвет), картинки из data:-ссылок загружаются отдельными файлами.

const escapeText = (t: string) => t.replace(/[\\*_`[\]~#>]/g, "\\$&").replace(/</g, "&lt;");

/** "rgb(198, 40, 40)" -> "#c62828"; уже готовый цвет возвращается как есть. */
function toHex(color: string): string {
  const m = /^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/i.exec(color.trim());
  if (!m) return color.trim();
  return "#" + [m[1], m[2], m[3]].map((n) => Number(n).toString(16).padStart(2, "0")).join("");
}

async function children(el: Node, f: (n: Node) => Promise<string>): Promise<string> {
  let s = "";
  for (const c of Array.from(el.childNodes)) s += await f(c);
  return s;
}

async function inline(node: Node): Promise<string> {
  if (node.nodeType === Node.TEXT_NODE) return escapeText(node.textContent ?? "");
  if (node.nodeType !== Node.ELEMENT_NODE) return "";

  const el = node as HTMLElement;
  const inner = () => children(el, inline);
  const wrap = async (mark: string) => {
    const t = await inner();
    return t.trim() ? `${mark}${t}${mark}` : t;
  };

  switch (el.tagName) {
    case "BR":
      return "\n";
    case "B":
    case "STRONG":
      return wrap("**");
    case "I":
    case "EM":
      return wrap("*");
    case "S":
    case "STRIKE":
      return wrap("~~");
    case "SPAN": {
      const t = await inner();
      const color = el.style.color ? toHex(el.style.color) : "";
      return color && t.trim() ? `<span style="color:${color}">${t}</span>` : t;
    }
    case "IMG": {
      try {
        const blob = await (await fetch(el.getAttribute("src") ?? "")).blob();
        return `![](${await uploadNoteImage(blob)})`;
      } catch {
        return ""; // картинку не удалось перенести: остальной текст всё равно сохраняем
      }
    }
    default:
      return inner(); // U и прочее: markdown такого не знает, остаётся просто текст
  }
}

async function list(el: HTMLElement): Promise<string> {
  const ordered = el.tagName === "OL";
  const lines: string[] = [];
  let n = 1;
  for (const li of Array.from(el.children)) {
    if (li.tagName !== "LI") continue;
    const marker = ordered ? `${n++}. ` : "- ";
    const [first = "", ...rest] = (await blocks(li)).trim().split("\n").filter((l) => l.trim());
    lines.push(marker + first, ...rest.map((l) => " ".repeat(marker.length) + l));
  }
  return lines.join("\n");
}

async function blocks(parent: Node): Promise<string> {
  let out = "";
  let run = "";
  const flush = () => {
    if (run.trim()) out += run.trim() + "\n\n";
    run = "";
  };

  for (const child of Array.from(parent.childNodes)) {
    const el = child.nodeType === Node.ELEMENT_NODE ? (child as HTMLElement) : null;
    switch (el?.tagName) {
      case "P":
      case "DIV": {
        flush();
        const t = (await blocks(el!)).trim();
        if (t) out += t + "\n\n";
        break;
      }
      case "H1":
      case "H2":
      case "H3":
        flush();
        out += `${"#".repeat(Number(el!.tagName[1]))} ${(await children(el!, inline)).trim()}\n\n`;
        break;
      case "UL":
      case "OL":
        flush();
        out += (await list(el!)) + "\n\n";
        break;
      case "BLOCKQUOTE":
        flush();
        out += (await blocks(el!)).trim().split("\n").map((l) => `> ${l}`).join("\n") + "\n\n";
        break;
      default:
        run += await inline(child);
    }
  }
  flush();
  return out;
}

export async function legacyHtmlToMarkdown(html: string): Promise<string> {
  const doc = new DOMParser().parseFromString(sanitizeHtml(html), "text/html");
  return (await blocks(doc.body)).replace(/\n{3,}/g, "\n\n").trim();
}
