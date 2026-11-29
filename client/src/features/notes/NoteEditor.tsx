import { useEffect, useRef, useState, type ClipboardEvent, type DragEvent, type KeyboardEvent } from "react";
import { ApiError, errorMessage } from "../../api/http";
import { NOTE_TAGS, uploadNoteImage, type NoteInput, type NoteTag } from "../../api/notes";
import ConfirmDialog from "../chats/ConfirmDialog";
import { imageToBlob } from "./images";
import NoteMarkdown from "./NoteMarkdown";

const COLORS = ["#c62828", "#e65100", "#1b7f3b", "#2457d6", "#7b1fa2", "#667085"];
const MAX_CONTENT = 9_000_000; // сервер принимает до 10 000 000 символов

interface Props {
  initialTitle: string;
  initialTag: NoteTag;
  initialText: string;
  onSave: (input: NoteInput) => Promise<void>;
  onCancel: () => void;
  /** Сообщает, есть ли несохранённые изменения (вкладка спрашивает подтверждение при уходе). */
  onDirtyChange: (dirty: boolean) => void;
}

/**
 * Форма записи: название, тег и текст в Markdown (цвет, картинки, Tab для отступа). Пока не нажато «Сохранить»,
 * запись только правится в форме и в базу не попадает.
 */
export default function NoteEditor({ initialTitle, initialTag, initialText, onSave, onCancel, onDirtyChange }: Props) {
  const [title, setTitle] = useState(initialTitle);
  const [tag, setTag] = useState<NoteTag>(initialTag);
  const [text, setText] = useState(initialText);
  const [preview, setPreview] = useState(false);
  const [busy, setBusy] = useState(false);
  const [uploading, setUploading] = useState(0);
  const [error, setError] = useState<string | null>(null);
  const [confirmCancel, setConfirmCancel] = useState(false);

  const areaRef = useRef<HTMLTextAreaElement>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const trapTab = useRef(true); // Esc отпускает Tab, чтобы клавиатурой можно было выйти из поля

  const dirty = title !== initialTitle || tag !== initialTag || text !== initialText;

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

  /** Заменяет участок текста (через execCommand, чтобы работали Ctrl+Z и Ctrl+Y) и ставит выделение. */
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

  /** Обрамляет выделенный текст (или заготовку, если ничего не выделено). */
  const wrap = (before: string, after: string, placeholder: string) => {
    const { s, e, value } = selection();
    const chosen = value.slice(s, e) || placeholder;
    replace(s, e, before + chosen + after, s + before.length, s + before.length + chosen.length);
  };

  /** Ставит префикс перед каждой выделенной строкой. */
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

  /** Tab ставит табуляцию; на нескольких строках сдвигает их, Shift+Tab убирает отступ. Esc отпускает Tab. */
  const onKeyDown = (e: KeyboardEvent<HTMLTextAreaElement>) => {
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

    const last = en > s && value[en - 1] === "\n" ? en - 1 : en; // выделение кончается переводом строки: следующую строку не трогаем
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

  const save = async () => {
    if (busy || uploading > 0 || !title.trim()) return;
    if (text.length > MAX_CONTENT) {
      setError("Запись слишком большая.");
      return;
    }

    setBusy(true);
    setError(null);
    try {
      await onSave({ title: title.trim(), tag, content: text });
    } catch (e) {
      setError(errorMessage(e));
      setBusy(false);
    }
  };

  const cancel = () => (dirty ? setConfirmCancel(true) : onCancel());
  const keepFocus = (e: { preventDefault: () => void }) => e.preventDefault(); // кнопки панели не отнимают у текста выделение
  const tools = !preview;

  return (
    <div className="nt-editor">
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

      <div className="nt-toolbar" role="toolbar" aria-label="Форматирование">
        <div className="nt-modes" role="group" aria-label="Режим">
          <button type="button" className={preview ? "" : "on"} onClick={() => setPreview(false)}>
            Текст
          </button>
          <button type="button" className={preview ? "on" : ""} onClick={() => setPreview(true)}>
            Просмотр
          </button>
        </div>
        {tools && (
          <>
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
            <button type="button" title="Код" onMouseDown={keepFocus} onClick={() => wrap("`", "`", "код")}>
              {"</>"}
            </button>
            <button type="button" title="Ссылка" onMouseDown={keepFocus} onClick={link}>
              🔗
            </button>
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
                onClick={() => wrap(`<span style="color:${c}">`, "</span>", "текст")}
              />
            ))}
            <span className="nt-sep" />
            <button type="button" title="Вставить картинку" onMouseDown={keepFocus} onClick={() => fileRef.current?.click()}>
              🖼 Картинка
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
      </div>

      <textarea
        ref={areaRef}
        className="nt-source"
        hidden={preview}
        value={text}
        spellCheck
        placeholder="Текст в Markdown. Tab — отступ, Esc затем Tab — выйти из поля. Картинку можно вставить из буфера или перетащить."
        onChange={(e) => setText(e.target.value)}
        onKeyDown={onKeyDown}
        onFocus={() => (trapTab.current = true)}
        onPaste={onPaste}
        onDrop={onDrop}
      />
      {preview && (
        <div className="nt-surface">
          {text.trim() ? <NoteMarkdown text={text} /> : <p className="nt-muted">Пока пусто</p>}
        </div>
      )}

      {error && (
        <p className="nt-error" role="alert">
          {error}
        </p>
      )}

      <div className="nt-actions">
        <button type="button" className="btn btn-primary" disabled={busy || uploading > 0 || !title.trim()} onClick={() => void save()}>
          {busy ? "Сохраняю…" : uploading > 0 ? "Загружаю картинку…" : "Сохранить"}
        </button>
        <button type="button" className="btn" disabled={busy} onClick={cancel}>
          Отмена
        </button>
        {dirty && <span className="nt-unsaved">Есть несохранённые изменения</span>}
      </div>

      {confirmCancel && (
        <ConfirmDialog
          title="Отменить изменения?"
          message="Всё, что вы изменили в этой заметке, будет потеряно."
          confirmLabel="Отменить"
          onCancel={() => setConfirmCancel(false)}
          onConfirm={() => {
            setConfirmCancel(false);
            onCancel();
          }}
        />
      )}
    </div>
  );
}
