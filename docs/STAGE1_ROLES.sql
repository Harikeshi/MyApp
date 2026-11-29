-- Роли PostgreSQL по модулям (необязательный шаг этапа 1, но он и есть «наименьшие права»).
--
-- Идея: у каждого модуля своя роль, которая видит ТОЛЬКО свою схему. Тогда даже при уязвимости (например, SQL-инъекции)
-- в модуле задач через его подключение нельзя прочитать пароли из схемы accounts или комментарии из news.
-- Миграции по-прежнему выполняет владелец таблиц (роль myapp, строка DefaultConnection).
--
-- Запуск (под владельцем таблиц, пароли подставьте свои; psql подставит их в :'...'):
--   psql -h localhost -U myapp -d myapp_prod \
--     -v accounts_pw="'ПАРОЛЬ1'" -v tasks_pw="'ПАРОЛЬ2'" -v news_pw="'ПАРОЛЬ3'" -v owner=myapp -f STAGE1_ROLES.sql
-- Потом в окружении MyApp:
--   ConnectionStrings__Accounts=Host=localhost;Database=myapp_prod;Username=cupboard_accounts;Password=ПАРОЛЬ1
--   ConnectionStrings__Tasks=...Username=cupboard_tasks;Password=ПАРОЛЬ2
--   ConnectionStrings__News=...Username=cupboard_news;Password=ПАРОЛЬ3
-- Без этих переменных приложение работает как раньше, на DefaultConnection.

\set ON_ERROR_STOP on

-- роли без права создавать что-либо; вход только с паролем
CREATE ROLE cupboard_accounts LOGIN PASSWORD :accounts_pw NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE ROLE cupboard_tasks    LOGIN PASSWORD :tasks_pw    NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE ROLE cupboard_news     LOGIN PASSWORD :news_pw     NOSUPERUSER NOCREATEDB NOCREATEROLE;

-- к базе подключиться могут (по умолчанию так и есть), но схема public им не нужна
REVOKE ALL ON SCHEMA public FROM cupboard_accounts, cupboard_tasks, cupboard_news;

-- accounts
GRANT USAGE ON SCHEMA accounts TO cupboard_accounts;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA accounts TO cupboard_accounts;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA accounts TO cupboard_accounts;
ALTER DEFAULT PRIVILEGES FOR ROLE :owner IN SCHEMA accounts GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cupboard_accounts;
ALTER DEFAULT PRIVILEGES FOR ROLE :owner IN SCHEMA accounts GRANT USAGE, SELECT ON SEQUENCES TO cupboard_accounts;

-- tasks
GRANT USAGE ON SCHEMA tasks TO cupboard_tasks;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA tasks TO cupboard_tasks;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA tasks TO cupboard_tasks;
ALTER DEFAULT PRIVILEGES FOR ROLE :owner IN SCHEMA tasks GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cupboard_tasks;
ALTER DEFAULT PRIVILEGES FOR ROLE :owner IN SCHEMA tasks GRANT USAGE, SELECT ON SEQUENCES TO cupboard_tasks;

-- news
GRANT USAGE ON SCHEMA news TO cupboard_news;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA news TO cupboard_news;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA news TO cupboard_news;
ALTER DEFAULT PRIVILEGES FOR ROLE :owner IN SCHEMA news GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO cupboard_news;
ALTER DEFAULT PRIVILEGES FOR ROLE :owner IN SCHEMA news GRANT USAGE, SELECT ON SEQUENCES TO cupboard_news;

-- Проверка (под каждой из ролей по очереди; нужные запросы проходят, чужие отказывают):
--   psql -U cupboard_tasks -d myapp_prod -c 'SELECT count(*) FROM tasks."Todos"'          -- работает
--   psql -U cupboard_tasks -d myapp_prod -c 'SELECT count(*) FROM accounts."AspNetUsers"' -- permission denied
