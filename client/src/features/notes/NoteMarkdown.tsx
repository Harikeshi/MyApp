import { useEffect, useRef, useState } from "react";
import Markdown, { type Components, type Options } from "react-markdown";
import remarkBreaks from "remark-breaks";
import remarkGfm from "remark-gfm";
import { remarkColorSpans, remarkHighlight } from "./mdPlugins";
import { isNoteImage, loadNoteImage } from "./noteImages";

function NoteImage({ src, alt }: { src: string; alt: string }) {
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
  return <img src={url} alt={alt} />;
}

const components: Components = {
  a: ({ href, children }) => (
    <a href={href} target="_blank" rel="noopener noreferrer">
      {children}
    </a>
  ),
  // чужие картинки по ссылке не грузим (трекинг, чужой контент): показываем ссылкой
  img: ({ src, alt }) =>
    isNoteImage(src) ? (
      <NoteImage src={src} alt={alt ?? ""} />
    ) : src ? (
      <a href={src} target="_blank" rel="noopener noreferrer">
        {alt || src}
      </a>
    ) : null,
  table: ({ children }) => (
    <div className="nt-table">
      <table>{children}</table>
    </div>
  ),
};

interface Props {
  text: string;
  /** Что выделить в тексте (результат поиска); первое вхождение прокручивается на экран. */
  highlight?: string;
}

/** Заметка как Markdown (таблицы, списки задач, зачёркивание, цвет). Сырой HTML не выполняется. */
export default function NoteMarkdown({ text, highlight = "" }: Props) {
  const ref = useRef<HTMLDivElement>(null);
  const query = highlight.trim();

  const remarkPlugins: NonNullable<Options["remarkPlugins"]> = [remarkGfm, remarkBreaks, remarkColorSpans, [remarkHighlight, { query }]];

  // к найденному месту: ждём кадр, пока Markdown вставит разметку
  useEffect(() => {
    if (!query) return;
    const timer = window.setTimeout(() => ref.current?.querySelector("mark")?.scrollIntoView({ block: "center", behavior: "smooth" }), 80);
    return () => window.clearTimeout(timer);
  }, [query, text]);

  return (
    <div className="nt-content nt-md" ref={ref}>
      <Markdown remarkPlugins={remarkPlugins} components={components}>
        {text}
      </Markdown>
    </div>
  );
}
