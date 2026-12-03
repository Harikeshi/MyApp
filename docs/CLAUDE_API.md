# AiChat: прямое подключение к Claude API

1. Ключ API берётся в Claude Console (платформа для разработчиков). Подписка Claude Pro/Max на claude.ai
   и API оплачиваются отдельно: на аккаунте API нужно пополнить баланс (Billing) и создать ключ (API keys).
2. На сервере в окружении сервиса чатов (там же, где Trust__Accounts__MetadataAddress и строка подключения):

       Claude__ApiKey=sk-ant-...
       # остальное по умолчанию: BaseUrl=https://api.anthropic.com/v1/messages, заголовок x-api-key
       # через шлюз вместо этого: Claude__BaseUrl=<адрес шлюза> и Claude__UseBearerAuth=true

3. Коды моделей в таблице "Models" должны быть настоящими идентификаторами API. Справочник заполняется
   только в пустой базе, поэтому в существующей меняется вручную (чаты ссылаются на Id, они не пострадают):

       UPDATE "Models" SET "Code" = 'claude-sonnet-5-5', "DisplayName" = 'Claude Sonnet 5.5'
        WHERE "Code" = 'claude-sonnet-4';
       -- claude-opus-5-5 уже подходит

4. Перевод новостей настраивается отдельно: Translation__ApiKey (можно тот же ключ), модель claude-haiku-5-5,
   по умолчанию уже x-api-key и https://api.anthropic.com/.

5. Проверка после выкладки: sudo systemctl restart <сервис чатов>, затем отправить сообщение в чате.
   Ошибка 401 в журнале: неверный ключ; 404 not_found_error: неверный код модели; 400 с «credit balance»: пустой баланс API.
