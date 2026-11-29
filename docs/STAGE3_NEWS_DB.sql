-- Отдельная база для сервиса новостей (этап 3). Выполняется под суперпользователем postgres.
--
--   sudo -u postgres psql -v owner_pw="'ПАРОЛЬ_ВЛАДЕЛЬЦА'" -v app_pw="'ПАРОЛЬ_СЕРВИСА'" -f STAGE3_NEWS_DB.sql
--
-- Две роли с разными правами:
--   cupboard_news_owner: владелец базы и таблиц; под ней выполняются МИГРАЦИИ (создание и изменение таблиц);
--   cupboard_news_app:   под ней работает сам сервис: только читать и писать данные, менять структуру не может.
-- Ни одна из них не видит базу аккаунтов (myapp_prod): это отдельная база и отдельные роли.

\set ON_ERROR_STOP on

CREATE ROLE cupboard_news_owner LOGIN PASSWORD :owner_pw NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE ROLE cupboard_news_app   LOGIN PASSWORD :app_pw   NOSUPERUSER NOCREATEDB NOCREATEROLE;

CREATE DATABASE cupboard_news OWNER cupboard_news_owner ENCODING 'UTF8';
REVOKE ALL ON DATABASE cupboard_news FROM PUBLIC;
GRANT CONNECT ON DATABASE cupboard_news TO cupboard_news_app;

\connect cupboard_news

-- все таблицы сервиса в схеме news (так их создаёт миграция); схема public не нужна никому
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA news AUTHORIZATION cupboard_news_owner;

GRANT USAGE ON SCHEMA news TO cupboard_news_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA news TO cupboard_news_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA news TO cupboard_news_app;

-- таблицы, которые миграции создадут потом, получат те же права автоматически
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_news_owner IN SCHEMA news
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cupboard_news_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_news_owner IN SCHEMA news
    GRANT USAGE, SELECT ON SEQUENCES TO cupboard_news_app;

-- Сервис не меняет структуру, поэтому история миграций ему только читается (проверка «миграции применены»).
-- (таблица news."__EFMigrationsHistory" создаётся миграцией и получает права из строк выше)
