// Сторож запуска. Обычный (не module) скрипт и без новых возможностей языка: он должен работать там,
// где основной app.js не запустился (старый Safari, обрыв загрузки, ошибка при старте).
// Если через несколько секунд страница всё ещё пустая, показывает причину и кнопку «Обновить».
(function () {
  var errors = [];

  function note(text) {
    if (text) errors.push(String(text).slice(0, 300));
  }

  window.addEventListener("error", function (e) {
    note((e && e.message ? e.message : "Ошибка загрузки") + (e && e.filename ? " (" + e.filename.split("/").pop() + ":" + e.lineno + ")" : ""));
  });
  window.addEventListener("unhandledrejection", function (e) {
    note(e && e.reason && e.reason.message ? e.reason.message : e && e.reason);
  });

  function isEmpty() {
    var root = document.getElementById("root");
    return !!root && root.childNodes.length === 0;
  }

  function show() {
    var root = document.getElementById("root");
    if (!root || !isEmpty()) return;

    var box = document.createElement("div");
    box.style.cssText = "min-height:100vh;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:12px;padding:24px;text-align:center;font:16px/1.5 system-ui,-apple-system,sans-serif;color:#1c2330";

    var title = document.createElement("div");
    title.style.fontWeight = "700";
    title.textContent = "Приложение не запустилось";
    box.appendChild(title);

    var details = document.createElement("div");
    details.style.cssText = "max-width:100%;font-size:13px;color:#667085;word-break:break-word";
    details.textContent = (errors.length ? errors.join("\n") : "Нет ответа от сервера или скрипт не загрузился.") + "\n" + navigator.userAgent;
    details.style.whiteSpace = "pre-wrap";
    box.appendChild(details);

    var btn = document.createElement("button");
    btn.type = "button";
    btn.textContent = "Обновить страницу";
    btn.style.cssText = "padding:10px 18px;border:0;border-radius:6px;background:#2457d6;color:#fff;font:inherit";
    btn.onclick = function () { location.reload(); };
    box.appendChild(btn);

    root.appendChild(box);
  }

  // при явной ошибке показываем быстро, при тишине даём больше времени медленной сети
  setTimeout(function () { if (errors.length) show(); }, 4000);
  setTimeout(show, 20000);
})();
