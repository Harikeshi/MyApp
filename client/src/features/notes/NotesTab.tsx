import { useCallback, useEffect, useRef, useState } from "react";
import { errorMessage } from "../../api/http";
import {
  createNote,
  fetchNote,
  fetchNotes,
  NOTE_TAGS,
  removeNote,
  tagLabel,
  updateNote,
  type Note,
  type NoteInput,
  type NoteListItem,
  type NoteTag,
} from "../../api/notes";
import ChatActionsMenu, { type MenuItem } from "../chats/ChatActionsMenu";
import ConfirmDialog from "../chats/ConfirmDialog";
import { legacyHtmlToMarkdown } from "./legacy";
import NoteEditor, { type NoteEditorHandle } from "./NoteEditor";
import NoteMarkdown, { firstVisibleLine, scrollToLine } from "./NoteMarkdown";
import { resetNoteImages } from "./noteImages";
import { sanitizeHtml } from "./sanitize";
import "./notes.css";

/** Переход из поиска: открыть заметку и показать найденное место. nonce нужен, чтобы тот же переход сработал повторно. */
export interface NoteFocus {
  id: number;
  query?: string;
  nonce: number;
}

type Mode = "none" | "view" | "edit" | "create";
type TagFilter = "all" | NoteTag;
interface Draft {
  title: string;
  tag: NoteTag;
  text: string;
}

const MOBILE_QUERY = "(max-width: 720px)";
const isMobile = () => window.matchMedia(MOBILE_QUERY).matches;

const dateFormat = new Intl.DateTimeFormat("ru-RU", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });
const formatDate = (iso: string) => dateFormat.format(new Date(iso));

/** Меняет `[ ]` на `[x]` (и обратно) в строке line (с 1) списка задач; остальной текст не трогает. */
function toggleCheckbox(content: string, line: number, checked: boolean): string {
  const lines = content.split("\n");
  const index = line - 1;
  if (index < 0 || index >= lines.length) return content;

  lines[index] = lines[index].replace(/^(\s*(?:[-*+]|\d+[.)])\s+\[)[ xX](\])/, `$1${checked ? "x" : " "}$2`);
  return lines.join("\n");
}

/**
 * Вкладка «Заметки»: слева список, справа заметка (Markdown) или форма. В полосе сверху (она остаётся при прокрутке):
 * «Редактировать» слева и поиск по заметке рядом. На телефоне сначала виден список.
 */
export default function NotesTab({ active, focus }: { active: boolean; focus: NoteFocus | null }) {
  const [items, setItems] = useState<NoteListItem[]>([]);
  const [loaded, setLoaded] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [mode, setMode] = useState<Mode>("none");
  const [current, setCurrent] = useState<Note | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [editSession, setEditSession] = useState(0); // новая правка = новая форма; сохранение форму не пересоздаёт
  const [editStartLine, setEditStartLine] = useState<number | null>(null);
  const [pendingLine, setPendingLine] = useState<number | null>(null); // к какой строке прокрутить просмотр
  const [converting, setConverting] = useState(false);
  const [filter, setFilter] = useState<TagFilter>("all");
  const [sidebarOpen, setSidebarOpen] = useState(true); // на телефоне это и есть «показать список»

  // выделение: результат общего поиска (сбрасывается кликом по заметке) и поиск по заметке (find)
  const [resultHighlight, setResultHighlight] = useState("");
  const [find, setFind] = useState("");
  const [findIndex, setFindIndex] = useState(0);
  const [matchCount, setMatchCount] = useState(0);

  const [menu, setMenu] = useState<{ anchor: DOMRect; items: MenuItem[] } | null>(null);
  const [toDelete, setToDelete] = useState<{ id: number; title: string } | null>(null);
  const [guard, setGuard] = useState<(() => void) | null>(null); // действие, ждущее подтверждения «потерять изменения»

  const dirtyRef = useRef(false);
  const onDirtyChange = useCallback((dirty: boolean) => {
    dirtyRef.current = dirty;
  }, []);
  const loadSeq = useRef(0);
  const mainRef = useRef<HTMLElement>(null);
  const editorRef = useRef<NoteEditorHandle>(null);

  // выход из аккаунта размонтирует вкладку: загруженные картинки не оставляем
  useEffect(() => resetNoteImages, []);

  const loadList = useCallback(async () => {
    try {
      setItems(await fetchNotes());
      setError(null);
    } catch (e) {
      setError(`Не удалось загрузить заметки: ${errorMessage(e)}`);
    } finally {
      setLoaded(true);
    }
  }, []);

  useEffect(() => {
    if (active) void loadList();
  }, [active, loadList]);

  /** Выполняет действие, а если в форме есть несохранённый текст, сначала спрашивает. */
  const guarded = (action: () => void) => {
    if (dirtyRef.current) setGuard(() => action);
    else action();
  };

  const collapseOnMobile = () => {
    if (isMobile()) setSidebarOpen(false);
  };

  const resetFind = () => {
    setFind("");
    setFindIndex(0);
    setMatchCount(0);
  };

  const open = useCallback(
    async (id: number, query = ""): Promise<Note | null> => {
      const seq = ++loadSeq.current;
      try {
        const note = await fetchNote(id);
        if (seq !== loadSeq.current) return null; // пока грузилась эта заметка, выбрали другую
        dirtyRef.current = false;
        setCurrent(note);
        setDraft(null);
        setResultHighlight(query);
        setFind("");
        setFindIndex(0);
        setMode("view");
        setError(null);
        return note;
      } catch (e) {
        if (seq === loadSeq.current) setError(errorMessage(e));
        void loadList(); // например, заметка уже удалена в другой вкладке
        return null;
      }
    },
    [loadList],
  );

  useEffect(() => {
    if (!focus) return;
    guarded(() => {
      void open(focus.id, focus.query);
      collapseOnMobile();
    });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [focus]);

  // вернулись из правки в просмотр: показываем то место, где стоял курсор
  useEffect(() => {
    if (mode !== "view" || pendingLine === null) return;
    const root = mainRef.current?.querySelector<HTMLElement>(".nt-md");
    if (root) scrollToLine(root, pendingLine);
    setPendingLine(null);
  }, [mode, pendingLine]);

  const showList = () => {
    setMode("none");
    setCurrent(null);
    setDraft(null);
    resetFind();
    setSidebarOpen(true);
  };

  const startCreate = () => {
    loadSeq.current++;
    dirtyRef.current = false;
    setCurrent(null);
    setResultHighlight("");
    resetFind();
    setDraft({ title: "", tag: "task", text: "" });
    setEditStartLine(null);
    setEditSession((n) => n + 1);
    setMode("create");
    collapseOnMobile();
  };

  /** Открывает форму правки на том же месте, которое видно в просмотре. Старую заметку (HTML) сначала переводит в Markdown. */
  const beginEdit = async (note: Note) => {
    const root = mainRef.current?.querySelector<HTMLElement>(".nt-md");
    const line = mode === "view" && root && mainRef.current ? firstVisibleLine(root, mainRef.current) : null;

    setResultHighlight("");
    resetFind();
    if (note.isMarkdown) {
      setDraft({ title: note.title, tag: note.tag, text: note.content });
      setEditStartLine(line);
      setEditSession((n) => n + 1);
      setMode("edit");
      return;
    }
    setConverting(true);
    try {
      setDraft({ title: note.title, tag: note.tag, text: await legacyHtmlToMarkdown(note.content) });
      setEditStartLine(null);
      setEditSession((n) => n + 1);
      setMode("edit");
    } catch (e) {
      setError(`Не удалось подготовить заметку к правке: ${errorMessage(e)}`);
    } finally {
      setConverting(false);
    }
  };

  const edit = async (id: number) => {
    const note = current?.id === id ? current : await open(id);
    if (note) await beginEdit(note);
    collapseOnMobile();
  };

  /** Сохраняет и остаётся в форме: можно продолжать правку. Новая заметка после первого сохранения становится обычной. */
  const save = async (input: NoteInput) => {
    const saved = current ? await updateNote(current.id, input) : await createNote(input);
    dirtyRef.current = false;
    setCurrent(saved);
    if (mode === "create") setMode("edit");
    void loadList();
  };

  /** Выход из формы: показываем просмотр на том месте, где был курсор. */
  const closeEditor = () => {
    const line = editorRef.current?.getCaretLine() ?? null;
    dirtyRef.current = false;
    setDraft(null);
    if (current) {
      setPendingLine(line);
      setMode("view");
    } else {
      showList();
    }
  };

  /** Галочка в просмотре: меняем текст и сразу сохраняем. */
  const toggleTask = async (line: number, checked: boolean) => {
    if (!current) return;
    const content = toggleCheckbox(current.content, line, checked);
    if (content === current.content) return;

    const previous = current;
    setCurrent({ ...current, content });
    try {
      setCurrent(await updateNote(current.id, { title: current.title, tag: current.tag, content }));
      void loadList();
    } catch (e) {
      setCurrent(previous);
      setError(errorMessage(e));
    }
  };

  const remove = async (id: number) => {
    try {
      await removeNote(id);
    } catch (e) {
      setError(errorMessage(e));
    }
    if (current?.id === id) {
      loadSeq.current++;
      dirtyRef.current = false;
      showList();
    }
    void loadList();
  };

  // ---------- поиск внутри заметки ----------

  const editing = mode === "edit" || mode === "create";
  const canFind = editing || (mode === "view" && !!current?.isMarkdown);

  const findStep = (backwards: boolean) => {
    if (!find.trim()) return;
    if (editing) {
      setMatchCount(editorRef.current?.find(find, backwards) ?? 0);
    } else if (matchCount > 0) {
      setFindIndex((i) => (i + (backwards ? -1 : 1) + matchCount) % matchCount);
    }
  };

  const highlight = find.trim() || resultHighlight;
  const activeMatch = find.trim() ? findIndex : resultHighlight ? 0 : null;

  const shown = filter === "all" ? items : items.filter((n) => n.tag === filter);

  const openMenu = (n: NoteListItem, anchor: DOMRect) =>
    setMenu({
      anchor,
      items: [
        { label: "Редактировать", icon: "✏️", onClick: () => guarded(() => void edit(n.id)) },
        { label: "Удалить", icon: "🗑", danger: true, onClick: () => setToDelete({ id: n.id, title: n.title }) },
      ],
    });

  return (
    <div className="nt" data-side={sidebarOpen ? "open" : "closed"}>
      <aside className="nt-side">
        <div className="nt-side-head">
          <button type="button" className="btn btn-primary nt-add" onClick={() => guarded(startCreate)}>
            + Добавить заметку
          </button>
          <div className="nt-filter" role="group" aria-label="Тег">
            <button type="button" className={filter === "all" ? "on" : ""} aria-pressed={filter === "all"} onClick={() => setFilter("all")}>
              Все
            </button>
            {NOTE_TAGS.map((t) => (
              <button key={t.value} type="button" className={filter === t.value ? "on" : ""} aria-pressed={filter === t.value} onClick={() => setFilter(t.value)}>
                {t.label}
              </button>
            ))}
          </div>
        </div>

        <ul className="nt-list">
          {shown.map((n) => (
            <li key={n.id}>
              <div className={current?.id === n.id && mode !== "create" ? "nt-row active" : "nt-row"}>
                <button
                  type="button"
                  className="nt-item"
                  onClick={() =>
                    guarded(() => {
                      void open(n.id);
                      collapseOnMobile();
                    })
                  }
                >
                  <span className="nt-item-top">
                    <span className="nt-item-title">{n.title}</span>
                    <span className={`nt-tag nt-tag-${n.tag}`}>{tagLabel(n.tag)}</span>
                  </span>
                  {n.preview && <span className="nt-item-prev">{n.preview}</span>}
                  <span className="nt-item-date">{formatDate(n.updatedAt)}</span>
                </button>
                <button
                  type="button"
                  className="more-btn"
                  aria-label={`Действия с заметкой ${n.title}`}
                  aria-haspopup="menu"
                  onClick={(e) => openMenu(n, e.currentTarget.getBoundingClientRect())}
                >
                  ⋯
                </button>
              </div>
            </li>
          ))}
        </ul>
        {loaded && shown.length === 0 && <p className="nt-muted">Заметок пока нет</p>}
      </aside>

      <section className="nt-main" ref={mainRef} data-mode={editing ? "editing" : mode}>
        {/* Полоса остаётся сверху при прокрутке. Слева «Редактировать», рядом поиск по заметке. */}
        <div className="nt-bar">
          <button type="button" className="nt-link nt-back" onClick={() => guarded(showList)}>
            ← Заметки
          </button>
          {mode === "view" && current && (
            <button type="button" className="nt-link nt-edit" disabled={converting} onClick={() => void beginEdit(current)}>
              {converting ? "Подготовка…" : "Редактировать"}
            </button>
          )}
          {editing && (
            <button type="button" className="nt-link nt-edit" onClick={closeEditor}>
              Закрыть
            </button>
          )}

          {canFind && (
            <div className="nt-find" role="search">
              <input
                type="search"
                value={find}
                placeholder="Найти в заметке"
                aria-label="Найти в заметке"
                onChange={(e) => {
                  setFind(e.target.value);
                  setFindIndex(0);
                  if (editing) setMatchCount(0);
                }}
                onKeyDown={(e) => {
                  if (e.key === "Enter") {
                    e.preventDefault();
                    findStep(e.shiftKey);
                  } else if (e.key === "Escape") {
                    resetFind();
                  }
                }}
              />
              {find.trim() && (
                <>
                  <span className="nt-find-count">
                    {matchCount === 0 ? "нет" : editing ? `${matchCount}` : `${findIndex + 1}/${matchCount}`}
                  </span>
                  <button type="button" aria-label="Предыдущее" onClick={() => findStep(true)}>
                    ▲
                  </button>
                  <button type="button" aria-label="Следующее" onClick={() => findStep(false)}>
                    ▼
                  </button>
                  <button type="button" aria-label="Очистить поиск" onClick={resetFind}>
                    ✕
                  </button>
                </>
              )}
            </div>
          )}
        </div>

        {error && (
          <p className="nt-error" role="alert">
            {error}
          </p>
        )}

        {mode === "none" && <p className="nt-muted nt-placeholder">Выберите заметку слева или добавьте новую.</p>}

        {mode === "view" && current && (
          // клик по заметке снимает выделение, оставшееся от общего поиска
          <article className="nt-view" onClick={() => resultHighlight && setResultHighlight("")}>
            <header className="nt-view-head">
              <h2>{current.title}</h2>
              <span className={`nt-tag nt-tag-${current.tag}`}>{tagLabel(current.tag)}</span>
              <span className="nt-item-date">изменено {formatDate(current.updatedAt)}</span>
            </header>

            {current.isMarkdown ? (
              <NoteMarkdown
                text={current.content}
                highlight={highlight}
                activeMatch={activeMatch}
                onMatches={setMatchCount}
                onToggleTask={(line, checked) => void toggleTask(line, checked)}
              />
            ) : (
              // старая заметка с HTML: очищена по белому списку; после первой правки станет Markdown
              <div className="nt-content" dangerouslySetInnerHTML={{ __html: sanitizeHtml(current.content) }} />
            )}
          </article>
        )}

        {editing && draft && (
          <NoteEditor
            key={`editor-${editSession}`}
            ref={editorRef}
            initialTitle={draft.title}
            initialTag={draft.tag}
            initialText={draft.text}
            initialLine={editStartLine}
            onSave={save}
            onDirtyChange={onDirtyChange}
            onClose={closeEditor}
          />
        )}
      </section>

      {menu && <ChatActionsMenu anchor={menu.anchor} items={menu.items} onClose={() => setMenu(null)} />}

      {toDelete && (
        <ConfirmDialog
          title="Удалить заметку?"
          message={`«${toDelete.title}» будет удалена вместе с картинками.`}
          confirmLabel="Удалить"
          onCancel={() => setToDelete(null)}
          onConfirm={() => {
            const target = toDelete;
            setToDelete(null);
            void remove(target.id);
          }}
        />
      )}

      {guard && (
        <ConfirmDialog
          title="Уйти без сохранения?"
          message="В форме есть несохранённые изменения, они будут потеряны."
          confirmLabel="Уйти"
          onCancel={() => setGuard(null)}
          onConfirm={() => {
            const action = guard;
            setGuard(null);
            dirtyRef.current = false;
            action();
          }}
        />
      )}
    </div>
  );
}
