#!/bin/sh
set -eu

if [ "$#" -lt 2 ]; then
    printf 'Uso: %s stack.env comando-compose [argumentos]\n' "$0" >&2
    exit 2
fi

here=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd -P)
config=$(realpath -- "$1")
shift
if [ ! -f "$config" ]; then
    printf 'Arquivo stack.env indisponível.\n' >&2
    exit 1
fi
config_directory=${config%/*}

# O Compose interpola a base antes de substituir os binds por volumes do ensaio.
export GENSW_DATA_ROOT="$config_directory"
export GENSW_WEB_PORT=3086
export GENSW_API_ENV_FILE="$config_directory/config/api.env"
export GENSW_DB_PASSWORD_FILE="$config_directory/config/postgres-password"
unset GENSW_RELEASE GENSW_POSTGRES_IMAGE

exec docker compose --project-name gensw-ensaio-585 --env-file "$config" \
    --file "$here/../compose.yaml" --file "$here/compose.yaml" "$@"
