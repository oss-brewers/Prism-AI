#!/bin/sh
# Backups and restores of a Compose deployment (WP-9.12, FR-ADM-010, NFR-AVAIL-007; docs/operate/backup-and-restore.md).
# It runs inside the deployment's containers, with the overlay compose.backup.yaml laid over the profile:
#
#   in the postgres service, as the postgres user:
#     docker compose ... exec -u postgres postgres sh /opt/prismrag/backup/prismrag-backup.sh <command>
#       enable-archiving        switch continuous archiving of the write-ahead log on (then restart the postgres service)
#       base                    take a base backup; prints its name
#       switch-wal              close the current segment of the log and wait until it is archived
#       now                     print the database's clock, a target for point-in-time recovery
#       prune <days>            remove base backups and blob snapshots older than <days> days, and the archived log
#                               no remaining base backup needs
#
#   in the backup service:
#     docker compose ... --profile backup run --rm backup <command>
#       blobs                   snapshot the blob volume; prints its name
#       keys                    copy the key-encryption key and the key rings; prints the folder
#       list                    list the backups
#       restore-database <base> [<time>] --yes
#                               replace the database with a base backup, recovered to <time> (UTC, as `now` prints it)
#                               or to the end of the archive; the postgres service must be stopped
#       restore-blobs <snapshot> --yes
#                               replace the blob volume with a snapshot; the application must be stopped
#
# Exit codes: 0 done, 1 failed, 2 wrong command line.
set -eu

BACKUPS=/var/lib/prismrag/backups
ARCHIVE=/var/lib/postgresql/archive
BLOBS=/var/lib/prismrag/blobs
PGDATA_DIR=/var/lib/postgresql/data
APP_UID=1654
POSTGRES_UID=999

fail() { echo "prismrag-backup: $*" >&2; exit 1; }
usage() { sed -n '3,25p' "$0" >&2; exit 2; }
stamp() { date -u +%Y%m%dT%H%M%SZ; }

# psql in the postgres service, over its socket, as the owner of the database.
local_sql() { psql -X -v ON_ERROR_STOP=1 -qAt -U "${POSTGRES_USER:-prism_rag_owner}" -d "${POSTGRES_DB:-prismrag}" "$@"; }

# psql in the backup service, over the network, with the password of the secret.
remote_sql() {
  umask 077
  printf '%s:5432:%s:%s:%s\n' "${PGHOST:-postgres}" "${PGDATABASE:-prismrag}" "${PGUSER:-prism_rag_owner}" "$(cat /run/secrets/postgres_password)" > /tmp/pgpass
  PGPASSFILE=/tmp/pgpass psql -X -v ON_ERROR_STOP=1 -qAt "$@"
}

confirmed() { [ "${1:-}" = "--yes" ] || fail "$command replaces what is there; add --yes to confirm."; }

command=${1:-}
[ -n "$command" ] || usage
shift

case "$command" in
  enable-archiving)
    local_sql <<'SQL'
ALTER SYSTEM SET wal_level = 'replica';
ALTER SYSTEM SET archive_mode = 'on';
ALTER SYSTEM SET archive_command = 'test ! -f /var/lib/postgresql/archive/%f && cp %p /var/lib/postgresql/archive/%f';
ALTER SYSTEM SET archive_timeout = '300';
SQL
    echo "Archiving is configured. Restart the postgres service for it to take effect."
    ;;

  base)
    name=$(stamp)
    mkdir -p "$BACKUPS/base"
    pg_basebackup -U "${POSTGRES_USER:-prism_rag_owner}" -D "$BACKUPS/base/$name" -Ft -z -X fetch --checkpoint=fast --label "prismrag $name"
    echo "$name"
    ;;

  switch-wal)
    [ "$(local_sql -c "SHOW archive_mode")" = "on" ] || fail "archiving is off: run enable-archiving and restart the postgres service."
    segment=$(local_sql -c "SELECT pg_walfile_name(pg_switch_wal())")
    waited=0
    until [ -f "$ARCHIVE/$segment" ] || [ "$(local_sql -c "SELECT coalesce(last_archived_wal, '') >= '$segment' FROM pg_stat_archiver")" = "t" ]; do
      [ "$waited" -lt 120 ] || fail "the segment $segment was not archived within 120 seconds; see the server's log."
      sleep 1
      waited=$((waited + 1))
    done
    echo "$segment"
    ;;

  now)
    local_sql -c "SELECT to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') || '+00'"
    ;;

  prune)
    days=${1:-}
    case "$days" in '' | *[!0-9]*) usage ;; esac
    find "$BACKUPS/base" -mindepth 1 -maxdepth 1 -type d -mtime "+$days" -exec rm -rf {} + 2>/dev/null || true
    find "$BACKUPS/blobs" -mindepth 1 -maxdepth 1 -type f -mtime "+$days" -delete 2>/dev/null || true
    oldest=$(ls -1 "$BACKUPS/base" 2>/dev/null | sort | head -n 1)
    [ -n "$oldest" ] || fail "no base backup is left; the archived log is kept."
    # The first segment the oldest base backup needs is named in its backup label, inside its archive.
    label=$(tar -xzOf "$BACKUPS/base/$oldest/base.tar.gz" backup_label | sed -n 's/^START WAL LOCATION: .*(file \([0-9A-F]*\)).*/\1/p')
    [ -n "$label" ] || fail "the backup label of $oldest names no start segment."
    pg_archivecleanup "$ARCHIVE" "$label"
    echo "Kept the base backups from $oldest and the archived log from $label."
    ;;

  blobs)
    name=$(stamp)
    mkdir -p "$BACKUPS/blobs"
    tar -czf "$BACKUPS/blobs/$name.tar.gz" -C "$BLOBS" .
    echo "$name"
    ;;

  keys)
    name=$(stamp)
    umask 077
    mkdir -p "$BACKUPS/keys/$name"
    cp /run/secrets/key_encryption_key "$BACKUPS/keys/$name/key_encryption_key"
    remote_sql -c "\\copy data_protection_keys TO '$BACKUPS/keys/$name/data_protection_keys.csv' WITH (FORMAT csv, HEADER)"
    remote_sql -c "\\copy host_data_protection_keys TO '$BACKUPS/keys/$name/host_data_protection_keys.csv' WITH (FORMAT csv, HEADER)"
    echo "Move this folder to a separate, secure place and delete it here: it decrypts every stored secret."
    echo "$BACKUPS/keys/$name"
    ;;

  list)
    echo "Base backups:"; ls -1 "$BACKUPS/base" 2>/dev/null | sed 's/^/  /' || true
    echo "Blob snapshots:"; ls -1 "$BACKUPS/blobs" 2>/dev/null | sed 's/\.tar\.gz$//; s/^/  /' || true
    echo "Key copies:"; ls -1 "$BACKUPS/keys" 2>/dev/null | sed 's/^/  /' || true
    echo "Archived log:"; ls -1 "$ARCHIVE" 2>/dev/null | grep -v '\.history$' | sed -n '1s/^/  from /p; $s/^/  to   /p' || true
    ;;

  restore-database)
    base=${1:-}
    [ -n "$base" ] || usage
    shift
    target=""
    if [ "${1:-}" != "--yes" ] && [ -n "${1:-}" ]; then target=$1; shift; fi
    confirmed "${1:-}"
    archive="$BACKUPS/base/$base/base.tar.gz"
    [ -f "$archive" ] || fail "there is no base backup $base; run list."
    [ ! -f "$PGDATA_DIR/postmaster.pid" ] || fail "PostgreSQL is running, or did not stop cleanly: stop the postgres service first."
    find "$PGDATA_DIR" -mindepth 1 -delete
    tar -xzf "$archive" -C "$PGDATA_DIR"
    sed -i '/^restore_command\|^recovery_target/d' "$PGDATA_DIR/postgresql.auto.conf"
    {
      echo "restore_command = 'cp $ARCHIVE/%f %p'"
      echo "recovery_target_action = 'promote'"
      if [ -n "$target" ]; then echo "recovery_target_time = '$target'"; fi
    } >> "$PGDATA_DIR/postgresql.auto.conf"
    touch "$PGDATA_DIR/recovery.signal"
    chown -R "$POSTGRES_UID:$POSTGRES_UID" "$PGDATA_DIR"
    chmod 700 "$PGDATA_DIR"
    echo "The database will recover from $base to ${target:-the end of the archived log} when the postgres service starts."
    ;;

  restore-blobs)
    snapshot=${1:-}
    [ -n "$snapshot" ] || usage
    shift
    confirmed "${1:-}"
    archive="$BACKUPS/blobs/$snapshot.tar.gz"
    [ -f "$archive" ] || fail "there is no blob snapshot $snapshot; run list."
    find "$BLOBS" -mindepth 1 -delete
    tar -xzf "$archive" -C "$BLOBS"
    chown -R "$APP_UID:$APP_UID" "$BLOBS"
    echo "The blobs are those of $snapshot."
    ;;

  *)
    usage
    ;;
esac
