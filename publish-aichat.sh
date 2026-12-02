#!/usr/bin/env bash
# Выкладка сервиса чатов (MyApp.AiChat.Api) на сервер. Устроена как publish.sh.
#
# Использование:
#   ./publish-aichat.sh                  # сервер по умолчанию (см. SERVER ниже)
#   ./publish-aichat.sh user@host        # указать сервер аргументом
#   SKIP_TESTS=1 ./publish-aichat.sh     # пропустить тесты (только в крайнем случае)
#
# Серверный скрипт: docs/deploy/aichat-deploy.sh (положить в /usr/local/bin/aichat-deploy.sh).
# Сервис слушает только 127.0.0.1, поэтому итоговую проверку выполняет сам сервер.

set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"

SERVER="${1:-${SERVER:-deploy@144.31.118.84}}"
REMOTE_TEMP="/tmp/cupboard-aichat-new"
REMOTE_DEPLOY="/usr/local/bin/aichat-deploy.sh"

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
rm -rf out-aichat
dotnet publish src/MyApp.AiChat.Api -c Release -o out-aichat || fail "Публикация не удалась"

echo "==> Копирование на $SERVER:$REMOTE_TEMP"
ssh "$SERVER" "rm -rf '$REMOTE_TEMP' && mkdir -p '$REMOTE_TEMP'" || fail "Не удалось подготовить каталог на сервере"
if command -v rsync >/dev/null 2>&1; then
    rsync -az --delete out-aichat/ "$SERVER:$REMOTE_TEMP/" || fail "Копирование (rsync) не удалось"
else
    scp -r out-aichat/. "$SERVER:$REMOTE_TEMP/" || fail "Копирование (scp) не удалось"
fi

echo "==> Выкладка на сервере (может потребоваться пароль sudo)"
ssh -t "$SERVER" "sudo $REMOTE_DEPLOY" || fail "Выкладка на сервере завершилась ошибкой (возможно, сработал откат)"

green "Готово: сервис чатов выложен и отвечает на /health/ready"
