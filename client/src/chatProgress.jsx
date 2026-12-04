import { useEffect, useRef, useState } from "react";

/**
 * Показывает, что происходит, пока ассистент отвечает: время, число токенов, имя файла, который сейчас пишется.
 *
 * getJson(url) — ваша функция запроса с токеном, возвращает разобранный JSON (как у остальных вызовов клиента).
 * Адрес: GET /api/chats/{chatId}/messages/status  ->
 *   { busy, phase: "idle|waiting|text|file", elapsedSeconds, outputTokens, currentFile, filesDone }
 *
 * watch = true, пока вы ждёте ответ (после отправки или «Продолжить») ИЛИ при открытии чата, чтобы поймать ответ,
 * который сервер ещё пишет после обновления страницы. Когда сервер сообщает, что закончил, вызывается onFinished
 * (там перезагрузите список сообщений).
 */
export function useChatStatus(chatId, watch, getJson, onFinished) {
  const [status, setStatus] = useState(null);
  const finished = useRef(onFinished);
  finished.current = onFinished;

  useEffect(() => {
    if (!chatId || !watch) {
      setStatus(null);
      return undefined;
    }

    let stopped = false;
    let wasBusy = false;
    let timer;

    const tick = async () => {
      try {
        const next = await getJson(`/api/chats/${chatId}/messages/status`);
        if (stopped) return;
        setStatus(next);
        if (wasBusy && !next.busy) finished.current?.();
        wasBusy = next.busy;
      } catch {
        /* сеть моргнула: следующий опрос попробует снова */
      }
      if (!stopped) timer = setTimeout(tick, 1500);
    };

    tick();
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  }, [chatId, watch, getJson]);

  return status;
}

export function formatElapsed(totalSeconds) {
  const s = Math.max(0, Math.floor(totalSeconds));
  const m = Math.floor(s / 60);
  return `${m}:${String(s % 60).padStart(2, "0")}`;
}

/**
 * sentAt — время (Date.now()) отправки на клиенте: счётчик идёт даже если статус не пришёл (старый сервер, сбой сети).
 */
export function ChatProgress({ status, sentAt }) {
  const [now, setNow] = useState(Date.now());
  useEffect(() => {
    const id = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(id);
  }, []);

  const local = sentAt ? (now - sentAt) / 1000 : 0;
  const elapsed = Math.max(local, status?.elapsedSeconds ?? 0);

  let text = "Ассистент читает переписку и файлы…";
  if (status?.phase === "text") text = "Ассистент пишет ответ…";
  if (status?.phase === "file") {
    text = status.currentFile ? `Ассистент пишет файл ${status.currentFile}…` : "Ассистент пишет файл…";
  }

  const details = [formatElapsed(elapsed)];
  if (status?.outputTokens > 0) details.push(`≈ ${status.outputTokens.toLocaleString("ru-RU")} токенов`);
  if (status?.filesDone > 0) details.push(`готово файлов: ${status.filesDone}`);

  return (
    <div className="chat-progress" role="status" aria-live="polite">
      <span className="chat-progress__dots" aria-hidden="true">
        <i /><i /><i />
      </span>
      <div>
        <div className="chat-progress__title">{text}</div>
        <div className="chat-progress__meta">{details.join(" · ")}</div>
        {elapsed > 90 && (
          <div className="chat-progress__hint">
            Длинный ответ может идти несколько минут. Страницу можно закрыть: ответ сохранится в чате.
          </div>
        )}
      </div>
    </div>
  );
}

/** Подпись под оборванным ответом; кнопку «Продолжить» рисуйте рядом (POST …/messages/{id}/continue). */
export function TruncatedNotice({ incompleteFiles }) {
  return (
    <div className="chat-truncated">
      Ответ оборвался по лимиту длины.
      {incompleteFiles?.length > 0 && <> Не дописаны файлы: {incompleteFiles.join(", ")}.</>} Нажмите «Продолжить»:
      недостающее будет дописано.
    </div>
  );
}

/** Вложение оборвано, если сервер пометил тип: attachment.contentType содержит "incomplete=1". */
export const isIncomplete = (attachment) => (attachment.contentType || "").includes("incomplete=1");
