// Cloudflare Turnstile: скрипт подгружается один раз, когда впервые понадобилась форма входа.
export interface TurnstileOptions {
  sitekey: string;
  /** flexible: виджет занимает ширину контейнера (обычные 300px не влезают в карточку на узком телефоне). */
  size?: "normal" | "flexible" | "compact";
  callback?: (token: string) => void;
  "error-callback"?: (code: string) => void;
  "expired-callback"?: () => void;
  "timeout-callback"?: () => void;
}

interface TurnstileApi {
  render(container: HTMLElement, options: TurnstileOptions): string;
  getResponse(widgetId: string): string | undefined;
  reset(widgetId: string): void;
  remove(widgetId: string): void;
}

declare global {
  interface Window {
    turnstile?: TurnstileApi;
  }
}

const CALLBACK = "onTurnstileLoaded";
const SRC = `https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit&onload=${CALLBACK}`;

let loading: Promise<TurnstileApi> | null = null;

export function loadTurnstile(): Promise<TurnstileApi> {
  if (window.turnstile) return Promise.resolve(window.turnstile);
  if (loading) return loading;

  loading = new Promise<TurnstileApi>((resolve, reject) => {
    (window as unknown as Record<string, unknown>)[CALLBACK] = () => {
      if (window.turnstile) resolve(window.turnstile);
      else reject(new Error("turnstile unavailable"));
    };

    const script = document.createElement("script");
    script.src = SRC;
    script.async = true;
    script.onerror = () => {
      loading = null; // при следующем открытии формы попробуем ещё раз
      script.remove();
      reject(new Error("turnstile failed to load"));
    };
    document.head.appendChild(script);
  });
  return loading;
}
