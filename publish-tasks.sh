#!/usr/bin/env bash
# Выкладка сервиса задач (MyApp.Tasks.Api) на сервер. Устроена как publish.sh.
#
# Использование:
#   ./publish-tasks.sh                  # сервер по умолчанию (см. SERVER ниже)
#   ./publish-tasks.sh user@host        # указать сервер аргументом
#   SKIP_TESTS=1 ./publish-tasks.sh     # пропустить тесты (только в крайнем случае)
#
# Серверный скрипт: docs/deploy/tasks-deploy.sh (положить в /usr/local/bin/tasks-deploy.sh).
# Сервис слушает только 127.0.0.1, поэтому итоговую проверку выполняет сам сервер.

set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"

SERVER="${1:-${SERVER:-deploy@144.31.118.84}}"
REMOTE_TEMP="/tmp/cupboard-tasks-new"
REMOTE_DEPLOY="/usr/local/bin/tasks-deploy.sh"

red()   { printf '\033[31m%s\033[0m\n' "$*"; }
green() { printf '\033[32m%s\033[0m\n' "$*"; }
fail()  { red "$*"; exit 1; }

command -v dotnet >/dev/null 2>&1 || fail "Не найден dotnet: установите .NET SDK"
command -v ssh    >/dev/null 2>&1 || fail "Не найден ssh"

if [ "${SKIP_TESTS:-0}" != "1" ]; then
    echo "==> Тесты"
    dotnet test --nologo || fail "Тесты не прошли, выкладка отменена"
else
    echo "==> Тесты пропущены (SKIP_TESTS=1)"
fi

echo "==> Публикация"
rm -rf out-tasks
dotnet publish src/MyApp.Tasks.Api -c Release -o out-tasks || fail "Публикация не удалась"

echo "==> Копирование на $SERVER:$REMOTE_TEMP"
ssh "$SERVER" "rm -rf '$REMOTE_TEMP' && mkdir -p '$REMOTE_TEMP'" || fail "Не удалось подготовить каталог на сервере"
if command -v rsync >/dev/null 2>&1; then
    rsync -az --delete out-tasks/ "$SERVER:$REMOTE_TEMP/" || fail "Копирование (rsync) не удалось"
else
    scp -r out-tasks/. "$SERVER:$REMOTE_TEMP/" || fail "Копирование (scp) не удалось"
fi

echo "==> Выкладка на сервере (может потребоваться пароль sudo)"
ssh -t "$SERVER" "sudo $REMOTE_DEPLOY" || fail "Выкладка на сервере завершилась ошибкой (возможно, сработал откат)"

green "Готово: сервис задач выложен и отвечает на /health/ready"
