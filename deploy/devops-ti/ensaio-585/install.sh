#!/bin/sh
set -eu
umask 027

fail() {
    printf '%s\n' "$1" >&2
    exit 1
}

if [ "$#" -ne 1 ]; then
    printf 'Uso: %s SHA_COMPLETO_DA_REVISAO\n' "$0" >&2
    exit 2
fi
revision=$1
printf '%s\n' "$revision" | grep -Eq '^[0-9a-f]{40}$' || fail 'Informe o SHA completo da revisão.'
[ "$(id -u)" -eq 0 ] || fail 'Execute a instalação como administrador.'

here=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd -P)
work=/srv/apps/gensw-ensaio-585
account=gensw-585
name=gensw-ensaio-585.service
unit=/etc/systemd/system/$name
release="$work/releases/$revision"
deployment="$release/deploy/devops-ti"
config="$work/stack.env"

[ "$(realpath -e -- "$work")" = "$work" ] && [ -d "$work" ] || fail 'Diretório do ensaio indisponível.'
[ -d "$work/config" ] && [ ! -L "$work/config" ] || fail 'Diretório de configuração privada inválido.'
for file in "$config" "$work/config/api.env" "$work/config/postgres-password"; do
    [ -f "$file" ] && [ ! -L "$file" ] || fail 'Arquivo de configuração privada ausente ou inválido.'
done
[ "$(sed -n 's/^GENSW_RELEASE=//p' "$config")" = "$revision" ] || fail 'GENSW_RELEASE diverge da revisão solicitada.'
postgres_image=$(sed -n 's/^GENSW_POSTGRES_IMAGE=//p' "$config")
printf '%s\n' "$postgres_image" | grep -Eq '^postgres@sha256:[0-9a-f]{64}$' || fail 'Informe o digest da imagem PostgreSQL conferida para o ensaio.'

[ ! -L "$unit" ] || fail 'A unidade de destino deve ser um arquivo regular.'
if [ -e "$work/current" ] && [ ! -L "$work/current" ]; then
    fail 'A seleção da revisão deve ser um link simbólico.'
fi
if systemctl is-active --quiet "$name"; then
    cmp -s "$unit" "$here/$name" && [ "$(readlink -- "$work/current")" = "releases/$revision" ] || \
        fail 'Pare a unidade do ensaio antes de trocar a revisão ou a definição do serviço.'
fi

sh "$here/compose.sh" "$config" config --quiet
for service in db api web; do
    if [ "$service" = db ]; then
        image=$postgres_image
    else
        image="gensw/$service:$revision"
        format='{{index .Config.Labels "org.opencontainers.image.revision"}}'
        [ "$(docker image inspect --format "$format" "$image")" = "$revision" ] || fail 'Conferência das imagens da revisão falhou.'
    fi
    image_id=$(docker image inspect --format '{{.Id}}' "$image") || fail "Imagem de $service indisponível localmente."
    container=$(sh "$here/compose.sh" "$config" ps --all --quiet "$service")
    if [ -n "$container" ]; then
        [ "$(docker inspect --format '{{.Image}}' "$container")" = "$image_id" ] || \
            fail "O contêiner existente de $service usa outra imagem. Confira a preparação da revisão do ensaio."
    fi
done

if ! getent passwd "$account" >/dev/null; then
    useradd --system --user-group --no-create-home --shell /usr/sbin/nologin "$account"
fi
[ "$(id -gn "$account")" = "$account" ] && \
    [ "$(getent passwd "$account" | cut -d: -f7)" = /usr/sbin/nologin ] || fail 'Conta dedicada inválida.'

chgrp "$account" "$work" "$work/config" "$config" "$work/config/api.env" "$work/config/postgres-password"
chmod 0750 "$work" "$work/config"
chmod 0640 "$config" "$work/config/api.env" "$work/config/postgres-password"

for directory in "$work/releases" "$release" "$release/deploy" "$deployment" "$deployment/ensaio-585"; do
    [ ! -L "$directory" ] || fail 'O caminho de releases contém link inesperado.'
    install -d -o root -g "$account" -m 0750 "$directory"
    chgrp "$account" "$directory"
    chmod 0750 "$directory"
done
install -o root -g "$account" -m 0640 "$here/../compose.yaml" "$deployment/compose.yaml"
install -o root -g "$account" -m 0640 "$here/compose.yaml" "$deployment/ensaio-585/compose.yaml"
install -o root -g "$account" -m 0750 "$here/compose.sh" "$deployment/ensaio-585/compose.sh"
ln -sfnT -- "releases/$revision" "$work/current"

systemd-analyze verify "$here/$name"
install -o root -g root -m 0644 "$here/$name" "$unit"
systemctl daemon-reload
systemctl enable --now "$name"
systemctl is-enabled "$name"
systemctl is-active "$name"
