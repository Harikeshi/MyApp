#!/usr/bin/env bash
# Выкладка сервиса новостей (MyApp.News.Api) на сервер. Устроена как publish.sh.
#
# Использование:
#   ./publish-news.sh                  # сервер по умолчанию (см. SERVER ниже)
#   ./publish-news.sh user@host        # указать сервер аргументом
#   SKIP_TESTS=1 ./publish-news.sh     # пропустить тесты (только в крайнем случае)
#
# Серверный скрипт: docs/deploy/news-deploy.sh (положить в /usr/local/bin/news-deploy.sh).
# Сервис слушает только 127.0.0.1, поэтому итоговую проверку выполняет сам сервер.

set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"

SERVER="${1:-${SERVER:-deploy@144.31.118.84}}"
REMOTE_TEMP="/tmp/cupboard-news-new"
REMOTE_DEPLOY="/usr/local/bin/news-deploy.sh"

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
rm -rf out-news
dotnet publish src/MyApp.News.Api -c Release -o out-news || fail "Публикация не удалась"

echo "==> Копирование на $SERVER:$REMOTE_TEMP"
ssh "$SERVER" "rm -rf '$REMOTE_TEMP' && mkdir -p '$REMOTE_TEMP'" || fail "Не удалось подготовить каталог на сервере"
if command -v rsync >/dev/null 2>&1; then
    rsync -az --delete out-news/ "$SERVER:$REMOTE_TEMP/" || fail "Копирование (rsync) не удалось"
else
    scp -r out-news/. "$SERVER:$REMOTE_TEMP/" || fail "Копирование (scp) не удалось"
fi

echo "==> Выкладка на сервере (может потребоваться пароль sudo)"
ssh -t "$SERVER" "sudo $REMOTE_DEPLOY" || fail "Выкладка на сервере завершилась ошибкой (возможно, сработал откат)"

green "Готово: сервис новостей выложен и отвечает на /health/ready"
