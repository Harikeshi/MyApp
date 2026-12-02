# Переход со старой версии на новую: полная инструкция

Подходит для **любой прежней версии**: исходной (до всех моих изменений) и промежуточных. Скрипт переноса данных сам определяет,
какие таблицы и колонки есть в вашей старой базе. Старая база только читается и остаётся нетронутой: это ваш откат.

Время: подготовка без остановки 1–2 часа; окно с остановкой сайта 15–30 минут (зависит от объёма данных).
Лучше делать вечером. **До начала прочитайте документ целиком.**

---

## 1. Что получится

Было: одно приложение MyApp (аккаунты, задачи, заметки, новости) с одной базой, рядом AiChat (чаты) со своей базой.

Станет:

| Процесс | Порт (только 127.0.0.1) | База | Что делает |
|---|---|---|---|
| **MyApp** (шлюз и аккаунты) | ваш прежний | `cupboard_accounts` | клиент, вход, сессии, пересылка запросов, внутренние вызовы |
| **cupboard-tasks** | 5300 | `cupboard_tasks` | задачи, проекты и разделы, заметки с картинками, поиск |
| **cupboard-news** | 5200 | `cupboard_news` | ленты, переводы, комментарии |
| **cupboard-aichat** | 5058 | прежняя база AiChat | чаты (MyApp.AiChat.Api, см. AICHAT_SERVICE.md) |

Что это даёт по безопасности:
* у каждого сервиса **своя база и своя роль PostgreSQL**: взлом одного не открывает данные других;
* **токены**: пароли и сессии знает только MyApp; сервисы проверяют токены по открытым ключам и подделать их не могут;
* у задач и новостей **свои приватные ключи** для вызовов друг к другу; вызовы узкие (одно действие) и живут минуту;
* служебные адреса `/internal/**` снаружи недоступны;
* токены в браузере в памяти, долгая сессия в HttpOnly cookie; заголовки защиты, лимиты запросов (подробности в AUTH.md, NEWS_SERVICE.md, TASKS_SERVICE.md).

Для пользователей: адреса и клиент те же; **все войдут заново один раз** (сессии не переносятся).

## 2. Что вам понадобится

* ssh-доступ к серверу с sudo; доступ к PostgreSQL под `postgres` (суперпользователь);
* на своём компьютере .NET SDK 10, Node.js, `psql` не нужен;
* старый код в безопасном месте: `git tag old-version` или копия архива (для отката);
* менеджер паролей: нужно **6 новых паролей** для баз.

---

## 3. На своём компьютере

1. Сохраните старое: `git tag old-version` (или скопируйте папки).
2. Замените код архивами `MyApp.zip` и `AiChat.zip`.
3. **Удалите старые миграции**: папку `src/MyApp.Infrastructure/Migrations` целиком (и `src/MyApp.Web/migrate.sql`, если есть).
   Они относятся к прежней единой базе и в новой версии не нужны: миграции создаются заново, отдельно для каждой базы.
4. Соберите и проверьте: `dotnet build` и `dotnet test` (четыре тестовых проекта), в `client`: `npm install` и `npm run build`.
   Если что-то не собирается, пришлите текст ошибки: код писался без доступа к компилятору.
5. Создайте миграции (по одной на базу):

       dotnet ef migrations add InitialAccounts --context AccountsDbContext --project src/MyApp.Infrastructure --startup-project src/MyApp.Web --output-dir Migrations
       dotnet ef migrations add InitialTasks    --context TasksDbContext    --project src/MyApp.Tasks.Api --startup-project src/MyApp.Tasks.Api --output-dir Migrations
       dotnet ef migrations add InitialNews     --context NewsDbContext     --project src/MyApp.News.Api  --startup-project src/MyApp.News.Api  --output-dir Migrations

6. Получите SQL-скрипты:

       dotnet ef migrations script --idempotent --context AccountsDbContext --project src/MyApp.Infrastructure --startup-project src/MyApp.Web -o migrate-accounts.sql
       dotnet ef migrations script --idempotent --context TasksDbContext    --project src/MyApp.Tasks.Api --startup-project src/MyApp.Tasks.Api -o migrate-tasks.sql
       dotnet ef migrations script --idempotent --context NewsDbContext     --project src/MyApp.News.Api  --startup-project src/MyApp.News.Api  -o migrate-news.sql

   **Проверьте глазами:** в `migrate-accounts.sql` только таблицы `AspNet*` и `RefreshTokens` в схеме `accounts`; в `migrate-tasks.sql` только
   `Todos`, `Projects`, `ProjectMembers`, `Branches`, `Notes`, `NoteImages` в схеме `tasks`; в `migrate-news.sql` только таблицы новостей
   в схеме `news`. Нигде нет внешних ключей на `AspNetUsers`, кроме внутри аккаунтов (`RefreshTokens`).
7. Закоммитьте миграции (они часть кода). Дальше команды `dotnet ef` для каждого сервиса такие же, с `migrations add <Имя>`.

---

## 4. Подготовка сервера (без остановки сайта)

Старое продолжает работать; ничего из этого не меняет рабочую систему.

### 4.1 Резервные копии и запись старых настроек

    mkdir -p ~/backup/pre-upgrade && cd ~/backup/pre-upgrade
    pg_dump -h localhost -U myapp -Fc myapp_prod > myapp_prod.dump
    pg_dump -h localhost -U <роль AiChat> -Fc <база AiChat> > aichat.dump
    sudo cp -a /etc/<каталог окружения MyApp> env-myapp.bak      # где у вас лежат переменные окружения сервисов
    sudo cp -a /etc/<каталог окружения AiChat> env-aichat.bak
    ls -la

Проверьте, что файлы не пустые. Эта папка нужна для отката.

### 4.2 Пользователи и каталоги для новых сервисов

    for svc in news tasks; do
      sudo useradd --system --home /opt/cupboard-$svc --shell /usr/sbin/nologin cupboard-$svc
      sudo install -d -o cupboard-$svc -g cupboard-$svc /opt/cupboard-$svc
      sudo install -d -m 750 -o root -g cupboard-$svc /etc/cupboard-$svc
      sudo install -d -m 750 -o cupboard-$svc -g cupboard-$svc /etc/cupboard-$svc/keys
    done

### 4.3 Ключи подписи (три отдельных ключа)

Ключ аккаунтов (если вы ещё не создавали по AUTH.md): под пользователем, от которого работает MyApp.

    sudo install -d -m 750 -o <пользователь MyApp> -g <пользователь MyApp> /etc/myapp/jwt
    sudo -u <пользователь MyApp> sh -c 'openssl ecparam -name prime256v1 -genkey -noout -out /etc/myapp/jwt/2026-12.pem && chmod 600 /etc/myapp/jwt/2026-12.pem'

Ключи новостей и задач:

    for svc in news tasks; do
      sudo -u cupboard-$svc sh -c "openssl ecparam -name prime256v1 -genkey -noout -out /etc/cupboard-$svc/keys/2026-12.pem && chmod 600 /etc/cupboard-$svc/keys/2026-12.pem"
    done

Сохраните копии ключей отдельно от бэкапов баз (в менеджер паролей, как файл). Потеря ключа означает лишь повторный вход всех; утечка означает,
что злоумышленник может выпускать токены: тогда создайте новый ключ и удалите старый.

### 4.4 Новые базы

1. Придумайте 6 паролей (см. заголовок `docs/upgrade/01-create-databases.sql`) и выполните скрипт:

       sudo -u postgres psql -v acc_owner_pw="'...'" -v acc_app_pw="'...'" -v tasks_owner_pw="'...'" -v tasks_app_pw="'...'" -v news_owner_pw="'...'" -v news_app_pw="'...'" -f 01-create-databases.sql

2. Пароли владельцев (`*_owner`) и вашей старой роли `myapp` положите в `~/.pgpass` (chmod 600), чтобы не вводить и не писать в командах:

       localhost:5432:myapp_prod:myapp:<пароль>
       localhost:5432:cupboard_accounts:cupboard_accounts_owner:<пароль>
       localhost:5432:cupboard_tasks:cupboard_tasks_owner:<пароль>
       localhost:5432:cupboard_news:cupboard_news_owner:<пароль>

3. Примените миграции (скрипты из шага 3.6; скопируйте их на сервер):

       psql -h localhost -U cupboard_accounts_owner -d cupboard_accounts -1 -f migrate-accounts.sql
       psql -h localhost -U cupboard_tasks_owner    -d cupboard_tasks    -1 -f migrate-tasks.sql
       psql -h localhost -U cupboard_news_owner     -d cupboard_news     -1 -f migrate-news.sql

   Проверка: `psql -h localhost -U cupboard_tasks_owner -d cupboard_tasks -c '\dt tasks.*'` показывает пять-шесть таблиц и историю миграций.

### 4.5 Файлы окружения новых сервисов, службы, скрипты выкладки

    sudo install -m 640 -o root -g cupboard-news  news.env.example  /etc/cupboard-news/env    # затем отредактируйте
    sudo install -m 640 -o root -g cupboard-tasks tasks.env.example /etc/cupboard-tasks/env
    sudo cp cupboard-news.service cupboard-tasks.service /etc/systemd/system/ && sudo systemctl daemon-reload
    sudo install -m 755 news-deploy.sh /usr/local/bin/news-deploy.sh
    sudo install -m 755 tasks-deploy.sh /usr/local/bin/tasks-deploy.sh

(шаблоны в `docs/deploy/`). В файлах замените `<...>`:
* пароли ролей `*_app` (не владельцев!);
* `<порт MyApp>`: порт, на котором слушает ваш MyApp за Nginx (посмотрите в конфиге Nginx, строка `proxy_pass`);
* в `/etc/cupboard-news/env` добавьте всё, что раньше относилось к новостям и переводам в окружении MyApp (`News__*`, `Translation__*`, ключ модели).

Службы пока **не запускайте** и не включайте: иначе новости начнут собираться в пустую базу до переноса.

### 4.6 Репетиция переноса данных (рекомендуется)

Сайт работает, поэтому цифры могут слегка расходиться; цель проверить, что скрипт проходит и сколько занимает.

    cd docs/upgrade
    OLD=postgresql://myapp@localhost/myapp_prod \
    ACCOUNTS=postgresql://cupboard_accounts_owner@localhost/cupboard_accounts \
    TASKS=postgresql://cupboard_tasks_owner@localhost/cupboard_tasks \
    NEWS=postgresql://cupboard_news_owner@localhost/cupboard_news \
    ./02-copy-data.sh

Ожидается строка «перенесено» для каждой таблицы и итог «количество записей совпадает» (или небольшие расхождения из-за новых записей за время копирования).
Затем **очистите** новые базы: в день перехода скрипт запускается с `--reset`.

### 4.7 Окружение MyApp и AiChat: подготовить заранее

Откройте `docs/upgrade/env-myapp.example` и `env-aichat.example`. **Пока не меняйте рабочие файлы**: подготовьте новые версии рядом
(например, `env.new`) и подставьте в момент перехода. Важно: в окружении MyApp **оставьте** прежнюю `ConnectionStrings__DefaultConnection`
(указывающую на старую базу): новый код использует `ConnectionStrings__Accounts`, а старая сборка при откате продолжит работать со старой базой.

---

## 5. Окно перехода (сайт недоступен)

Время начала запишите; всё ниже выполняйте по порядку.

1. **Остановите приложение и чаты:**

       sudo systemctl stop <сервис MyApp> <сервис AiChat>

2. **Финальная копия старой базы** (данные уже не меняются):

       pg_dump -h localhost -U myapp -Fc myapp_prod > ~/backup/pre-upgrade/myapp_prod-final.dump

3. **Перенос данных** (из `docs/upgrade`, переменные как в 4.6):

       ./02-copy-data.sh --reset

   Дождитесь строки «Готово: данные перенесены, количество записей совпадает» (зелёной). **При любом сообщении «РАСХОЖДЕНИЕ» или ошибке дальше не идите**:
   разберитесь или переходите к откату (раздел 7).
4. **Подставьте новые настройки**: `env.new` вместо рабочих файлов окружения MyApp и AiChat (резерв уже сделан в 4.1).
5. **Выложите MyApp** (на своём компьютере): `./publish.sh`. Скрипт прогонит тесты, соберёт, выложит и перезапустит MyApp.
   Проверьте: `curl -s https://sshch.online/health/ready` отвечает `Healthy`. Откройте сайт: вход должен работать (задачи и новости пока недоступны: их сервисы ещё не запущены).
6. **Выложите AiChat**: `./publish-aichat.sh`. Чаты открываются.
7. **Выложите новости и задачи:** `./publish-news.sh` и `./publish-tasks.sh`. Каждый скрипт сам ждёт готовности сервиса.
   Включите автозапуск: `sudo systemctl enable cupboard-news cupboard-tasks`.
8. **Проверки** (раздел 6). Если всё в порядке, сайт снова открыт.

Если на шаге 5–7 выкладка откатилась сама (скрипты возвращают прежнюю сборку при неудаче), смотрите журнал: `journalctl -u <сервис> -n 80`, см. таблицу неполадок в разделе 8.

---

## 6. Проверка после перехода

Входите **с телефона и с компьютера**, под своим аккаунтом (пароль прежний).

| Что проверить | Как | Ожидается |
|---|---|---|
| Состояние сервисов | `curl https://sshch.online/health/ready`, `/health/news`, `/health/tasks` | 200 везде |
| Вход | войти, обновить страницу | остаётесь вошедшим (Cookies: `cupboard_rt` HttpOnly; Local Storage пуст) |
| Задачи | вкладка «Задачи» | все старые задачи на месте; срок у старых задач «12:00 того же дня» (раньше хранилась только дата) |
| Проекты и разделы | «Пользователь», дерево и календарь | проекты, разделы, задачи видны; создайте раздел и задачу |
| Заметки | «Заметки» | старые заметки открываются; новая сохраняется; картинка загружается; «Редактировать» работает |
| Поиск | строка поиска в шапке | находит задачи, заметки, чаты |
| Новости | лента, комментарий, перевод | работают, имя автора видно |
| Чаты | отправить сообщение | отвечает |
| Удаление аккаунта | на тестовом аккаунте | проходит; данные удалены во всех сервисах |
| Закрытость | `curl -i https://sshch.online/internal/users/names` | **404** |
| Журналы | `journalctl -u cupboard-news -u cupboard-tasks -f` | без повторяющихся ошибок |

Новый пользователь регистрируется и подтверждает почту так же, как раньше.

---

## 7. Откат

**Когда нужен:** скрипт переноса сообщил о расхождениях, выкладка не удалась, после перехода найдена серьёзная ошибка.

Старая база и ваши резервные копии нетронуты, поэтому откат это возврат прежнего кода и настроек:

1. `sudo systemctl stop cupboard-news cupboard-tasks <сервис MyApp> <сервис AiChat>`
2. Верните файлы окружения из `~/backup/pre-upgrade/env-*.bak`.
3. На своём компьютере: `git checkout old-version` и выложите прежние сборки теми же скриптами (`./publish.sh`, `./publish-aichat.sh`).
4. Старая версия снова работает со старой базой `myapp_prod`.

Что теряется: всё, что пользователи сделали **после** перехода (в новых базах). Поэтому решение об откате принимайте как можно раньше.
Если нужно сохранить новые данные, не откатывайтесь: исправляйте вперёд (разделы 8 и 9).

---

## 8. Если что-то пошло не так

| Симптом | Вероятная причина | Что делать |
|---|---|---|
| MyApp не стартует: «Не задан Auth:KeysDirectory» | нет ключа аккаунтов | шаг 4.3, переменная `Auth__KeysDirectory` |
| MyApp не стартует, ошибка подключения | `ConnectionStrings__Accounts` неверна | проверьте пароль и базу; роль `cupboard_accounts_app` |
| `/health/ready` 503 «migrations» | миграции не применены | шаг 4.4.3 |
| Вход работает, а «Задачи»/«Новости» дают 502 | сервис не запущен или другой порт | `systemctl status cupboard-tasks`; порты 5300 и 5200; `Services__Tasks__BaseUrl` |
| Сразу после входа «Сессия истекла, войдите снова» (или «Сервис не принял вход») | сервисы не получают ключи: MyApp отвечает 400 на `Host: 127.0.0.1` из-за `AllowedHosts` | исправлено в коде (адреса сервера разрешены всегда); проверка: `curl -i http://127.0.0.1:<порт MyApp>/.well-known/jwks.json` даёт 200 |
| Выбрасывает на вход раз в 15 минут и после обновления страницы | продление отклонено проверкой Origin (журнал MyApp: «CSRF: Origin ...») | Nginx: `proxy_set_header Host $host; proxy_set_header X-Forwarded-Proto $scheme;` и задайте `App__BaseUrl=https://sshch.online` |
| Сервисы дают 401 на всё | не видят ключи аккаунтов | в журнале «IDX20803»: проверьте `Trust__Accounts__MetadataAddress` (порт MyApp!), что MyApp запущен |
| Чаты дают 401 | AiChat не переведён | `env-aichat.example`: `Auth__MetadataAddress`; удалить `DataProtection__KeysPath` |
| Сервис не стартует: «Не задан Trust:Accounts:MetadataAddress» / «ConnectionStrings:Tasks» | не заполнен файл окружения | `/etc/cupboard-<сервис>/env` |
| Пустые задачи после перехода | скрипт сообщил расхождение или пропустил таблицу | вывод скрипта; `--reset` и повтор (раздел 5, шаг 3) |
| Не могу удалить аккаунт: 503 | один из сервисов недоступен | запустите сервис и повторите (повтор безопасен) |
| Имена участников проекта и авторов комментариев «Пользователь» | сервисы не достучались до MyApp | `Services__Accounts__BaseUrl`; журнал сервиса |
| Выбор ответственных проекта пуст | сервис аккаунтов недоступен для задач | то же |
| Сообщения «Недопустимый источник запроса» при входе | прокси меняет Host | Nginx передаёт `Host` и `X-Forwarded-For/Proto` (как для остального приложения) |

---

## 9. После перехода

**Через 1–2 недели стабильной работы:**
* удалите резерв: `DROP DATABASE myapp_prod;` (сначала убедитесь, что `~/backup/pre-upgrade/myapp_prod-final.dump` сохранён в надёжном месте);
* уберите из окружения MyApp `ConnectionStrings__DefaultConnection`;
* уберите старые резервные файлы окружения;
* в AiChat закройте доступ пользователя к каталогу ключей MyApp (он больше не нужен).

**Резервные копии:** теперь базы четыре: `cupboard_accounts`, `cupboard_tasks`, `cupboard_news` и база AiChat. Дополните скрипт и расписание бэкапов
(и проверку восстановления), старую `myapp_prod` из списка уберите после её удаления.

**Выкладка в обычное время:**
* MyApp (шлюз и аккаунты и клиент): `./publish.sh`
* задачи: `./publish-tasks.sh`; новости: `./publish-news.sh`; чаты: `./publish-aichat.sh`
* Менять базу задач или новостей нужно **только своим сервисом**: в модель добавили поле, `dotnet ef migrations add <Имя> --context TasksDbContext --project src/MyApp.Tasks.Api --startup-project src/MyApp.Tasks.Api`, скрипт `migrations script`
  (`--idempotent`), применить под ролью `*_owner`, затем выложить сервис. Для аккаунтов то же с `AccountsDbContext`, проектами Infrastructure и Web.

**Ротация ключей:** положите новый файл с более поздним именем в каталог ключей нужного сервиса и перезапустите его; через 15 минут удалите старый
(AUTH.md, раздел 6).

**Мониторинг:** к существующей проверке `/health/ready` добавьте `/health/news` и `/health/tasks`; для каждой новой службы полезен
`systemctl is-active` в вашем боте.

**Дальше по плану:** мобильный клиент (общий API уже готов), затем оплата (отдельный сервис и база по тому же образцу); см. PLAN.md.
