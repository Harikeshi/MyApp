import { useCallback, useEffect, useRef, useState, type PointerEvent } from "react";
import { ApiError, errorMessage } from "../../api/http";
import { loadNoteImage } from "./noteImages";

const COLORS = ["#1c2330", "#c62828", "#e65100", "#f9a825", "#1b7f3b", "#2457d6", "#7b1fa2", "#ffffff"];
const SIZES = [2, 4, 8, 16];
const MAX_UNDO = 15;          // каждый шаг хранит копию слоя рисунка, много их не держим (память телефона)
const MAX_SIDE = 1600;
const MAX_PNG_BYTES = 4_500_000; // сервер принимает до 5 МБ

interface Props {
  /** Картинка заметки, на которой рисуем (/notes/images/12). Не задана: чистый белый лист. */
  background?: string;
  /** Получает готовую картинку; бросает ошибку, если загрузка не удалась (она покажется в окне). */
  onDone: (image: Blob) => Promise<void>;
  onClose: () => void;
}

/**
 * Окно рисования. Два слоя: нижний (белый лист или исходная картинка) и верхний (то, что нарисовано). Ластик стирает
 * только верхний слой, поэтому под ним снова появляется исходная картинка. Работает пальцем, пером и мышью.
 * Результат всегда НОВАЯ картинка: исходная остаётся в базе, пока на неё есть ссылка в тексте.
 */
export default function DrawingDialog({ background, onDone, onClose }: Props) {
  const baseRef = useRef<HTMLCanvasElement>(null);
  const layerRef = useRef<HTMLCanvasElement>(null);
  const history = useRef<ImageData[]>([]);
  const stroke = useRef<{ x: number; y: number } | null>(null);

  const [tool, setTool] = useState<"pen" | "eraser">("pen");
  const [color, setColor] = useState(COLORS[0]);
  const [size, setSize] = useState(SIZES[1]);
  const [ready, setReady] = useState(false);
  const [canUndo, setCanUndo] = useState(false);
  const [changed, setChanged] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // подготовка листа: размер и нижний слой
  useEffect(() => {
    let alive = true;
    (async () => {
      const base = baseRef.current;
      const layer = layerRef.current;
      if (!base || !layer) return;

      let w: number;
      let h: number;
      let image: HTMLImageElement | null = null;

      if (background) {
        try {
          image = await loadImage(await loadNoteImage(background));
        } catch {
          if (alive) setError("Не удалось открыть картинку для рисования");
          return;
        }
        const scale = Math.min(1, MAX_SIDE / Math.max(image.naturalWidth, image.naturalHeight));
        w = Math.round(image.naturalWidth * scale);
        h = Math.round(image.naturalHeight * scale);
      } else {
        const portrait = window.innerHeight > window.innerWidth;
        w = portrait ? 900 : 1200;
        h = portrait ? 1200 : 800;
      }
      if (!alive) return;

      for (const canvas of [base, layer]) {
        canvas.width = w;
        canvas.height = h;
      }
      const ctx = base.getContext("2d")!;
      ctx.fillStyle = "#fff";
      ctx.fillRect(0, 0, w, h);
      if (image) ctx.drawImage(image, 0, 0, w, h);
      setReady(true);
    })();
    return () => {
      alive = false;
    };
  }, [background]);

  const point = (e: PointerEvent<HTMLCanvasElement>) => {
    const layer = layerRef.current!;
    const rect = layer.getBoundingClientRect();
    return { x: ((e.clientX - rect.left) * layer.width) / rect.width, y: ((e.clientY - rect.top) * layer.height) / rect.height };
  };

  const pushHistory = () => {
    const layer = layerRef.current!;
    history.current.push(layer.getContext("2d")!.getImageData(0, 0, layer.width, layer.height));
    if (history.current.length > MAX_UNDO) history.current.shift();
    setCanUndo(true);
  };

  const drawSegment = (from: { x: number; y: number }, to: { x: number; y: number }) => {
    const layer = layerRef.current!;
    const ctx = layer.getContext("2d")!;
    const scale = layer.width / layer.getBoundingClientRect().width; // толщина задана в пикселях экрана
    ctx.globalCompositeOperation = tool === "eraser" ? "destination-out" : "source-over";
    ctx.strokeStyle = color;
    ctx.lineWidth = (tool === "eraser" ? size * 3 : size) * scale;
    ctx.lineCap = "round";
    ctx.lineJoin = "round";
    ctx.beginPath();
    ctx.moveTo(from.x, from.y);
    ctx.lineTo(to.x, to.y);
    ctx.stroke();
  };

  const onDown = (e: PointerEvent<HTMLCanvasElement>) => {
    if (!ready || (e.pointerType === "mouse" && e.button !== 0)) return;
    e.currentTarget.setPointerCapture(e.pointerId);
    pushHistory();
    const p = point(e);
    stroke.current = p;
    drawSegment(p, { x: p.x + 0.01, y: p.y }); // точка от одного касания
    setChanged(true);
  };

  const onMove = (e: PointerEvent<HTMLCanvasElement>) => {
    if (!stroke.current) return;
    const p = point(e);
    drawSegment(stroke.current, p);
    stroke.current = p;
  };

  const onUp = () => {
    stroke.current = null;
  };

  const undo = useCallback(() => {
    const layer = layerRef.current;
    const previous = history.current.pop();
    if (!layer || !previous) return;
    layer.getContext("2d")!.putImageData(previous, 0, 0);
    setCanUndo(history.current.length > 0);
  }, []);

  const clear = () => {
    const layer = layerRef.current;
    if (!layer) return;
    pushHistory();
    layer.getContext("2d")!.clearRect(0, 0, layer.width, layer.height);
    setChanged(true);
  };

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "z") {
        e.preventDefault();
        undo();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose, undo]);

  const finish = async () => {
    const base = baseRef.current;
    const layer = layerRef.current;
    if (!base || !layer || busy) return;

    setBusy(true);
    setError(null);
    try {
      const merged = document.createElement("canvas");
      merged.width = base.width;
      merged.height = base.height;
      const ctx = merged.getContext("2d")!;
      ctx.drawImage(base, 0, 0);
      ctx.drawImage(layer, 0, 0);

      // PNG чёткий для рисунка; тяжёлую фотографию с пометками сжимаем в JPEG
      let blob = await toBlob(merged, "image/png");
      if (blob.size > MAX_PNG_BYTES) blob = await toBlob(merged, "image/jpeg", 0.9);
      await onDone(blob);
    } catch (e) {
      setError(e instanceof Error && !(e instanceof ApiError) ? e.message : errorMessage(e));
      setBusy(false);
    }
  };

  const cancel = () => {
    if (changed && !window.confirm("Выйти без сохранения рисунка?")) return;
    onClose();
  };

  return (
    <div className="dr" role="dialog" aria-modal="true" aria-label="Рисование">
      <div className="dr-bar">
        <div className="dr-group" role="group" aria-label="Инструмент">
          <button type="button" className={tool === "pen" ? "on" : ""} onClick={() => setTool("pen")}>
            ✏ Кисть
          </button>
          <button type="button" className={tool === "eraser" ? "on" : ""} onClick={() => setTool("eraser")}>
            ⌫ Ластик
          </button>
        </div>

        <div className="dr-group" role="group" aria-label="Цвет">
          {COLORS.map((c) => (
            <button
              key={c}
              type="button"
              className={color === c && tool === "pen" ? "dr-color on" : "dr-color"}
              style={{ background: c }}
              aria-label={`Цвет ${c}`}
              onClick={() => {
                setColor(c);
                setTool("pen");
              }}
            />
          ))}
        </div>

        <div className="dr-group" role="group" aria-label="Толщина">
          {SIZES.map((s) => (
            <button key={s} type="button" className={size === s ? "dr-size on" : "dr-size"} aria-label={`Толщина ${s}`} onClick={() => setSize(s)}>
              <span style={{ width: s + 2, height: s + 2 }} />
            </button>
          ))}
        </div>

        <div className="dr-group">
          <button type="button" disabled={!canUndo} onClick={undo}>
            ↶ Отменить
          </button>
          <button type="button" disabled={!ready} onClick={clear}>
            Очистить
          </button>
        </div>

        <div className="dr-group dr-end">
          <button type="button" onClick={cancel} disabled={busy}>
            Отмена
          </button>
          <button type="button" className="dr-primary" onClick={() => void finish()} disabled={!ready || busy}>
            {busy ? "Сохраняю…" : "Готово"}
          </button>
        </div>
      </div>

      {error && (
        <p className="dr-error" role="alert">
          {error}
        </p>
      )}

      <div className="dr-stage">
        {!ready && !error && <p className="dr-wait">Подготовка листа…</p>}
        <div className="dr-sheet" hidden={!ready}>
          <canvas ref={baseRef} className="dr-base" />
          <canvas
            ref={layerRef}
            className="dr-layer"
            onPointerDown={onDown}
            onPointerMove={onMove}
            onPointerUp={onUp}
            onPointerCancel={onUp}
          />
        </div>
      </div>
    </div>
  );
}

const loadImage = (url: string) =>
  new Promise<HTMLImageElement>((resolve, reject) => {
    const image = new Image();
    image.onload = () => resolve(image);
    image.onerror = () => reject(new Error("image"));
    image.src = url;
  });

const toBlob = (canvas: HTMLCanvasElement, type: string, quality?: number) =>
  new Promise<Blob>((resolve, reject) =>
    canvas.toBlob((blob) => (blob ? resolve(blob) : reject(new Error("Не удалось сохранить рисунок"))), type, quality),
  );
