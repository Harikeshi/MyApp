import { useCallback, useEffect, useRef, useState } from "react";
import { chatsApi } from "../../api/chats";
import { errorMessage } from "../../api/http";
import type { AiModel, Chat, ChatMessage, GenerationStatus } from "../../types/chats";

const MAX_TITLE = 60;

/** Название нового чата: начало первого сообщения. */
function titleFrom(text: string): string {
  const oneLine = text.replace(/\s+/g, " ").trim();
  return oneLine.length > MAX_TITLE ? `${oneLine.slice(0, MAX_TITLE - 1)}…` : oneLine;
}

/**
 * Состояние вкладки «Чаты»: модели, чаты выбранной модели, сообщения открытого чата, отправка.
 * Данные грузятся при каждом открытии вкладки (active становится true, как в useStats);
 * при выходе из аккаунта приложение размонтируется вместе с состоянием.
 */
export function useChats(active: boolean) {
  const [models, setModels] = useState<AiModel[]>([]);
  const [modelId, setModelIdState] = useState<string | null>(null);
  const [chats, setChats] = useState<Chat[]>([]);
  const [chatId, setChatIdState] = useState<string | null>(null); // null = новый чат, он ещё не создан
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [sending, setSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // ответ ещё пишется на сервере, хотя наш запрос уже не ждёт (страницу обновили, соединение оборвалось)
  const [serverBusy, setServerBusy] = useState(false);
  const [status, setStatus] = useState<GenerationStatus | null>(null);
  const [sentAt, setSentAt] = useState<number | null>(null);

  // Актуальные значения для обработчиков событий и async-функций: их замыкания видят устаревший state.
  const modelIdRef = useRef<string | null>(null);
  const chatIdRef = useRef<string | null>(null);
  const sendingRef = useRef(false);
  const serverBusyRef = useRef(false);
  const chatsCtl = useRef<AbortController | null>(null);
  const messagesCtl = useRef<AbortController | null>(null);

  const setModelId = useCallback((id: string | null) => {
    modelIdRef.current = id;
    setModelIdState(id);
  }, []);

  const setBusyFromServer = useCallback((value: boolean) => {
    serverBusyRef.current = value;
    setServerBusy(value);
  }, []);

  const setChatId = useCallback((id: string | null) => {
    chatIdRef.current = id;
    setChatIdState(id);
  }, []);

  const loadChats = useCallback(async (model: string) => {
    chatsCtl.current?.abort(); // старый ответ не должен перезаписать новый
    const ctl = new AbortController();
    chatsCtl.current = ctl;
    try {
      setChats(await chatsApi.getChatsByModel(model, ctl.signal));
    } catch (e) {
      if (!ctl.signal.aborted) setError(errorMessage(e));
    }
  }, []);

  const startNewChat = useCallback(() => {
    messagesCtl.current?.abort();
    setBusyFromServer(false);
    setChatId(null);
    setMessages([]);
    setError(null);
  }, [setChatId, setBusyFromServer]);

  const openChat = useCallback(
    async (id: string) => {
      messagesCtl.current?.abort();
      const ctl = new AbortController();
      messagesCtl.current = ctl;
      setBusyFromServer(false);
      setChatId(id);
      setMessages([]);
      setError(null);
      try {
        setMessages(await chatsApi.getMessages(id, ctl.signal));
      } catch (e) {
        if (!ctl.signal.aborted) setError(errorMessage(e));
        return;
      }
      // после обновления страницы ответ мог ещё писаться на сервере: показываем ход, а не пустое место
      try {
        const current = await chatsApi.getStatus(id, ctl.signal);
        if (!ctl.signal.aborted && current.busy) setBusyFromServer(true);
      } catch {
        /* статус необязателен */
      }
    },
    [setChatId, setBusyFromServer],
  );

  /** Открывает чат другой (или той же) модели: переход из поиска. */
  const openChatIn = useCallback(
    async (model: string, chat: string) => {
      if (sendingRef.current) return;
      if (modelIdRef.current !== model) {
        setModelId(model);
        setChats([]);
        void loadChats(model);
      }
      await openChat(chat);
    },
    [setModelId, loadChats, openChat],
  );

  const selectModel = useCallback(
    (id: string) => {
      setModelId(id);
      setChats([]);
      startNewChat();
      void loadChats(id);
    },
    [setModelId, startNewChat, loadChats],
  );

  const refresh = useCallback(async () => {
    try {
      const list = await chatsApi.getModels();
      setModels(list);
      setError(null);

      const current = modelIdRef.current;
      const next = list.find((m) => m.id === current)?.id ?? list[0]?.id ?? null;
      if (next !== current) {
        setModelId(next);
        setChats([]);
        startNewChat();
      }
      if (next) await loadChats(next);
    } catch (e) {
      setError(errorMessage(e));
    }
  }, [setModelId, startNewChat, loadChats]);

  /** Удаляет чат. Если он открыт, переключает на «новый чат». Возвращает false, если удалить не удалось. */
  const removeChat = useCallback(
    async (id: string): Promise<boolean> => {
      if (sendingRef.current) return false;
      try {
        await chatsApi.deleteChat(id);
      } catch (e) {
        setError(errorMessage(e));
        const model = modelIdRef.current;
        if (model) void loadChats(model); // например, чат уже удалён в другой вкладке: список надо обновить
        return false;
      }
      setChats((prev) => prev.filter((chat) => chat.id !== id));
      if (chatIdRef.current === id) startNewChat();
      return true;
    },
    [loadChats, startNewChat],
  );

  /** Меняет текст сообщения открытого чата. Возвращает false, если не удалось (причина — в error). */
  const editMessage = useCallback(async (messageId: string, content: string): Promise<boolean> => {
    const chat = chatIdRef.current;
    if (!chat || sendingRef.current) return false;
    try {
      const updated = await chatsApi.editMessage(chat, messageId, content);
      setMessages((prev) => prev.map((m) => (m.id === messageId ? updated : m)));
      setError(null);
      return true;
    } catch (e) {
      setError(errorMessage(e));
      return false;
    }
  }, []);

  /** Удаляет сообщение открытого чата (остальные остаются). */
  const removeMessage = useCallback(
    async (messageId: string): Promise<boolean> => {
      const chat = chatIdRef.current;
      if (!chat || sendingRef.current) return false;
      try {
        await chatsApi.deleteMessage(chat, messageId);
      } catch (e) {
        setError(errorMessage(e));
        try {
          setMessages(await chatsApi.getMessages(chat)); // например, сообщение уже удалено в другой вкладке
        } catch {
          /* ошибка уже показана */
        }
        return false;
      }
      setMessages((prev) => prev.filter((m) => m.id !== messageId));
      setError(null);
      const model = modelIdRef.current;
      if (model) void loadChats(model); // обновить число сообщений в списке
      return true;
    },
    [loadChats],
  );

  /**
   * Запрос оборвался (прокси, сеть), но сервер мог не прерывать ответ и допишет его сам: тогда не показываем ошибку,
   * а продолжаем следить за ходом и подтягиваем ответ, когда он будет готов.
   */
  const resumeIfStillWriting = useCallback(
    async (id: string) => {
      try {
        const current = await chatsApi.getStatus(id);
        if (current.busy && chatIdRef.current === id) {
          setError(null);
          setBusyFromServer(true);
        }
      } catch {
        /* ошибка уже показана */
      }
    },
    [setBusyFromServer],
  );

  /** Отправляет сообщение (с файлами или без); в «новом» чате сначала создаёт чат. Возвращает false, если отправить не удалось. */
  const send = useCallback(
    async (text: string, files: File[] = []): Promise<boolean> => {
      const model = modelIdRef.current;
      if (!model || sendingRef.current) return false;

      sendingRef.current = true;
      setSending(true);
      setSentAt(Date.now());
      setError(null);

      let id = chatIdRef.current;
      const pendingId = `pending-${Date.now()}`;
      try {
        if (!id) {
          const chat = await chatsApi.createChat(model, titleFrom(text || files[0]?.name || "Файлы"));
          id = chat.id;
          setChatId(id);
        }

        // сообщение видно сразу, не дожидаясь ответа модели
        setMessages((prev) => [
          ...prev,
          {
            id: pendingId,
            role: "user",
            content: text,
            createdAt: new Date().toISOString(),
            attachments: files.map((f, i) => ({
              id: `${pendingId}-${i}`,
              fileName: f.name,
              contentType: f.type,
              fileSize: f.size,
            })),
          },
        ]);

        const result = await chatsApi.sendMessage(id, text, files);
        setMessages((prev) => [...prev.filter((m) => m.id !== pendingId), result.userMessage, result.assistantMessage]);
        return true;
      } catch (e) {
        setError(errorMessage(e));
        if (id) {
          // сервер мог сохранить сообщение до сбоя: показываем реальную историю вместо временной копии
          try {
            setMessages(await chatsApi.getMessages(id));
          } catch {
            /* ошибка уже показана */
          }
          await resumeIfStillWriting(id);
        }
        return false;
      } finally {
        sendingRef.current = false;
        setSending(false);
        void loadChats(model); // обновить порядок, время и число сообщений в списке
      }
    },
    [setChatId, loadChats, resumeIfStillWriting],
  );

  /** Просит модель продолжить оборванный ответ; продолжение дописывается в то же сообщение. */
  const continueMessage = useCallback(
    async (messageId: string): Promise<boolean> => {
      const chat = chatIdRef.current;
      const model = modelIdRef.current;
      if (!chat || sendingRef.current) return false;

      sendingRef.current = true;
      setSending(true);
      setSentAt(Date.now());
      setError(null);
      try {
        const updated = await chatsApi.continueMessage(chat, messageId);
        setMessages((prev) => prev.map((m) => (m.id === messageId ? updated : m)));
        return true;
      } catch (e) {
        setError(errorMessage(e));
        await resumeIfStillWriting(chat);
        return false;
      } finally {
        sendingRef.current = false;
        setSending(false);
        if (model) void loadChats(model);
      }
    },
    [loadChats, resumeIfStillWriting],
  );

  // Пока ждём ответ (или он пишется на сервере без нас), раз в полторы секунды спрашиваем, как идут дела.
  const watching = sending || serverBusy;
  useEffect(() => {
    if (!chatId || !watching) {
      setStatus(null);
      setSentAt(null);
      return;
    }

    let stopped = false;
    let timer: number | undefined;
    const tick = async () => {
      try {
        const current = await chatsApi.getStatus(chatId);
        if (stopped) return;
        setStatus(current);
        setSentAt((prev) => prev ?? Date.now() - current.elapsedSeconds * 1000);

        if (!current.busy && serverBusyRef.current) {
          // ответ дописан без нас: подтягиваем его
          setBusyFromServer(false);
          const list = await chatsApi.getMessages(chatId);
          if (!stopped && chatIdRef.current === chatId) setMessages(list);
          const model = modelIdRef.current;
          if (model) void loadChats(model);
          return;
        }
      } catch {
        /* сеть моргнула: следующий опрос попробует снова */
      }
      if (!stopped) timer = window.setTimeout(() => void tick(), 1500);
    };

    timer = window.setTimeout(() => void tick(), 700);
    return () => {
      stopped = true;
      window.clearTimeout(timer);
    };
  }, [chatId, watching, loadChats, setBusyFromServer]);

  useEffect(() => {
    if (active) void refresh();
  }, [active, refresh]);

  useEffect(
    () => () => {
      chatsCtl.current?.abort();
      messagesCtl.current?.abort();
    },
    [],
  );

  return { models, modelId, chats, chatId, messages, sending: sending || serverBusy, status, sentAt, error, selectModel, startNewChat, openChat, openChatIn, removeChat, editMessage, removeMessage, continueMessage, send };
}
