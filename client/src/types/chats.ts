// Типы повторяют контракт сервиса AiChat (AiChat.Api/Dtos/ChatDtos.cs); все id — Guid в виде строки.
export interface AiModel {
  id: string;
  name: string;
  description: string | null;
}

export interface Chat {
  id: string;
  title: string;
  createdAt: string;
  updatedAt: string;
  messageCount: number;
}

export type MessageRole = "user" | "assistant" | "system";

/** Файл, прикреплённый к сообщению (загруженный пользователем или созданный моделью). */
export interface Attachment {
  id: string;
  fileName: string;
  contentType: string;
  fileSize: number;
}

export interface ChatMessage {
  id: string;
  role: MessageRole;
  content: string;
  createdAt: string;
  /** Нет у временного сообщения и у ответов старого сервера. */
  attachments?: Attachment[];
  /** Токены ответа ассистента: сколько ушло на запрос (вся история) и на сам ответ. null/нет — неизвестно. */
  inputTokens?: number | null;
  outputTokens?: number | null;
  /** Когда текст сообщения правили; нет/null — не менялось. */
  editedAt?: string | null;
  /** Ответ оборвался по лимиту длины: его можно продолжить (POST .../messages/{id}/continue). */
  isTruncated?: boolean;
}

/** Что сейчас делает сервер в чате (GET /api/chats/{id}/messages/status). */
export interface GenerationStatus {
  busy: boolean;
  /** idle — ничего не идёт; waiting — модель читает запрос; text — пишет текст; file — пишет файл. */
  phase: "idle" | "waiting" | "text" | "file";
  elapsedSeconds: number;
  /** Приблизительно, по длине полученного текста. */
  outputTokens: number;
  currentFile: string | null;
  filesDone: number;
  startedAt: string | null;
}

/** Файл оборван лимитом длины (сервер помечает его в contentType). */
export const isIncomplete = (a: Attachment): boolean => (a.contentType ?? "").includes("incomplete=1");

/** Ответ POST /api/chats/{id}/messages: сохранённое сообщение пользователя и ответ модели. */
export interface SendMessageResult {
  userMessage: ChatMessage;
  assistantMessage: ChatMessage;
  usage: { inputTokens: number; outputTokens: number };
}

/** Расход токенов за день на одной модели (GET /api/stats/tokens). */
export interface TokenStatRow {
  date: string; // YYYY-MM-DD, местное время клиента
  modelId: string;
  modelName: string;
  inputTokens: number;
  outputTokens: number;
  requests: number;
}

export interface TokenStats {
  days: number;
  from: string; // первый день периода
  to: string; // последний день периода (сегодня)
  rows: TokenStatRow[]; // только дни и модели, на которые были запросы
}
