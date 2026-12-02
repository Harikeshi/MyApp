# Архитектура cupboard

Схемы в формате Mermaid (GitHub, Rider и VS Code показывают их картинкой).

## 1. Процессы и связи

```mermaid
flowchart LR
    B["Браузер<br/>React (client/) <br/>JWT в памяти, refresh в cookie"]
    N["Nginx<br/>sshch.online :443"]

    subgraph S["Сервер: всё слушает только 127.0.0.1"]
        W["MyApp.Web :порт MyApp<br/>шлюз (YARP) + аккаунты<br/>выдаёт JWT, хранит приватный ключ"]
        C["MyApp.AiChat.Api :5058<br/>чаты, файлы, модель"]
        T["MyApp.Tasks.Api :5300<br/>задачи, проекты, заметки, поиск"]
        NS["MyApp.News.Api :5200<br/>ленты, переводы, комментарии"]
        DA[("cupboard_accounts")]
        DC[("aichatdb")]
        DT[("cupboard_tasks")]
        DN[("cupboard_news")]
        FS[/"/var/lib/cupboard-aichat/files"/]
    end

    CL["Claude API (шлюз)"]
    RSS["RSS-ленты"]

    B -- HTTPS --> N --> W
    W -- "/api/**" --> C
    W -- "/todos /projects /notes /search /users" --> T
    W -- "/news/**" --> NS

    C -. "JWKS (ключи аккаунтов)" .-> W
    T -. "JWKS + /internal/users/*" .-> W
    NS -. "JWKS + /internal/users/names" .-> W
    W -. "/internal/users/{id}/purge" .-> C & T & NS

    W --- DA
    C --- DC
    C --- FS
    T --- DT
    NS --- DN
    C --> CL
    NS --> CL
    NS --> RSS
```

Сплошные стрелки: запросы пользователя (токен пользователя). Пунктир: служебные вызовы между сервисами.

| Процесс | Что знает | Чего не знает |
|---|---|---|
| MyApp.Web | пароли, сессии, приватный ключ аккаунтов | задачи, чаты, новости (только пересылает) |
| AiChat / Tasks / News | свою базу; **публичный** ключ аккаунтов | пароли, приватный ключ аккаунтов, чужие базы |

## 2. Путь обычного запроса

```mermaid
sequenceDiagram
    participant B as Браузер
    participant W as MyApp.Web (шлюз)
    participant T as Tasks.Api

    B->>W: GET /todos<br/>Authorization: Bearer JWT
    W->>W: проверка JWT (подпись, iss, aud=cupboard-main, срок) + лимит 300/мин
    W->>T: тот же запрос и тот же JWT (YARP)
    T->>T: проверка JWT ЗАНОВО (aud=cupboard-tasks, есть sid)
    T-->>W: 200 JSON
    W-->>B: 200 JSON
```

Шлюзу «на слово» никто не верит: каждый сервис проверяет токен сам. Поэтому ни взлом шлюза, ни прямой запрос
на 127.0.0.1:5300 без настоящего токена ничего не дают.

## 3. Как работает JWT

### Два токена

| | Токен доступа (JWT) | Refresh-токен |
|---|---|---|
| Что это | подписанный ES256 документ | 32 случайных байта |
| Живёт | 15 минут | 30 дней (продлевается), сессия не дольше 90 дней |
| Где в браузере | только в памяти страницы (`session.ts`) | HttpOnly cookie `cupboard_rt`, `Path=/auth`, `SameSite=Strict`, `Secure` |
| Где на сервере | нигде (проверяется подписью) | в базе только SHA-256 хэш (`accounts.RefreshTokens`) |
| Куда отправляется | заголовок `Authorization` каждого запроса к API | только на `/auth/refresh` и `/auth/logout` |

### Что внутри JWT

```json
{
  "iss": "cupboard-accounts",
  "aud": ["cupboard-main", "cupboard-chat", "cupboard-news", "cupboard-tasks"],
  "sub": "<id пользователя>",
  "sid": "<id сессии>",
  "jti": "<уникальный id>",
  "iat": 0, "nbf": 0, "exp": 0
}
```

Почты и имени нет: токен видят браузер, журналы и прокси. Заголовок содержит `alg: ES256` и `kid` (каким ключом подписан).

### Вход, продление, выход

```mermaid
sequenceDiagram
    participant B as Браузер
    participant W as MyApp.Web
    participant DB as accounts DB
    participant S as Сервис (чаты/задачи/новости)

    Note over B,W: Вход
    B->>W: POST /auth/login {email, password, client:"web"} + captcha
    W->>DB: пароль, блокировка, почта подтверждена
    W->>DB: сохранить hash(refresh), sid, SecurityStamp
    W-->>B: {accessToken} + Set-Cookie cupboard_rt (HttpOnly)

    Note over B,S: Работа (15 минут)
    B->>W: запрос + Bearer JWT
    W->>S: пересылка с тем же JWT
    S->>S: подпись по JWKS аккаунтов, iss, aud, exp, sid
    S-->>B: данные

    Note over B,W: JWT истёк (ответ 401) или страница открыта заново
    B->>W: POST /auth/refresh (cookie уходит сама) + X-Requested-With: cupboard-web
    W->>W: CSRF: заголовок + Origin = адрес сайта
    W->>DB: найти hash, не отозван, не истёк, SecurityStamp тот же
    W->>DB: старый refresh помечен использованным, выдан новый
    W-->>B: новый {accessToken} + новая cookie
    B->>S: повтор исходного запроса

    Note over B,W: Выход
    B->>W: POST /auth/logout (cookie)
    W->>DB: отозвать все refresh-токены сессии (sid)
    W-->>B: 204 + удалить cookie
```

### Защиты

* **Подпись ES256, асимметричная.** Приватный ключ только у MyApp (`Auth__KeysDirectory/*.pem`). Сервисы получают публичную
  часть через `/.well-known/openid-configuration` → `/.well-known/jwks.json` и подделать токен не могут.
  Ротация: новый файл `.pem` с более поздним именем, старый удалить через 15 минут.
* **aud.** Токен содержит список адресатов; каждый сервис принимает токен, только если там есть его `aud`.
* **sid отличает пользователя от службы.** Токен пользователя всегда с `sid`; служебный токен (`token_use=service`) без него.
  Пользовательские адреса требуют `sid`, служебные требуют `scope`: один не принимается вместо другого.
* **Ротация refresh.** Каждый refresh одноразовый. Повтор того же токена позже 30 секунд считается кражей: сессия закрывается целиком.
* **SecurityStamp.** Смена пароля или блокировка меняют штамп: все refresh-токены перестают работать (JWT доживает максимум 15 минут).
* **CSRF.** Cookie уходит браузером сама, поэтому `/auth/refresh` и `/auth/logout` требуют заголовок `X-Requested-With: cupboard-web`
  (чужой сайт его добавить не может) и совпадение Origin с адресом сайта (по Host/X-Forwarded-Proto либо `App__BaseUrl`).
* **XSS.** JWT в памяти, не в localStorage; refresh в HttpOnly cookie: скрипт на странице не унесёт долгую сессию.

### Клиент: что происходит при 401 (`client/src/api/http.ts`)

```mermaid
flowchart TD
    A["запрос с JWT"] --> B{"ответ 401?"}
    B -- нет --> OK["готово"]
    B -- да --> R["POST /auth/refresh<br/>(одновременные вызовы делят один запрос)"]
    R -- "denied (401/403)" --> E["сессия закончилась:<br/>страница входа, «Сессия истекла»"]
    R -- "offline (сеть, 5xx, 429)" --> N["«Нет связи с сервером», сессия цела"]
    R -- ok --> P["повтор запроса с новым JWT"]
    P -- "не 401" --> OK
    P -- "снова 401" --> X["ошибка «Сервис не принял вход»<br/>сессия НЕ закрывается"]
```

Последняя ветка добавлена после бага «Сессия истекла сразу после входа»: если свежий токен отвергает сервис, виноват сервис
(например, не смог загрузить ключи), и выбрасывать человека на страницу входа бессмысленно.

## 4. Служебные вызовы

| Кто → кому | Адрес | Токен | Право |
|---|---|---|---|
| MyApp → чаты / задачи / новости | `POST /internal/users/{id}/purge` | подписан ключом **аккаунтов**, 1 минута, `user = id` | `chats:purge`, `tasks:purge`, `news:purge` |
| задачи → MyApp | `/internal/users/names`, `/exist`, `/search` | подписан ключом **задач** | `users:lookup` |
| новости → MyApp | `/internal/users/names` | подписан ключом **новостей** | `users:names` |

`/internal/**` в MyApp отвечает 404 на всё, что пришло не с этого сервера. Удаление аккаунта: каждый сервис чистит свои данные;
если хоть один не ответил, аккаунт не удаляется (503), повтор безопасен.

## 5. Настройки, от которых зависит вход

| Где | Параметр | Значение |
|---|---|---|
| MyApp | `Auth__KeysDirectory` | каталог с приватным ключом (обязателен в Production) |
| MyApp | `AllowedHosts` | `sshch.online` (localhost/127.0.0.1 добавляются сами) |
| MyApp | `App__BaseUrl` | `https://sshch.online` |
| Nginx | `proxy_set_header` | `Host $host`, `X-Forwarded-For`, `X-Forwarded-Proto $scheme` |
| каждый сервис | `Trust__Accounts__MetadataAddress` | `http://127.0.0.1:<порт MyApp>/.well-known/openid-configuration` |
| MyApp | `Services__Chat/Tasks/News__BaseUrl` | `http://127.0.0.1:5058` / `:5300` / `:5200` |
