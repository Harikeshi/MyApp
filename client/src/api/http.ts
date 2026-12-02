// Единственное место, где клиент знает про токен и fetch для запросов от имени пользователя.
import { getToken, notifyUnauthorized, refreshSession } from "./session";

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    message: string,
    /** true: сессия закончилась, приложение уже вернуло пользователя на страницу входа. */
    public readonly sessionEnded = false,
  ) {
    super(message);
    this.name = "ApiError";
  }
}

/** Текст ошибки для пользователя: сообщение сервера или «нет связи». */
export const errorMessage = (e: unknown): string => (e instanceof ApiError ? e.message : "Нет связи с сервером");

/** Сообщение сервера из тела ответа ({ error } у чатов, { detail }/{ errors }/{ title } у ProblemDetails MyApp). */
async function serverMessage(res: Response): Promise<string | null> {
  try {
    const data = (await res.json()) as { error?: unknown; detail?: unknown; errors?: unknown; title?: unknown };
    for (const value of [data.error, data.detail]) {
      if (typeof value === "string" && value) return value;
    }
    if (data.errors && typeof data.errors === "object") {
      const text = Object.values(data.errors as Record<string, unknown>)
        .flat()
        .filter((v): v is string => typeof v === "string")
        .join(" ");
      if (text) return text;
    }
    if (typeof data.title === "string" && data.title) return data.title;
  } catch {
    /* тело не JSON */
  }
  return null;
}

/**
 * fetch с токеном. Ответ 401 — токен доступа мог просто истечь: один раз обновляем его через refresh-токен
 * и повторяем запрос.
 *  * refresh отказал (cookie нет, сессия закрыта) — сессия закончилась, возвращаем на страницу входа;
 *  * refresh прошёл, а сервис всё равно ответил 401 — сессия жива, токен свежий, но этот сервис не смог его проверить
 *    (например, не достучался до ключей аккаунтов). Выход тут не поможет: показываем ошибку, пользователь остаётся в приложении.
 */
async function authFetch(path: string, init: RequestInit): Promise<Response> {
  const attempt = () => {
    const headers = { ...(init.headers as Record<string, string> | undefined), Authorization: `Bearer ${getToken()}` };
    return fetch(path, { ...init, headers });
  };
  const sessionEnded = (): never => {
    notifyUnauthorized();
    throw new ApiError(401, "Сессия истекла, войдите снова", true);
  };

  // Токен доступа живёт только в памяти: после перезагрузки страницы его нет, и первым делом берём новый по cookie.
  if (!getToken()) {
    const first = await refreshSession();
    if (first === "offline") throw new ApiError(0, "Нет связи с сервером");
    if (first === "denied") sessionEnded();
  }

  let res = await attempt();
  if (res.status !== 401) return res;

  const refreshed = await refreshSession();
  if (refreshed === "offline") throw new ApiError(0, "Нет связи с сервером");
  if (refreshed === "denied") sessionEnded();

  res = await attempt();
  if (res.status === 401) {
    throw new ApiError(401, "Сервис не принял вход (ошибка настройки сервера). Сессия сохранена, попробуйте позже");
  }
  return res;
}

async function request<T>(method: string, path: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json" };
  // FormData уходит как есть: Content-Type с boundary браузер выставит сам
  const isForm = body instanceof FormData;
  if (body !== undefined && !isForm) headers["Content-Type"] = "application/json";

  const res = await authFetch(path, {
    method,
    headers,
    body: body === undefined ? undefined : isForm ? (body as FormData) : JSON.stringify(body),
    signal,
  });

  if (!res.ok) throw new ApiError(res.status, (await serverMessage(res)) ?? `Ошибка ${res.status}`);

  // PUT и DELETE отвечают 204 без тела
  const text = await res.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

export const getJson = <T>(path: string, signal?: AbortSignal) => request<T>("GET", path, undefined, signal);

export const postJson = <T>(path: string, body: unknown, signal?: AbortSignal) =>
  request<T>("POST", path, body, signal);

export const postForm = <T>(path: string, form: FormData, signal?: AbortSignal) =>
  request<T>("POST", path, form, signal);

/**
 * Скачивает файл и отдаёт его браузеру как загрузку. Обычная ссылка <a href> не подходит:
 * токен доступа живёт в памяти страницы, а не в cookie, и в такой запрос не попал бы заголовок Authorization.
 */
export async function downloadFile(path: string, fileName: string): Promise<void> {
  const res = await authFetch(path, {});
  if (!res.ok) throw new ApiError(res.status, (await serverMessage(res)) ?? `Ошибка ${res.status}`);

  const url = URL.createObjectURL(await res.blob());
  const link = document.createElement("a");
  link.href = url;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000); // браузеру нужно время, чтобы начать загрузку
}

/** Отправляет файл как есть (тело запроса — сам файл); ответ JSON. */
export async function postBlob<T>(path: string, blob: Blob): Promise<T> {
  const res = await authFetch(path, {
    method: "POST",
    headers: { "Content-Type": "application/octet-stream", Accept: "application/json" },
    body: blob,
  });
  if (!res.ok) throw new ApiError(res.status, (await serverMessage(res)) ?? `Ошибка ${res.status}`);
  return (await res.json()) as T;
}

/** Скачивает файл в память (для картинок: в <img src> заголовок Authorization не передать). */
export async function fetchBlob(path: string, signal?: AbortSignal): Promise<Blob> {
  const res = await authFetch(path, { signal });
  if (!res.ok) throw new ApiError(res.status, (await serverMessage(res)) ?? `Ошибка ${res.status}`);
  return res.blob();
}

export const putJson = <T = void>(path: string, body: unknown) => request<T>("PUT", path, body);

export const patchJson = <T = void>(path: string, body: unknown) => request<T>("PATCH", path, body);

export const deleteJson = <T = void>(path: string) => request<T>("DELETE", path);
