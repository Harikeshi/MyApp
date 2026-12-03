import { useCallback, useEffect, useRef, useState } from "react";
import { SITEKEY } from "../../config";
import { loadTurnstile } from "./turnstile";

/** off: captcha отключена; loading: грузится; pending: ждёт прохождения; solved: пройдена; error: не загрузилась или сбой. */
export type CaptchaStatus = "off" | "loading" | "pending" | "solved" | "error";

/**
 * Виджет Turnstile для формы. Положите containerRef на <div>.
 * token() даёт undefined, пока captcha отключена или не загрузилась, и "" пока не пройдена;
 * reset() нужен после каждого запроса (токен одноразовый). status показывает, что происходит с виджетом,
 * retry() пробует загрузить его заново.
 */
export function useCaptcha() {
  const containerRef = useRef<HTMLDivElement>(null);
  const widgetRef = useRef<string | null>(null);
  const [status, setStatus] = useState<CaptchaStatus>(SITEKEY ? "loading" : "off");
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (!SITEKEY) return;

    let cancelled = false;
    let id: string | null = null;
    setStatus("loading");

    loadTurnstile()
      .then((turnstile) => {
        if (cancelled || !containerRef.current) return;
        id = turnstile.render(containerRef.current, {
          sitekey: SITEKEY,
          size: "flexible",
          callback: () => setStatus("solved"),
          "expired-callback": () => setStatus("pending"),
          "timeout-callback": () => setStatus("pending"),
          "error-callback": () => setStatus("error"),
        });
        widgetRef.current = id;
        setStatus("pending");
      })
      .catch(() => {
        if (!cancelled) setStatus("error"); // скрипт не загрузился: блокировщик, VPN, нет связи с Cloudflare
      });

    return () => {
      cancelled = true;
      if (id !== null) window.turnstile?.remove(id);
      widgetRef.current = null;
    };
  }, [attempt]);

  const token = useCallback((): string | undefined => {
    const id = widgetRef.current;
    return id === null ? undefined : window.turnstile?.getResponse(id) || "";
  }, []);

  const reset = useCallback(() => {
    const id = widgetRef.current;
    if (id !== null) {
      window.turnstile?.reset(id);
      setStatus("pending");
    }
  }, []);

  const retry = useCallback(() => setAttempt((n) => n + 1), []);

  return { containerRef, token, reset, retry, status };
}
