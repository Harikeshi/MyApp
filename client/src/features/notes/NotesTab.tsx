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
import NoteEditor from "./NoteEditor";
import NoteMarkdown from "./NoteMarkdown";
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

/**
 * Вкладка «Заметки»: слева «Добавить заметку» и список, справа заметка (Markdown) или форма. Выбранная заметка
 * показывается без правки; в базу заметка попадает только по кнопке «Сохранить». На телефоне сначала виден список.
 */
export default function NotesTab({ active, focus }: { active: boolean; focus: NoteFocus | null }) {
  const [items, setItems] = useState<NoteListItem[]>([]);
  const [loaded, setLoaded] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [mode, setMode] = useState<Mode>("none");
  const [current, setCurrent] = useState<Note | null>(null);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [converting, setConverting] = useState(false);
  const [highlight, setHighlight] = useState(""); // что искали: выделяется в тексте заметки
  const [filter, setFilter] = useState<TagFilter>("all");
  const [sidebarOpen, setSidebarOpen] = useState(true); // на телефоне это и есть «показать список»

  const [menu, setMenu] = useState<{ anchor: DOMRect; items: MenuItem[] } | null>(null);
  const [toDelete, setToDelete] = useState<{ id: number; title: string } | null>(null);
  const [guard, setGuard] = useState<(() => void) | null>(null); // действие, ждущее подтверждения «потерять изменения»

  const dirtyRef = useRef(false);
  const onDirtyChange = useCallback((dirty: boolean) => {
    dirtyRef.current = dirty;
  }, []);
  const loadSeq = useRef(0);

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

  const open = useCallback(
    async (id: number, query = ""): Promise<Note | null> => {
      const seq = ++loadSeq.current;
      try {
        const note = await fetchNote(id);
        if (seq !== loadSeq.current) return null; // пока грузилась эта заметка, выбрали другую
        dirtyRef.current = false;
        setCurrent(note);
        setDraft(null);
        setHighlight(query);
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

  const showList = () => {
    setMode("none");
    setCurrent(null);
    setDraft(null);
    setSidebarOpen(true);
  };

  const startCreate = () => {
    loadSeq.current++;
    dirtyRef.current = false;
    setCurrent(null);
    setHighlight("");
    setDraft({ title: "", tag: "task", text: "" });
    setMode("create");
    collapseOnMobile();
  };

  /** Открывает форму правки. Старую заметку (HTML) сначала переводит в Markdown. */
  const beginEdit = async (note: Note) => {
    setHighlight("");
    if (note.isMarkdown) {
      setDraft({ title: note.title, tag: note.tag, text: note.content });
      setMode("edit");
      return;
    }
    setConverting(true);
    try {
      setDraft({ title: note.title, tag: note.tag, text: await legacyHtmlToMarkdown(note.content) });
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

  const save = async (input: NoteInput) => {
    const saved = current && mode === "edit" ? await updateNote(current.id, input) : await createNote(input);
    dirtyRef.current = false;
    setCurrent(saved);
    setDraft(null);
    setMode("view");
    void loadList();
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

      <section className="nt-main">
        {/* Полоса остаётся сверху при прокрутке: «Редактировать» всегда под рукой. На телефоне слева «← Заметки» (список). */}
        <div className="nt-bar">
          <button type="button" className="nt-link nt-back" onClick={() => guarded(showList)}>
            ← Заметки
          </button>
          {mode === "view" && current && (
            <button type="button" className="nt-link nt-edit" disabled={converting} onClick={() => void beginEdit(current)}>
              {converting ? "Подготовка…" : "Редактировать"}
            </button>
          )}
        </div>

        {error && (
          <p className="nt-error" role="alert">
            {error}
          </p>
        )}

        {mode === "none" && <p className="nt-muted nt-placeholder">Выберите заметку слева или добавьте новую.</p>}

        {mode === "view" && current && (
          <article className="nt-view">
            <header className="nt-view-head">
              <h2>{current.title}</h2>
              <span className={`nt-tag nt-tag-${current.tag}`}>{tagLabel(current.tag)}</span>
              <span className="nt-item-date">изменено {formatDate(current.updatedAt)}</span>
            </header>

            {highlight && (
              <p className="nt-found">
                Найдено: <mark>{highlight}</mark>
                <button type="button" className="nt-link" onClick={() => setHighlight("")}>
                  убрать выделение
                </button>
              </p>
            )}

            {current.isMarkdown ? (
              <NoteMarkdown text={current.content} highlight={highlight} />
            ) : (
              // старая заметка с HTML: очищена по белому списку; после первой правки станет Markdown
              <div className="nt-content" dangerouslySetInnerHTML={{ __html: sanitizeHtml(current.content) }} />
            )}
          </article>
        )}

        {(mode === "create" || mode === "edit") && draft && (
          <NoteEditor
            key={mode === "edit" ? `edit-${current?.id}` : "create"}
            initialTitle={draft.title}
            initialTag={draft.tag}
            initialText={draft.text}
            onSave={save}
            onDirtyChange={onDirtyChange}
            onCancel={() => {
              dirtyRef.current = false;
              if (mode === "edit" && current) {
                setDraft(null);
                setMode("view");
              } else {
                showList();
              }
            }}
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
