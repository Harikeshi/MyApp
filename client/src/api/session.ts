// Сессия браузера.
//
// Токен доступа (JWT, живёт 15 минут) хранится ТОЛЬКО в памяти страницы: ни в localStorage, ни в sessionStorage.
// Поэтому скрипт, внедрённый на страницу (XSS), не может унести его «на потом». Долгую сессию держит refresh-токен:
// он лежит в HttpOnly cookie, которую сервер ставит сам, а страница не видит вообще. Когда токен доступа истекает
// (или страница открыта заново), клиент просит сервер обновить его: POST /auth/refresh, cookie уходит автоматически.
//
// Для запросов с cookie сервер требует заголовок X-Requested-With: чужой сайт не может добавить его к запросу,
// так что подставить нашу cookie со стороны не выйдет (защита от CSRF).

let accessToken: string | null = null;

export const getToken = () => accessToken;

export const setToken = (token: string) => {
  accessToken = token;
};

export const clearToken = () => {
  accessToken = null;
};

// Раньше токены лежали в localStorage. Остатки удаляем, чтобы старые долгоживущие токены не оставались в браузере.
// Обращение к localStorage оборачиваем в try: в Safari при включённом «Блокировать все cookie» (и в части встроенных
// браузеров) оно бросает SecurityError. Без try это исключение на запуске модуля роняло бы приложение целиком.
try {
  localStorage.removeItem("token");
  localStorage.removeItem("refreshToken");
} catch {
  /* хранилище недоступно: значит, и старых токенов в нём нет */
}

/** Заголовок, без которого сервер не принимает запросы, идущие с cookie (см. выше). */
export const CSRF_HEADER = { "X-Requested-With": "cupboard-web" } as const;

// Что делать, когда сервер ответил 401 на запрос с токеном (задаёт AuthProvider).
let unauthorizedHandler: () => void = () => {};
export const onUnauthorized = (handler: () => void) => {
  unauthorizedHandler = handler;
};
export const notifyUnauthorized = () => unauthorizedHandler();

/** ok: токен доступа обновлён; denied: сессии нет или она закрыта (нужен вход); offline: нет связи, сессия цела. */
export type RefreshResult = "ok" | "denied" | "offline";

let refreshing: Promise<RefreshResult> | null = null;

/** Обновляет токен доступа по cookie. Одновременные вызовы делят один запрос. */
export function refreshSession(): Promise<RefreshResult> {
  refreshing ??= doRefresh().finally(() => {
    refreshing = null;
  });
  return refreshing;
}

// Без таймаута зависший запрос (слабая мобильная сеть, «полуживое» соединение) оставляет страницу пустой навсегда.
const REFRESH_TIMEOUT_MS = 12_000;

async function doRefresh(): Promise<RefreshResult> {
  const abort = new AbortController();
  const timer = setTimeout(() => abort.abort(), REFRESH_TIMEOUT_MS);
  let res: Response;
  try {
    res = await fetch("/auth/refresh", {
      method: "POST",
      headers: CSRF_HEADER,
      credentials: "same-origin",
      signal: abort.signal,
    });
  } catch {
    return "offline";
  } finally {
    clearTimeout(timer);
  }

  if (res.status === 401 || res.status === 403) return "denied";
  if (!res.ok) return "offline"; // 429, 5xx: сессию не трогаем, попробуем позже

  try {
    const data = (await res.json()) as { accessToken?: string };
    if (!data.accessToken) return "denied";
    setToken(data.accessToken);
    return "ok";
  } catch {
    return "offline";
  }
}
