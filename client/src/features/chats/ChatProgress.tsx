import { useEffect, useState } from "react";
import type { GenerationStatus } from "../../types/chats";
import { formatNumber } from "./format";

const formatElapsed = (totalSeconds: number): string => {
  const s = Math.max(0, Math.floor(totalSeconds));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;
};

interface Props {
  /** Ответ GET .../messages/status; null — пока не пришёл (или сервер старой версии). */
  status: GenerationStatus | null;
  /** Когда ожидание началось (Date.now()). */
  sentAt: number | null;
}

/** Показывает, что ассистент работает: этап, прошедшее время, токены и имя файла, который сейчас пишется. */
export default function ChatProgress({ status, sentAt }: Props) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const id = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, []);

  const elapsed = Math.max(sentAt ? (now - sentAt) / 1000 : 0, 0);

  let title = "Ассистент читает переписку и файлы…";
  if (status?.phase === "text") title = "Ассистент пишет ответ…";
  if (status?.phase === "file") title = status.currentFile ? `Ассистент пишет файл ${status.currentFile}…` : "Ассистент пишет файл…";

  const details = [formatElapsed(elapsed)];
  if (status && status.outputTokens > 0) details.push(`≈ ${formatNumber(status.outputTokens)} токенов`);
  if (status && status.filesDone > 0) details.push(`готово файлов: ${status.filesDone}`);

  return (
    <div className="ch-msg ch-msg-assistant ch-progress" role="status" aria-live="polite">
      <span className="ch-progress-dots" aria-hidden="true">
        <i />
        <i />
        <i />
      </span>
      <div>
        <div className="ch-progress-title">{title}</div>
        <div className="ch-progress-meta">{details.join(" · ")}</div>
        {elapsed > 90 && (
          <div className="ch-progress-hint">Длинный ответ может идти несколько минут. Страницу можно закрыть: ответ сохранится в чате.</div>
        )}
      </div>
    </div>
  );
}
