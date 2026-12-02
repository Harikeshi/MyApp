import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import * as accountApi from "../../api/account";
import type { Profile, ResetParams } from "../../api/account";
import { ApiError } from "../../api/http";
import { clearSearchCache } from "../../api/search";
import { clearToken, onUnauthorized, refreshSession, setToken } from "../../api/session";
import { initialResetParams } from "./resetLink";

export interface Notice {
  text: string;
  ok: boolean;
}

type Status = "loading" | "anon" | "authed";

interface AuthState {
  status: Status;
  user: Profile | null;
  /** Сообщение для страницы входа (например, «Сессия истекла»). */
  notice: Notice | null;
  /** Не null, если страница открыта по ссылке сброса пароля из письма. */
  resetParams: ResetParams | null;
  login: (email: string, password: string, captchaToken?: string) => Promise<void>;
  logout: () => Promise<void>;
  finishReset: (newPassword: string) => Promise<void>;
  /** Меняет имя на сервере и обновляет профиль в шапке. */
  updateName: (name: string) => Promise<void>;
  /** Удаляет аккаунт и возвращает на страницу входа. При ошибке (например, неверный пароль) бросает ApiError. */
  deleteAccount: (password: string) => Promise<void>;
}

const Ctx = createContext<AuthState>(null!);
export const useAuth = () => useContext(Ctx);

const NO_PROFILE: Profile = { name: "", email: "", id: "" };

export function AuthProvider({ children }: { children: ReactNode }) {
  const [resetParams, setResetParams] = useState<ResetParams | null>(initialResetParams);
  // по ссылке сброса пароля автоматический вход не нужен; иначе сначала выясняем, жива ли сессия (cookie)
  const [status, setStatus] = useState<Status>(() => (initialResetParams ? "anon" : "loading"));
  const [user, setUser] = useState<Profile | null>(null);
  const [notice, setNotice] = useState<Notice | null>(null);

  const endSession = useCallback((message: Notice | null = null) => {
    clearToken();
    clearSearchCache();
    setUser(null);
    setNotice(message);
    setStatus("anon");
  }, []);

  // 401 на любом запросе с токеном: сессия закончилась
  useEffect(() => {
    onUnauthorized(() => endSession({ text: "Сессия истекла, войдите снова", ok: false }));
  }, [endSession]);

  // При загрузке страницы токена доступа в памяти нет (он там не хранится). Если у браузера есть cookie сессии,
  // сервер выдаст новый токен: человек остаётся «вошедшим» без ввода пароля.
  useEffect(() => {
    if (initialResetParams) return;

    let cancelled = false;
    (async () => {
      const refreshed = await refreshSession();
      if (cancelled) return;
      if (refreshed !== "ok") {
        // denied: сессии нет, нужен вход; offline: связи нет, показываем страницу входа
        if (refreshed === "offline") setNotice({ text: "Нет связи с сервером", ok: false });
        setStatus("anon");
        return;
      }

      try {
        const profile = await accountApi.fetchProfile();
        if (cancelled) return;
        setUser(profile);
        setStatus("authed");
      } catch (e: unknown) {
        if (cancelled) return;
        if (e instanceof ApiError && e.sessionEnded) return; // сессию уже закрыл onUnauthorized
        setUser(NO_PROFILE); // профиль не загрузился, но сессия жива: приложение всё равно открываем
        setStatus("authed");
      }
    })();
    return () => {
      cancelled = true;
    };
  }, []);

  const login = useCallback<AuthState["login"]>(async (email, password, captchaToken) => {
    setToken(await accountApi.login(email, password, captchaToken));

    let profile = NO_PROFILE;
    try {
      profile = await accountApi.fetchProfile();
    } catch (e) {
      if (e instanceof ApiError && e.sessionEnded) return; // сессию уже закрыл onUnauthorized
    }
    setUser(profile);
    setNotice(null);
    setStatus("authed");
  }, []);

  const logout = useCallback(async () => {
    await accountApi.logoutRequest();
    endSession();
  }, [endSession]);

  const finishReset = useCallback<AuthState["finishReset"]>(
    async (newPassword) => {
      if (!resetParams) return;
      await accountApi.resetPassword(resetParams, newPassword);
      setResetParams(null);
      endSession({ text: "Пароль изменён. Войдите с новым паролем.", ok: true });
    },
    [resetParams, endSession],
  );

  const updateName = useCallback<AuthState["updateName"]>(async (name) => {
    setUser(await accountApi.updateName(name));
  }, []);

  const deleteAccount = useCallback<AuthState["deleteAccount"]>(
    async (password) => {
      await accountApi.deleteAccount(password);
      endSession({ text: "Аккаунт удалён.", ok: true });
    },
    [endSession],
  );

  const value = useMemo(
    () => ({ status, user, notice, resetParams, login, logout, finishReset, updateName, deleteAccount }),
    [status, user, notice, resetParams, login, logout, finishReset, updateName, deleteAccount],
  );

  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}
