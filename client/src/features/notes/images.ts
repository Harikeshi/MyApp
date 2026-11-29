const MAX_SIDE = 1280;
const QUALITY = 0.85;
const MAX_SOURCE_BYTES = 15 * 1024 * 1024;
const KEEP_AS_IS_BYTES = 1024 * 1024;

/**
 * Готовит картинку к загрузке. Небольшие png, gif (анимация остаётся) и webp уходят как есть.
 * Остальное уменьшается до 1280 пикселей по большей стороне и сохраняется как JPEG (прозрачность заливается белым).
 */
export async function imageToBlob(file: File): Promise<Blob> {
  if (!file.type.startsWith("image/")) throw new Error(`«${file.name}» не картинка`);
  if (file.size > MAX_SOURCE_BYTES) throw new Error(`Картинка «${file.name}» больше ${MAX_SOURCE_BYTES / 1024 / 1024} МБ`);
  if (file.size <= KEEP_AS_IS_BYTES && /^image\/(png|gif|webp)$/.test(file.type)) return file;

  let bitmap: ImageBitmap;
  try {
    bitmap = await createImageBitmap(file);
  } catch {
    throw new Error(`Не удалось открыть картинку «${file.name}»`);
  }

  const scale = Math.min(1, MAX_SIDE / Math.max(bitmap.width, bitmap.height));
  const canvas = document.createElement("canvas");
  canvas.width = Math.max(1, Math.round(bitmap.width * scale));
  canvas.height = Math.max(1, Math.round(bitmap.height * scale));

  const ctx = canvas.getContext("2d");
  if (!ctx) throw new Error("Браузер не умеет обрабатывать картинки");
  ctx.fillStyle = "#fff";
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
  bitmap.close();

  const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, "image/jpeg", QUALITY));
  if (!blob) throw new Error(`Не удалось обработать картинку «${file.name}»`);
  return blob;
}
