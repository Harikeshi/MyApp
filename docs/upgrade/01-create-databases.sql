-- Три новые базы: аккаунты, задачи, новости. Выполняется под суперпользователем postgres, один раз:
--
--   sudo -u postgres psql \
--     -v acc_owner_pw="'...'" -v acc_app_pw="'...'" \
--     -v tasks_owner_pw="'...'" -v tasks_app_pw="'...'" \
--     -v news_owner_pw="'...'" -v news_app_pw="'...'" \
--     -f 01-create-databases.sql
--
-- (шесть РАЗНЫХ длинных паролей; их место в менеджере паролей, в репозиторий они не попадают)
--
-- Для каждой базы две роли:
--   *_owner: владелец базы и таблиц; под ней выполняются МИГРАЦИИ (создание и изменение таблиц) и перенос данных;
--   *_app:   под ней работает сам сервис: только читать и писать данные, менять структуру не может.
-- Ни одна роль не видит чужую базу: взлом сервиса задач не даёт доступа к паролям из базы аккаунтов.
-- Старая база (myapp_prod) этим скриптом не затрагивается: она остаётся как резерв для отката.

\set ON_ERROR_STOP on

-- ===================== аккаунты =====================
CREATE ROLE cupboard_accounts_owner LOGIN PASSWORD :acc_owner_pw NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE ROLE cupboard_accounts_app   LOGIN PASSWORD :acc_app_pw   NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE DATABASE cupboard_accounts OWNER cupboard_accounts_owner ENCODING 'UTF8';
REVOKE ALL ON DATABASE cupboard_accounts FROM PUBLIC;
GRANT CONNECT ON DATABASE cupboard_accounts TO cupboard_accounts_app;

\connect cupboard_accounts
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA accounts AUTHORIZATION cupboard_accounts_owner;
GRANT USAGE ON SCHEMA accounts TO cupboard_accounts_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_accounts_owner IN SCHEMA accounts GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cupboard_accounts_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_accounts_owner IN SCHEMA accounts GRANT USAGE, SELECT ON SEQUENCES TO cupboard_accounts_app;

-- ===================== задачи =====================
\connect postgres
CREATE ROLE cupboard_tasks_owner LOGIN PASSWORD :tasks_owner_pw NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE ROLE cupboard_tasks_app   LOGIN PASSWORD :tasks_app_pw   NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE DATABASE cupboard_tasks OWNER cupboard_tasks_owner ENCODING 'UTF8';
REVOKE ALL ON DATABASE cupboard_tasks FROM PUBLIC;
GRANT CONNECT ON DATABASE cupboard_tasks TO cupboard_tasks_app;

\connect cupboard_tasks
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA tasks AUTHORIZATION cupboard_tasks_owner;
GRANT USAGE ON SCHEMA tasks TO cupboard_tasks_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_tasks_owner IN SCHEMA tasks GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cupboard_tasks_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_tasks_owner IN SCHEMA tasks GRANT USAGE, SELECT ON SEQUENCES TO cupboard_tasks_app;

-- ===================== новости =====================
\connect postgres
CREATE ROLE cupboard_news_owner LOGIN PASSWORD :news_owner_pw NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE ROLE cupboard_news_app   LOGIN PASSWORD :news_app_pw   NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE DATABASE cupboard_news OWNER cupboard_news_owner ENCODING 'UTF8';
REVOKE ALL ON DATABASE cupboard_news FROM PUBLIC;
GRANT CONNECT ON DATABASE cupboard_news TO cupboard_news_app;

\connect cupboard_news
REVOKE ALL ON SCHEMA public FROM PUBLIC;
CREATE SCHEMA news AUTHORIZATION cupboard_news_owner;
GRANT USAGE ON SCHEMA news TO cupboard_news_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_news_owner IN SCHEMA news GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cupboard_news_app;
ALTER DEFAULT PRIVILEGES FOR ROLE cupboard_news_owner IN SCHEMA news GRANT USAGE, SELECT ON SEQUENCES TO cupboard_news_app;

-- Права рабочих ролей на таблицы выдаются автоматически (ALTER DEFAULT PRIVILEGES выше): всё, что создадут миграции
-- под *_owner в своей схеме, сразу доступно *_app для чтения и записи.
