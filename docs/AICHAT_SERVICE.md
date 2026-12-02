# Сервис чатов (MyApp.AiChat.Api)

Бывший отдельный репозиторий AiChat теперь живёт в решении рядом с задачами и новостями и устроен так же.

| | |
|---|---|
| Проект | `src/MyApp.AiChat.Api` (пространство имён `MyApp.AiChatApi`), тесты `tests/MyApp.AiChat.Tests` |
| Процесс | `cupboard-aichat`, `127.0.0.1:5058`, пользователь `cupboard-aichat` |
| База | прежняя база AiChat (`aichatdb`), схема `public`; таблицы и история миграций **не меняются** |
| Файлы | `Storage__RootPath`, вне каталога приложения (`/var/lib/cupboard-aichat/files`) |
| Вход | JWT аккаунтов, `aud = cupboard-chat`, обязательно `sid` (токен пользователя). Ключи: `Trust__Accounts__MetadataAddress` |
| Служебный адрес | `POST /internal/users/{id}/purge`: токен аккаунтов, `scope = chats:purge`, `user = id` |
| Проверки | `/health`, `/health/ready` (база + миграции); в MyApp `/health/chat` |
| Шлюз | MyApp пересылает `/api/**` (после входа, лимит `api`); адрес `Services__Chat__BaseUrl` (старое имя `AiChat__BaseUrl`) |

## Что изменилось по сравнению со старым AiChat

* Вход через общий `AddServiceIdentity` (как у задач и новостей): служебный токен без `sid` больше не открывает пользовательское API.
* Удаление данных при удалении аккаунта: раньше MyApp пересылал токен пользователя на `DELETE /api/account/data`;
  теперь служебный вызов `/internal/users/{id}/purge` с токеном на одну минуту и на одного пользователя
  (`RemoteChatPurger`, как `RemoteTasksPurger`). Адрес `/api/account/data` удалён.
* `Storage:RootPath` с `~` раскрывается в домашний каталог; в Production каталог внутри приложения не принимается
  (раньше `~/.aichat/files` превращался в папку `/opt/aichat/~/.aichat/files`, которую стирал `rsync --delete` при выкладке).
* Ошибка провайдера модели пишется в журнал, браузеру уходит только «Ошибка при обращении к AI-провайдеру» (раньше текст ответа шлюза целиком);
  таймаут модели отдаёт 504.
* Лимит запросов на пользователя (`RateLimit:ApiPerMinute`, 300), заголовки `nosniff` / `no-store`, ProblemDetails.
* Удалено неиспользуемое: `UserApiKey`, `ChatSettings`, пакеты FluentValidation, Swashbuckle, OpenApi, Serilog (не подключались),
  HTTPS-профиль запуска.

## Миграции

    dotnet ef migrations add <Имя> --project src/MyApp.AiChat.Api --startup-project src/MyApp.AiChat.Api
    dotnet ef migrations script --idempotent --project src/MyApp.AiChat.Api --startup-project src/MyApp.AiChat.Api -o migrate-aichat.sql

**Внимание.** В снимке модели (`AiChatDbContextModelSnapshot`) есть колонки `Models.AllowedEmail` и `Models.MonthlyTokenLimit`
(миграция `AddModelAccessAndLimits`), а в классе `Model` их нет. Следующая `migrations add` предложит их удалить (`DropColumn`).
Если функция доступа по почте и месячных лимитов больше не нужна, это правильно: проверьте, что в миграции только эти два `DropColumn`.
Если нужна, верните свойства в `Entities/Model.cs` до создания миграции.
Миграция `HttpLitePatch` пустая: её можно оставить (она уже применена).

## Переход со старого AiChat (один раз, ~10 минут остановки чатов)

1. Пользователь и каталоги:

       sudo useradd --system --home /opt/cupboard-aichat --shell /usr/sbin/nologin cupboard-aichat
       sudo install -d -o cupboard-aichat -g cupboard-aichat /opt/cupboard-aichat
       sudo install -d -m 750 -o root -g cupboard-aichat /etc/cupboard-aichat

2. Окружение: `docs/deploy/aichat.env.example` → `/etc/cupboard-aichat/env` (chmod 640). Строку подключения и ключ модели
   возьмите из старого `/etc/aichat/aichat.env`.
3. Служба и скрипт: `cupboard-aichat.service` → `/etc/systemd/system/`, `aichat-deploy.sh` → `/usr/local/bin/` (chmod 755),
   `sudo systemctl daemon-reload`.
4. Остановите старый: `sudo systemctl stop aichat && sudo systemctl disable aichat`.
5. **Файлы чатов.** Найдите, где они лежат: значение `Storage__RootPath` в старом окружении; если его нет, то `/opt/aichat/~/.aichat/files`
   (`sudo ls -la '/opt/aichat/~/.aichat/files'`). Перенесите:

       sudo install -d -o cupboard-aichat -g cupboard-aichat -m 750 /var/lib/cupboard-aichat/files
       sudo rsync -a '<старый каталог>/' /var/lib/cupboard-aichat/files/
       sudo chown -R cupboard-aichat:cupboard-aichat /var/lib/cupboard-aichat

   Если каталога нет, файлы стёрла прежняя выкладка: старые вложения скачать не получится, сами сообщения на месте.
6. Выложите: `./publish-aichat.sh`, затем `sudo systemctl enable cupboard-aichat`. Проверка: `curl -s http://127.0.0.1:5058/health/ready`.
7. MyApp: `./publish.sh` (удаление данных чатов теперь идёт служебным вызовом). Проверка: `curl -s https://sshch.online/health/chat`.
8. Через неделю: удалите `/opt/aichat`, `/etc/aichat`, `aichat.service`, `/usr/local/bin/` старый скрипт.
