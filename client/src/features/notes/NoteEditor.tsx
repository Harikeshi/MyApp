import {
  forwardRef,
  useDeferredValue,
  useEffect,
  useImperativeHandle,
  useRef,
  useState,
  type ClipboardEvent,
  type DragEvent,
  type KeyboardEvent,
} from "react";
import { ApiError, errorMessage } from "../../api/http";
import { NOTE_TAGS, uploadNoteImage, type NoteInput, type NoteTag } from "../../api/notes";
import ConfirmDialog from "../chats/ConfirmDialog";
import DrawingDialog from "./DrawingDialog";
import { imageToBlob } from "./images";
import { FONT_SIZES } from "./mdPlugins";
import NoteMarkdown from "./NoteMarkdown";
import { indexOfLine, lineAt, scrollTextareaTo } from "./textareaScroll";

const COLORS = ["#c62828", "#e65100", "#1b7f3b", "#2457d6", "#7b1fa2", "#667085"];
const MAX_CONTENT = 9_000_000; // сервер принимает до 10 000 000 символов

const TABLE_TEMPLATE = "| Колонка 1 | Колонка 2 | Колонка 3 |\n| --- | --- | --- |\n|  |  |  |\n|  |  |  |\n";

export type EditorMode = "text" | "preview" | "split";

/** Что редактор умеет по просьбе вкладки (поиск внутри заметки, возврат к месту при выходе). */
export interface NoteEditorHandle {
  /** Выделяет следующее (или предыдущее) вхождение в тексте; возвращает, сколько их всего. */
  find: (query: string, backwards: boolean) => number;
  /** Номер строки с курсором: по нему просмотр прокручивается к тому же месту. */
  getCaretLine: () => number;
}

interface Props {
  initialTitle: string;
  initialTag: NoteTag;
  initialText: string;
  /** С какой строки начать (место, которое было на экране в просмотре). */
  initialLine?: number | null;
  /** Сохраняет запись. Форма остаётся открытой: можно сразу продолжать править. */
  onSave: (input: NoteInput) => Promise<void>;
  onClose: () => void;
  /** Сообщает, есть ли несохранённые изменения (вкладка спрашивает подтверждение при уходе). */
  onDirtyChange: (dirty: boolean) => void;
}

/**
 * Форма записи: название, тег и текст в Markdown. Сохранение не закрывает форму. Режимы: «Текст», «Просмотр»
 * (одна кнопка переключает) и «Рядом» на широком экране. Alt+↑/↓ двигает строку, Tab ставит отступ,
 * рисунок можно нарисовать с нуля или дорисовать на уже вставленной картинке.
 */
const NoteEditor = forwardRef<NoteEditorHandle, Props>(function NoteEditor(
  { initialTitle, initialTag, initialText, initialLine = null, onSave, onClose, onDirtyChange },
  handleRef,
) {
  const [title, setTitle] = useState(initialTitle);
  const [tag, setTag] = useState<NoteTag>(initialTag);
  const [text, setText] = useState(initialText);
  // то, что лежит в базе: после каждого сохранения обновляется, и «несохранённых изменений» снова нет
  const [saved, setSaved] = useState({ title: initialTitle, tag: initialTag, text: initialText });
  const [mode, setMode] = useState<EditorMode>("text");
  const [busy, setBusy] = useState(false);
  const [justSaved, setJustSaved] = useState(false);
  const [uploading, setUploading] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [confirmClose, setConfirmClose] = useState(false);
  const [drawing, setDrawing] = useState<{ src: string | null } | null>(null);

  const areaRef = useRef<HTMLTextAreaElement>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const trapTab = useRef(true); // Esc отпускает Tab, чтобы клавиатурой можно было выйти из поля

  const dirty = title !== saved.title || tag !== saved.tag || text !== saved.text;
  const previewText = useDeferredValue(text); // просмотр рядом отстаёт на кадр, но не тормозит набор

  useEffect(() => {
    onDirtyChange(dirty);
  }, [dirty, onDirtyChange]);
  useEffect(() => () => onDirtyChange(false), [onDirtyChange]);

  // закрыли страницу с несохранённой записью: браузер переспросит
  useEffect(() => {
    if (!dirty) return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [dirty]);

  // открыли правку из просмотра: ставим курсор и прокручиваем к тому месту, которое было на экране
  useEffect(() => {
    const el = areaRef.current;
    if (!el || initialLine === null) return;
    const frame = requestAnimationFrame(() => {
      const index = indexOfLine(el.value, initialLine);
      el.focus({ preventScroll: true });
      el.setSelectionRange(index, index);
      scrollTextareaTo(el, index);
    });
    return () => cancelAnimationFrame(frame);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useImperativeHandle(handleRef, () => ({
    getCaretLine: () => lineAt(areaRef.current?.value ?? "", areaRef.current?.selectionStart ?? 0),
    find: (query, backwards) => {
      const el = areaRef.current;
      if (!el || !query) return 0;
      const hay = el.value.toLowerCase();
      const q = query.toLowerCase();

      let count = 0;
      for (let i = hay.indexOf(q); i !== -1; i = hay.indexOf(q, i + q.length)) count++;
      if (count === 0) return 0;

      let at = backwards ? hay.lastIndexOf(q, Math.max(0, el.selectionStart - 1)) : hay.indexOf(q, el.selectionEnd);
      if (at === -1) at = backwards ? hay.lastIndexOf(q) : hay.indexOf(q); // по кругу
      if (mode === "preview") setMode("text"); // выделение видно только в поле текста

      requestAnimationFrame(() => {
        el.focus({ preventScroll: true });
        el.setSelectionRange(at, at + q.length);
        scrollTextareaTo(el, Math.max(0, at - 40));
      });
      return count;
    },
  }));

  // ---------- правка текста (через execCommand, чтобы работали Ctrl+Z и Ctrl+Y) ----------

  const replace = (start: number, end: number, value: string, selStart: number, selEnd: number) => {
    const el = areaRef.current;
    if (!el) return;
    el.focus();
    el.setSelectionRange(start, end);
    if (!document.execCommand("insertText", false, value)) {
      el.setRangeText(value, start, end, "end");
      el.dispatchEvent(new Event("input", { bubbles: true }));
    }
    el.setSelectionRange(selStart, selEnd);
  };

  const selection = () => {
    const el = areaRef.current!;
    return { s: el.selectionStart, e: el.selectionEnd, value: el.value };
  };

  const wrap = (before: string, after: string, placeholder: string) => {
    const { s, e, value } = selection();
    const chosen = value.slice(s, e) || placeholder;
    replace(s, e, before + chosen + after, s + before.length, s + before.length + chosen.length);
  };

  const style = (property: string, value: string) => wrap(`<span style="${property}:${value}">`, "</span>", "текст");

  const prefixLines = (prefix: string) => {
    const { s, e, value } = selection();
    const start = value.lastIndexOf("\n", s - 1) + 1;
    const nl = value.indexOf("\n", e);
    const end = nl === -1 ? value.length : nl;
    const lines = value.slice(start, end).split("\n").map((l) => prefix + l);
    replace(start, end, lines.join("\n"), s + prefix.length, e + prefix.length * lines.length);
  };

  const link = () => {
    const { s, e, value } = selection();
    const chosen = value.slice(s, e) || "текст";
    const url = "https://";
    const urlStart = s + chosen.length + 3;
    replace(s, e, `[${chosen}](${url})`, urlStart, urlStart + url.length);
  };

  const insertAtCursor = (md: string) => {
    const { s, e, value } = selection();
    const lead = s > 0 && value[s - 1] !== "\n" ? "\n" : "";
    const insert = `${lead}${md}\n`;
    replace(s, e, insert, s + insert.length, s + insert.length);
  };

  const insertTable = () => {
    const { s, e, value } = selection();
    const lead = s > 0 && value[s - 1] !== "\n" ? "\n\n" : "";
    const insert = lead + TABLE_TEMPLATE;
    const first = s + lead.length + 2; // выделяем «Колонка 1», чтобы сразу вписать своё
    replace(s, e, insert, first, first + "Колонка 1".length);
  };

  const insertCallout = (kind: string) => {
    const { s, e, value } = selection();
    const lead = s > 0 && value[s - 1] !== "\n" ? "\n\n" : "";
    const body = "текст врезки";
    const insert = `${lead}> [!${kind}]\n> ${body}\n`;
    const bodyStart = s + lead.length + `> [!${kind}]\n> `.length;
    replace(s, e, insert, bodyStart, bodyStart + body.length);
  };

  // ---------- картинки и рисование ----------

  const uploadImages = async (files: File[]) => {
    setError(null);
    for (const file of files) {
      setUploading((n) => n + 1);
      try {
        insertAtCursor(`![изображение](${await uploadNoteImage(await imageToBlob(file))})`);
      } catch (e) {
        setError(e instanceof Error && !(e instanceof ApiError) ? e.message : errorMessage(e));
      } finally {
        setUploading((n) => n - 1);
      }
    }
  };

  const imagesOf = (list: FileList | null | undefined) => Array.from(list ?? []).filter((f) => f.type.startsWith("image/"));

  const onPaste = (e: ClipboardEvent<HTMLTextAreaElement>) => {
    const images = imagesOf(e.clipboardData.files);
    if (images.length === 0) return;
    e.preventDefault();
    void uploadImages(images);
  };

  const onDrop = (e: DragEvent<HTMLTextAreaElement>) => {
    const images = imagesOf(e.dataTransfer.files);
    if (images.length === 0) return;
    e.preventDefault();
    void uploadImages(images);
  };

  /** Рисунок готов: новая картинка вставляется в текст, а при «дорисовке» заменяет прежнюю везде, где она вставлена. */
  const finishDrawing = async (image: Blob) => {
    const url = await uploadNoteImage(image);
    const source = drawing?.src ?? null;
    if (source === null) {
      setDrawing(null);
      setMode((m) => (m === "preview" ? "text" : m));
      requestAnimationFrame(() => insertAtCursor(`![рисунок](${url})`));
    } else {
      setText((t) => t.split(source).join(url)); // прежняя картинка без ссылок будет удалена сервером при сохранении
      setDrawing(null);
    }
  };

  // ---------- клавиши ----------

  /** Alt+↑ / Alt+↓: строка (или выделенные строки) меняется местами с соседней. */
  const moveLines = (direction: -1 | 1) => {
    const { s, e, value } = selection();
    const last = e > s && value[e - 1] === "\n" ? e - 1 : e;
    const start = value.lastIndexOf("\n", s - 1) + 1;
    const nl = value.indexOf("\n", last);
    const end = nl === -1 ? value.length : nl;
    const block = value.slice(start, end);

    if (direction === -1) {
      if (start === 0) return;
      const prevStart = value.lastIndexOf("\n", start - 2) + 1;
      const prev = value.slice(prevStart, start - 1);
      replace(prevStart, end, `${block}\n${prev}`, s - prev.length - 1, e - prev.length - 1);
    } else {
      if (end >= value.length) return;
      const nextNl = value.indexOf("\n", end + 1);
      const nextEnd = nextNl === -1 ? value.length : nextNl;
      const next = value.slice(end + 1, nextEnd);
      replace(start, nextEnd, `${next}\n${block}`, s + next.length + 1, e + next.length + 1);
    }
  };

  /** Tab ставит табуляцию; на нескольких строках сдвигает их, Shift+Tab убирает отступ. Esc отпускает Tab. */
  const onKeyDown = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "s") {
      e.preventDefault();
      void save();
      return;
    }
    if (e.altKey && !e.ctrlKey && !e.metaKey && !e.shiftKey && (e.key === "ArrowUp" || e.key === "ArrowDown")) {
      e.preventDefault();
      moveLines(e.key === "ArrowUp" ? -1 : 1);
      return;
    }
    if (e.key === "Escape") {
      trapTab.current = false;
      return;
    }
    if (e.key !== "Tab" || !trapTab.current || e.nativeEvent.isComposing) return;
    e.preventDefault();

    const { s, e: en, value } = selection();
    if (!e.shiftKey && s === en) {
      replace(s, en, "\t", s + 1, s + 1);
      return;
    }

    const last = en > s && value[en - 1] === "\n" ? en - 1 : en;
    const start = value.lastIndexOf("\n", s - 1) + 1;
    const nl = value.indexOf("\n", last);
    const end = nl === -1 ? value.length : nl;

    let first = 0;
    let total = 0;
    const lines = value
      .slice(start, end)
      .split("\n")
      .map((line, i) => {
        if (!e.shiftKey) {
          total += 1;
          if (i === 0) first = 1;
          return "\t" + line;
        }
        const cut = /^(\t| {1,4})/.exec(line)?.[0].length ?? 0;
        total -= cut;
        if (i === 0) first = -cut;
        return line.slice(cut);
      });
    replace(start, end, lines.join("\n"), Math.max(start, s + first), Math.max(start, en + total));
  };

  // ---------- сохранение и выход ----------

  const save = async () => {
    if (busy || uploading > 0 || !title.trim()) return;
    if (text.length > MAX_CONTENT) {
      setError("Заметка слишком большая.");
      return;
    }

    setBusy(true);
    setError(null);
    try {
      await onSave({ title: title.trim(), tag, content: text });
      setSaved({ title, tag, text });        // форма остаётся открытой
      setJustSaved(true);
      window.setTimeout(() => setJustSaved(false), 2500);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  const close = () => (dirty ? setConfirmClose(true) : onClose());
  const keepFocus = (e: { preventDefault: () => void }) => e.preventDefault(); // кнопки панели не отнимают у текста выделение

  const showText = mode !== "preview";
  const showPreview = mode !== "text";
  const tools = showText;

  return (
    <div className="nt-editor">
      <div className="nt-edit-head">
        <input
          type="text"
          className="nt-title-input"
          value={title}
          maxLength={200}
          placeholder="Название заметки"
          autoFocus={initialTitle === ""}
          onChange={(e) => setTitle(e.target.value)}
        />
        <div className="nt-tags" role="radiogroup" aria-label="Тег">
          {NOTE_TAGS.map((t) => (
            <button
              key={t.value}
              type="button"
              role="radio"
              aria-checked={tag === t.value}
              className={tag === t.value ? `nt-tag nt-tag-${t.value} on` : `nt-tag nt-tag-${t.value}`}
              onClick={() => setTag(t.value)}
            >
              {t.label}
            </button>
          ))}
        </div>
      </div>

      <div className="nt-toolbar" role="toolbar" aria-label="Форматирование">
        {/* одна кнопка: показывает, куда переключит */}
        <button type="button" className="nt-modebtn" onClick={() => setMode(mode === "text" ? "preview" : "text")}>
          {mode === "text" ? "👁 Просмотр" : "✎ Текст"}
        </button>
        <button
          type="button"
          className={mode === "split" ? "nt-splitbtn on" : "nt-splitbtn"}
          title="Текст и просмотр рядом"
          onClick={() => setMode(mode === "split" ? "text" : "split")}
        >
          ◫ Рядом
        </button>

        {tools && (
          <>
            <span className="nt-sep" />
            <button type="button" title="Жирный" onMouseDown={keepFocus} onClick={() => wrap("**", "**", "текст")}>
              <b>Ж</b>
            </button>
            <button type="button" title="Курсив" onMouseDown={keepFocus} onClick={() => wrap("*", "*", "текст")}>
              <i>К</i>
            </button>
            <button type="button" title="Зачёркнутый" onMouseDown={keepFocus} onClick={() => wrap("~~", "~~", "текст")}>
              <s>З</s>
            </button>
            <button type="button" title="Заголовок" onMouseDown={keepFocus} onClick={() => prefixLines("## ")}>
              H
            </button>
            <button type="button" title="Список" onMouseDown={keepFocus} onClick={() => prefixLines("- ")}>
              • —
            </button>
            <button type="button" title="Список задач" onMouseDown={keepFocus} onClick={() => prefixLines("- [ ] ")}>
              ☑
            </button>
            <button type="button" title="Цитата" onMouseDown={keepFocus} onClick={() => prefixLines("> ")}>
              ❝
            </button>
            <button type="button" title="Код" onMouseDown={keepFocus} onClick={() => wrap("`", "`", "код")}>
              {"</>"}
            </button>
            <button type="button" title="Ссылка" onMouseDown={keepFocus} onClick={link}>
              🔗
            </button>
            <button type="button" title="Таблица" onMouseDown={keepFocus} onClick={insertTable}>
              ▦ Таблица
            </button>
            <select
              className="nt-fontsel"
              aria-label="Врезка"
              title="Врезка (рамка с заголовком)"
              value=""
              onChange={(e) => e.target.value && insertCallout(e.target.value)}
            >
              <option value="">Врезка</option>
              <option value="NOTE">Заметка</option>
              <option value="TIP">Совет</option>
              <option value="IMPORTANT">Важно</option>
              <option value="WARNING">Внимание</option>
              <option value="CAUTION">Осторожно</option>
            </select>
            <span className="nt-sep" />
            <select
              className="nt-fontsel"
              aria-label="Шрифт выделенного текста"
              title="Шрифт выделенного текста"
              value=""
              onChange={(e) => e.target.value && style("font-family", e.target.value)}
            >
              <option value="">Шрифт</option>
              <option value="sans-serif">Без засечек</option>
              <option value="serif">С засечками</option>
              <option value="monospace">Моноширинный</option>
            </select>
            <select
              className="nt-fontsel"
              aria-label="Размер выделенного текста"
              title="Размер выделенного текста"
              value=""
              onChange={(e) => e.target.value && style("font-size", `${e.target.value}px`)}
            >
              <option value="">Размер</option>
              {FONT_SIZES.map((n) => (
                <option key={n} value={n}>
                  {n} px
                </option>
              ))}
            </select>
            <span className="nt-sep" />
            {COLORS.map((c) => (
              <button
                key={c}
                type="button"
                className="nt-swatch"
                title="Цвет выделенного текста"
                aria-label={`Цвет ${c}`}
                style={{ background: c }}
                onMouseDown={keepFocus}
                onClick={() => style("color", c)}
              />
            ))}
            <span className="nt-sep" />
            <button type="button" title="Вставить картинку" onMouseDown={keepFocus} onClick={() => fileRef.current?.click()}>
              🖼 Картинка
            </button>
            <button type="button" title="Нарисовать рисунок" onMouseDown={keepFocus} onClick={() => setDrawing({ src: null })}>
              🖌 Рисунок
            </button>
            <input
              ref={fileRef}
              type="file"
              accept="image/*"
              multiple
              hidden
              onChange={(e) => {
                const files = imagesOf(e.target.files);
                e.target.value = "";
                if (files.length > 0) void uploadImages(files);
              }}
            />
          </>
        )}
        {showPreview && !tools && <span className="nt-hint">Чтобы дорисовать картинку, нажмите «✏ Дорисовать» на ней</span>}
      </div>

      <div className={`nt-edit-body nt-mode-${mode}`}>
        <textarea
          ref={areaRef}
          className="nt-source"
          hidden={!showText}
          value={text}
          spellCheck
          placeholder="Текст в Markdown. Tab: отступ (Esc, затем Tab: выйти из поля). Alt+↑/↓: переместить строку. Ctrl+S: сохранить."
          onChange={(e) => setText(e.target.value)}
          onKeyDown={onKeyDown}
          onFocus={() => (trapTab.current = true)}
          onPaste={onPaste}
          onDrop={onDrop}
        />
        {showPreview && (
          <div className="nt-surface">
            {previewText.trim() ? (
              <NoteMarkdown text={previewText} onDrawImage={(src) => setDrawing({ src })} />
            ) : (
              <p className="nt-muted">Пока пусто</p>
            )}
          </div>
        )}
      </div>

      {error && (
        <p className="nt-error" role="alert">
          {error}
        </p>
      )}

      <div className="nt-actions">
        <button type="button" className="btn btn-primary" disabled={busy || uploading > 0 || !title.trim()} onClick={() => void save()}>
          {busy ? "Сохраняю…" : uploading > 0 ? "Загружаю картинку…" : "Сохранить"}
        </button>
        <button type="button" className="btn" disabled={busy} onClick={close}>
          Закрыть
        </button>
        {justSaved && !dirty && <span className="nt-saved">Сохранено</span>}
        {dirty && <span className="nt-unsaved">Есть несохранённые изменения</span>}
      </div>

      {drawing && (
        <DrawingDialog background={drawing.src ?? undefined} onDone={finishDrawing} onClose={() => setDrawing(null)} />
      )}

      {confirmClose && (
        <ConfirmDialog
          title="Закрыть без сохранения?"
          message="Всё, что вы изменили после последнего сохранения, будет потеряно."
          confirmLabel="Закрыть"
          onCancel={() => setConfirmClose(false)}
          onConfirm={() => {
            setConfirmClose(false);
            onClose();
          }}
        />
      )}
    </div>
  );
});

export default NoteEditor;
