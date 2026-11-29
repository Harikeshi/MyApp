import { createContext, createElement, useContext, useEffect, useRef, useState } from "react";
import Markdown, { type Components, type Options } from "react-markdown";
import remarkBreaks from "remark-breaks";
import remarkGfm from "remark-gfm";
import { remarkCallouts, remarkHighlight, remarkStyledSpans } from "./mdPlugins";
import { isNoteImage, loadNoteImage } from "./noteImages";

/** Высота липкой полосы над заметкой: её нельзя закрывать при прокрутке к месту. */
const BAR_OFFSET = 56;

/** Номер строки исходного Markdown, к которому относится текущий элемент списка (нужен галочкам). */
const LineContext = createContext<number | null>(null);

interface ImageProps {
  src: string;
  alt: string;
  onDraw?: (src: string) => void;
}

function NoteImage({ src, alt, onDraw }: ImageProps) {
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let alive = true;
    loadNoteImage(src)
      .then((u) => alive && setUrl(u))
      .catch(() => alive && setFailed(true));
    return () => {
      alive = false;
    };
  }, [src]);

  if (failed) return <span className="nt-img-missing">[картинка недоступна]</span>;
  if (!url) return <span className="nt-img-loading">Загрузка картинки…</span>;

  return (
    <span className="nt-img-wrap">
      <img src={url} alt={alt} />
      {onDraw && (
        <button type="button" className="nt-img-draw" onClick={() => onDraw(src)}>
          ✏ Дорисовать
        </button>
      )}
    </span>
  );
}

/**
 * Блоки получают data-line: номер строки в исходном тексте. По нему при переходе «просмотр ↔ правка»
 * находится то же место документа (см. firstVisibleLine и scrollToLine).
 */
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const block = (tag: string) => (props: any) => {
  const { node, children, ...rest } = props;
  return createElement(tag, { ...rest, "data-line": node?.position?.start.line }, children);
};

interface Props {
  text: string;
  /** Что выделить в тексте (результат поиска или поиск по заметке). */
  highlight?: string;
  /** Какое из найденных мест сделать активным и показать на экране (с 0). */
  activeMatch?: number | null;
  /** Сообщает, сколько мест найдено. */
  onMatches?: (count: number) => void;
  /** Если задано, галочки списков задач кликабельны: номер строки и новое значение. */
  onToggleTask?: (line: number, checked: boolean) => void;
  /** Если задано, у картинок есть кнопка «Дорисовать». */
  onDrawImage?: (src: string) => void;
}

/** Заметка как Markdown (таблицы, списки задач, врезки, цвет и шрифт). Сырой HTML не выполняется. */
export default function NoteMarkdown({ text, highlight = "", activeMatch = null, onMatches, onToggleTask, onDrawImage }: Props) {
  const ref = useRef<HTMLDivElement>(null);
  const query = highlight.trim();

  // ПОРЯДОК плагинов важен: врезки до remark-breaks (пока перенос ещё внутри текста)
  const remarkPlugins: NonNullable<Options["remarkPlugins"]> = [
    remarkGfm,
    remarkCallouts,
    remarkBreaks,
    remarkStyledSpans,
    [remarkHighlight, { query }],
  ];

  const components: Components = {
    a: ({ href, children }) => (
      <a href={href} target="_blank" rel="noopener noreferrer">
        {children}
      </a>
    ),
    // чужие картинки по ссылке не грузим (трекинг, чужой контент): показываем ссылкой
    img: ({ src, alt }) =>
      isNoteImage(src) ? (
        <NoteImage src={src} alt={alt ?? ""} onDraw={onDrawImage} />
      ) : src ? (
        <a href={src} target="_blank" rel="noopener noreferrer">
          {alt || src}
        </a>
      ) : null,
    table: (props) => (
      <div className="nt-table" data-line={(props.node as { position?: { start: { line: number } } } | undefined)?.position?.start.line}>
        <table>{props.children}</table>
      </div>
    ),
    p: block("p"),
    h1: block("h1"),
    h2: block("h2"),
    h3: block("h3"),
    h4: block("h4"),
    h5: block("h5"),
    h6: block("h6"),
    pre: block("pre"),
    li: (props) => {
      const line = (props.node as { position?: { start: { line: number } } } | undefined)?.position?.start.line ?? null;
      return (
        <LineContext.Provider value={line}>
          <li data-line={line ?? undefined} className={props.className}>
            {props.children}
          </li>
        </LineContext.Provider>
      );
    },
    input: (props) => <TaskCheckbox checked={!!props.checked} type={props.type} onToggle={onToggleTask} />,
  };

  // найденные места: считаем, отмечаем активное и показываем его на экране
  useEffect(() => {
    const root = ref.current;
    if (!root) return;
    const timer = window.setTimeout(() => {
      const marks = Array.from(root.querySelectorAll("mark"));
      onMatches?.(marks.length);
      marks.forEach((m) => m.classList.remove("active"));
      const target = activeMatch === null ? null : marks[activeMatch];
      if (target) {
        target.classList.add("active");
        target.scrollIntoView({ block: "center", behavior: "smooth" });
      }
    }, 80); // ждём, пока Markdown вставит разметку
    return () => window.clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [query, text, activeMatch]);

  return (
    <div className="nt-content nt-md" ref={ref}>
      <Markdown remarkPlugins={remarkPlugins} components={components}>
        {text}
      </Markdown>
    </div>
  );
}

/** Галочка списка задач. В просмотре заметки кликабельна и сразу меняет `[ ]` на `[x]` в тексте. */
function TaskCheckbox({ checked, type, onToggle }: { checked: boolean; type?: string; onToggle?: (line: number, checked: boolean) => void }) {
  const line = useContext(LineContext);
  if (type !== "checkbox") return <input type={type} checked={checked} readOnly />;

  return (
    <input
      type="checkbox"
      checked={checked}
      disabled={!onToggle || line === null}
      onChange={(e) => line !== null && onToggle?.(line, e.target.checked)}
    />
  );
}

/** Номер строки исходного текста первого блока, который виден на экране под липкой полосой. */
export function firstVisibleLine(root: HTMLElement, scroller: HTMLElement): number | null {
  const top = scroller.getBoundingClientRect().top + BAR_OFFSET;
  for (const el of Array.from(root.querySelectorAll<HTMLElement>("[data-line]"))) {
    if (el.getBoundingClientRect().bottom > top) return Number(el.dataset.line);
  }
  return null;
}

/** Прокручивает к блоку, который содержит строку line (или к ближайшему перед ней). */
export function scrollToLine(root: HTMLElement, line: number): void {
  let best: HTMLElement | null = null;
  for (const el of Array.from(root.querySelectorAll<HTMLElement>("[data-line]"))) {
    if (Number(el.dataset.line) <= line) best = el;
    else break;
  }
  best?.scrollIntoView({ block: "start" }); // отступ под полосу задаёт scroll-margin-top в CSS
}
