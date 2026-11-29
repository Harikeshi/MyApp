import { fetchBlob } from "../../api/http";

// Картинки записей отдаются только с токеном, поэтому <img src> не подходит: грузим через fetch и показываем object URL.
const cache = new Map<string, Promise<string>>();

export const isNoteImage = (src: string | undefined): src is string => !!src && /^\/notes\/images\/\d+$/.test(src);

export function loadNoteImage(path: string): Promise<string> {
  let url = cache.get(path);
  if (!url) {
    url = fetchBlob(path).then((blob) => URL.createObjectURL(blob));
    url.catch(() => cache.delete(path)); // не вышло: в следующий раз попробуем снова
    cache.set(path, url);
  }
  return url;
}

/** Освобождает картинки (при выходе из аккаунта). */
export function resetNoteImages(): void {
  for (const url of cache.values()) void url.then((u) => URL.revokeObjectURL(u)).catch(() => {});
  cache.clear();
}
