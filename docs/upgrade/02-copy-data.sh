#!/usr/bin/env bash
# Перенос данных из СТАРОЙ базы (myapp_prod) в три новые: аккаунты, задачи, новости.
#
# Работает с любой прежней версией: исходной (таблицы в схеме public, срок задачи DueDate) и промежуточными
# (задачи с проектами, заметки, схемы accounts/tasks/news). Скрипт сам находит, где лежит каждая таблица и какие в ней колонки,
# и переносит то, что есть в обеих базах. Старая база только читается и не меняется.
#
# Использование (приложение при этом ОСТАНОВЛЕНО, иначе часть записей потеряется):
#   OLD=postgresql://myapp@localhost/myapp_prod \
#   ACCOUNTS=postgresql://cupboard_accounts_owner@localhost/cupboard_accounts \
#   TASKS=postgresql://cupboard_tasks_owner@localhost/cupboard_tasks \
#   NEWS=postgresql://cupboard_news_owner@localhost/cupboard_news \
#   ./02-copy-data.sh [--reset]
#
# Пароли в адреса не пишите: положите их в ~/.pgpass (chmod 600), строка на базу:
#   localhost:5432:myapp_prod:myapp:ПАРОЛЬ
#   localhost:5432:cupboard_accounts:cupboard_accounts_owner:ПАРОЛЬ   и так далее.
#
# --reset сначала очищает таблицы новых баз (для повторного запуска после сбоя). Без него новые базы должны быть пустыми.
# Сессии (RefreshTokens) не переносятся: после перехода все входят заново один раз.

set -euo pipefail

: "${OLD:?задайте OLD}" "${ACCOUNTS:?задайте ACCOUNTS}" "${TASKS:?задайте TASKS}" "${NEWS:?задайте NEWS}"
RESET=0; [ "${1:-}" = "--reset" ] && RESET=1

PSQL=(psql -X -v ON_ERROR_STOP=1 -q)
red()   { printf '\033[31m%s\033[0m\n' "$*"; }
green() { printf '\033[32m%s\033[0m\n' "$*"; }

# q БАЗА 'SQL': один результат без оформления
q() { "${PSQL[@]}" "$1" -A -t -c "$2"; }

# where_is ТАБЛИЦА: схема.таблица в старой базе (public, если таблица там; иначе accounts/tasks/news) или пусто
where_is() {
  q "$OLD" "SELECT quote_ident(schemaname)||'.'||quote_ident(tablename) FROM pg_tables
            WHERE tablename = '$1' AND schemaname IN ('public','accounts','tasks','news')
            ORDER BY (schemaname = 'public') DESC LIMIT 1"
}

# columns БАЗА СХЕМА ТАБЛИЦА: колонки по порядку
columns() {
  q "$1" "SELECT column_name FROM information_schema.columns
          WHERE table_schema = '$2' AND table_name = '$3' ORDER BY ordinal_position"
}

# common СТАРАЯ_СХЕМА ТАБЛИЦА НОВАЯ_БАЗА НОВАЯ_СХЕМА: колонки, которые есть в обеих (через запятую, в кавычках)
common() {
  local old_cols new_cols out=()
  old_cols=$(columns "$OLD" "$1" "$2")
  new_cols=$(columns "$3" "$4" "$2")
  while IFS= read -r c; do
    [ -n "$c" ] && grep -qxF "$c" <<<"$old_cols" && out+=("\"$c\"")
  done <<<"$new_cols"
  (IFS=,; echo "${out[*]}")
}

# copy БАЗА СХЕМА ТАБЛИЦА: общий случай, колонки одинаковые по имени
copy() {
  local db="$1" schema="$2" table="$3" old old_schema cols
  old=$(where_is "$table")
  if [ -z "$old" ]; then echo "  $table: нет в старой базе, пропуск"; return; fi
  old_schema=${old%%.*}
  cols=$(common "$old_schema" "$table" "$db" "$schema")
  "${PSQL[@]}" "$OLD" -c "\\copy (SELECT $cols FROM $old) TO STDOUT WITH (FORMAT csv)" \
    | "${PSQL[@]}" "$db" -c "\\copy $schema.\"$table\" ($cols) FROM STDIN WITH (FORMAT csv)"
  echo "  $table: перенесено"
}

# задачи: из срока-даты (DueDate) в срок-время (DueAt); остальное как есть
copy_todos() {
  local old old_schema
  old=$(where_is Todos)
  if [ -z "$old" ]; then echo "  Todos: нет в старой базе, пропуск"; return; fi
  old_schema=${old%%.*}

  if grep -qxF DueAt <<<"$(columns "$OLD" "$old_schema" Todos)"; then
    copy "$TASKS" tasks Todos
    return
  fi

  # Исходная версия: у задачи была только дата. Берём 12:00 по UTC этого дня: это тот же день в любом часовом поясе
  # от UTC-11 до UTC+11. Задачи без даты получают время создания.
  "${PSQL[@]}" "$OLD" -c "\\copy (SELECT \"Id\",\"UserId\",\"Title\",\"IsDone\",\"CreatedAt\",
        COALESCE((\"DueDate\"::timestamp + interval '12 hours') AT TIME ZONE 'UTC', \"CreatedAt\"),
        \"Priority\" FROM $old) TO STDOUT WITH (FORMAT csv)" \
    | "${PSQL[@]}" "$TASKS" -c "\\copy tasks.\"Todos\" (\"Id\",\"UserId\",\"Title\",\"IsDone\",\"CreatedAt\",\"DueAt\",\"Priority\") FROM STDIN WITH (FORMAT csv)"
  echo "  Todos: перенесено (срок-дата преобразован в срок-время)"
}

# reset БАЗА СХЕМА: очистить все таблицы схемы, кроме истории миграций
reset() {
  q "$1" "DO \$\$ DECLARE t text; BEGIN
            FOR t IN SELECT quote_ident(schemaname)||'.'||quote_ident(tablename) FROM pg_tables
                     WHERE schemaname = '$2' AND tablename <> '__EFMigrationsHistory' LOOP
              EXECUTE 'TRUNCATE ' || t || ' RESTART IDENTITY CASCADE';
            END LOOP; END \$\$"
}

# fix_sequences БАЗА СХЕМА: следующий Id = максимальный + 1 (иначе новые записи получили бы уже занятые номера)
fix_sequences() {
  q "$1" "DO \$\$ DECLARE r record; BEGIN
            FOR r IN SELECT table_name t, column_name c FROM information_schema.columns
                     WHERE table_schema = '$2' AND is_identity = 'YES' LOOP
              EXECUTE format('SELECT setval(pg_get_serial_sequence(%L, %L), COALESCE((SELECT MAX(%I) FROM %I.%I), 0) + 1, false)',
                             '$2.' || quote_ident(r.t), r.c, r.c, '$2', r.t);
            END LOOP; END \$\$"
}

echo "== Проверка подключений"
for url in "$OLD" "$ACCOUNTS" "$TASKS" "$NEWS"; do q "$url" "SELECT 1" >/dev/null || { red "Нет подключения: $url"; exit 1; }; done
q "$ACCOUNTS" "SELECT 1 FROM information_schema.tables WHERE table_schema='accounts' AND table_name='AspNetUsers'" | grep -q 1 \
  || { red "В базе аккаунтов нет таблиц: сначала примените миграции (docs/UPGRADE.md, шаг 6)"; exit 1; }

if [ "$RESET" = 1 ]; then
  echo "== Очистка новых баз (--reset)"
  reset "$ACCOUNTS" accounts; reset "$TASKS" tasks; reset "$NEWS" news
fi

# новые базы должны быть пусты: иначе копирование упрётся в повторы или смешает данные
for pair in "$ACCOUNTS accounts AspNetUsers" "$TASKS tasks Todos" "$NEWS news News"; do
  set -- $pair
  n=$(q "$1" "SELECT count(*) FROM $2.\"$3\"")
  [ "$n" = 0 ] || { red "В $2.\"$3\" уже есть данные ($n). Запустите с --reset, если это остатки неудачной попытки."; exit 1; }
done

echo "== Аккаунты"
for t in AspNetUsers AspNetRoles AspNetUserRoles AspNetUserClaims AspNetRoleClaims AspNetUserLogins AspNetUserTokens; do
  copy "$ACCOUNTS" accounts "$t"
done
fix_sequences "$ACCOUNTS" accounts

echo "== Задачи, проекты, заметки"
for t in Projects ProjectMembers Branches Notes NoteImages; do copy "$TASKS" tasks "$t"; done
copy_todos
fix_sequences "$TASKS" tasks

echo "== Новости"
for t in NewsSources News NewsTranslations NewsComments NewsCommentReports; do copy "$NEWS" news "$t"; done
fix_sequences "$NEWS" news

echo "== Сверка количества записей (старая база и новая)"
bad=0
check() { # БАЗА СХЕМА ТАБЛИЦА
  local old n_old n_new
  old=$(where_is "$3")
  [ -z "$old" ] && return
  n_old=$(q "$OLD" "SELECT count(*) FROM $old")
  n_new=$(q "$1" "SELECT count(*) FROM $2.\"$3\"")
  if [ "$n_old" = "$n_new" ]; then printf '  %-22s %8s = %-8s ok\n' "$3" "$n_old" "$n_new"
  else printf '  %-22s %8s != %-8s РАСХОЖДЕНИЕ\n' "$3" "$n_old" "$n_new"; bad=1; fi
}
for t in AspNetUsers AspNetRoles AspNetUserRoles AspNetUserClaims AspNetUserLogins AspNetUserTokens; do check "$ACCOUNTS" accounts "$t"; done
for t in Projects ProjectMembers Branches Notes NoteImages Todos; do check "$TASKS" tasks "$t"; done
for t in NewsSources News NewsTranslations NewsComments NewsCommentReports; do check "$NEWS" news "$t"; done

[ "$bad" = 0 ] && green "Готово: данные перенесены, количество записей совпадает" || { red "Есть расхождения: проверьте вывод выше, не запускайте сервисы"; exit 1; }
