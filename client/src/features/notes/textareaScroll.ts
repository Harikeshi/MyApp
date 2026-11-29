/**
 * Прокручивает textarea так, чтобы символ с номером index оказался вверху видимой области.
 * Высота до этого места измеряется невидимой копией поля с тем же шрифтом и шириной (перенос строк учитывается):
 * простой расчёт «номер строки * высота строки» ошибается, как только длинная строка переносится.
 */
export function scrollTextareaTo(textarea: HTMLTextAreaElement, index: number): void {
  const style = getComputedStyle(textarea);
  const mirror = document.createElement("div");

  const props = [
    "boxSizing", "width", "fontFamily", "fontSize", "fontWeight", "fontStyle", "letterSpacing", "lineHeight",
    "paddingTop", "paddingRight", "paddingBottom", "paddingLeft", "borderTopWidth", "borderRightWidth",
    "borderBottomWidth", "borderLeftWidth", "tabSize", "textTransform", "wordSpacing", "textIndent",
  ] as const;
  for (const p of props) mirror.style[p] = style[p];

  mirror.style.position = "absolute";
  mirror.style.visibility = "hidden";
  mirror.style.whiteSpace = "pre-wrap";
  mirror.style.overflowWrap = "break-word";
  mirror.style.top = "0";
  mirror.style.left = "-9999px";

  mirror.textContent = textarea.value.slice(0, index);
  const marker = document.createElement("span");
  marker.textContent = "\u200b";
  mirror.appendChild(marker);

  document.body.appendChild(mirror);
  const y = marker.offsetTop;
  document.body.removeChild(mirror);

  textarea.scrollTop = Math.max(0, y - parseFloat(style.paddingTop || "0"));
}

/** Номер строки (с 1), на которой стоит символ index. */
export const lineAt = (text: string, index: number): number => {
  let line = 1;
  for (let i = 0; i < index && i < text.length; i++) if (text.charCodeAt(i) === 10) line++;
  return line;
};

/** Номер символа, с которого начинается строка line (с 1). */
export const indexOfLine = (text: string, line: number): number => {
  let index = 0;
  for (let l = 1; l < line; l++) {
    const next = text.indexOf("\n", index);
    if (next === -1) return text.length;
    index = next + 1;
  }
  return index;
};
