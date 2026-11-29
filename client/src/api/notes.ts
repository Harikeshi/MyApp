import { deleteJson, getJson, postBlob, postJson, putJson } from "./http";

export type NoteTag = "task" | "faq";

/** Значения тегов на сервере остаются task и faq; пользователь видит «Запрос» и «FAQ». */
export const NOTE_TAGS: { value: NoteTag; label: string }[] = [
  { value: "task", label: "Запрос" },
  { value: "faq", label: "FAQ" },
];

export const tagLabel = (tag: NoteTag): string => NOTE_TAGS.find((t) => t.value === tag)?.label ?? tag;

/** Строка списка: без содержимого. */
export interface NoteListItem {
  id: number;
  title: string;
  tag: NoteTag;
  updatedAt: string;
  preview: string;
}

export interface Note {
  id: number;
  title: string;
  tag: NoteTag;
  /** Markdown (isMarkdown) или, у старых записей, HTML. Картинки: ![](/notes/images/12). */
  content: string;
  isMarkdown: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface NoteInput {
  title: string;
  tag: NoteTag;
  content: string;
}

export const fetchNotes = (signal?: AbortSignal) => getJson<NoteListItem[]>("/notes", signal);

export const fetchNote = (id: number, signal?: AbortSignal) => getJson<Note>(`/notes/${id}`, signal);

export const createNote = (input: NoteInput) => postJson<Note>("/notes", input);

export const updateNote = (id: number, input: NoteInput) => putJson<Note>(`/notes/${id}`, input);

/** Загружает картинку для записи; возвращает ссылку для текста Markdown. */
export async function uploadNoteImage(blob: Blob): Promise<string> {
  const { id } = await postBlob<{ id: number }>("/notes/images", blob);
  return `/notes/images/${id}`;
}

export const removeNote = (id: number) => deleteJson(`/notes/${id}`);
