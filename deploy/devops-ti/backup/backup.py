#!/usr/bin/env python3
"""Capture, receive and verify a #578 backup without exposing private records."""

import argparse
from contextlib import contextmanager
import datetime as dt
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shlex
import shutil
import signal
import stat
import subprocess
import sys
import tarfile
import tempfile
import uuid

if os.name != "nt":
    import fcntl


TASK = 578
MAX_BYTES = 100 * 1024**3
AGE_HEADER = b"age-encryption.org/v1\n"
PNG_HEADER = b"\x89PNG\r\n\x1a\n"
NAME = re.compile(r"[a-z_][a-z0-9_]{0,62}")
ALIAS = re.compile(r"[A-Za-z0-9][A-Za-z0-9_-]{0,62}")
HASH = re.compile(r"[0-9a-f]{64}")
IDENTIFIER = re.compile(r"gensw-578-[0-9]{8}")
IMAGE = re.compile(r"[0-9a-f]{32}\.png")
PRIVATE_FILE = re.compile(r"[A-Za-z0-9_.-]{1,200}")
MIGRATION = re.compile(r"[0-9]{14}_[A-Za-z0-9]+")
ROLES = {"Runtime": "_rt", "Fence": "_fence", "Migrator": "_owner"}
VOLUME_MARKER = ".gensw-volume-id"
PILOT_MIGRATION = "20261207222117_PilotAccountLicense"
PLATFORM_MIGRATION = "20261217234338_PlatformAdministration"
COMPATIBILITY, PILOT = 1, 2
MAX_REVISION = 2**63 - 1
LICENSE_FIELDS = {"cohort", "catalogRevision", "revision", "animalsGranted"}


class Rejected(Exception):
    """A sanitized failure reason safe for systemd and operator reports."""


def require(condition, reason):
    if not condition:
        raise Rejected(reason)


def timestamp():
    return dt.datetime.now(dt.timezone.utc).isoformat()


def valid(pattern, value, reason):
    require(isinstance(value, str) and pattern.fullmatch(value), reason)
    return value


def guid(value):
    result = uuid.UUID(value)
    require(result.int != 0 and str(result) == value, "invalid_identity")
    return value


def file_info(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024**2), b""):
            digest.update(block)
    return {"bytes": path.stat().st_size, "sha256": digest.hexdigest()}


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path, data):
    with path.open("x", encoding="utf-8") as stream:
        json.dump(data, stream, sort_keys=True, separators=(",", ":"))
        stream.write("\n")
        stream.flush()
        os.fsync(stream.fileno())


def check_path(value, *, directory=False, private=False):
    path = Path(value)
    require(path.is_absolute() and path.resolve(strict=True) == path and
            not {".gensw", "wwwroot"}.intersection(part.lower() for part in path.parts), "unsafe_path")
    info = path.lstat()
    require((stat.S_ISDIR if directory else stat.S_ISREG)(info.st_mode), "unsafe_path_type")
    if private:
        require(info.st_uid == os.getuid() and stat.S_IMODE(info.st_mode) == (0o700 if directory else 0o600),
                "unsafe_private_permissions")
    return path


def disjoint(*paths):
    for index, path in enumerate(paths):
        for other in paths[index + 1:]:
            require(path != other and path not in other.parents and other not in path.parents,
                    "overlapping_roots")


def settings(path, path_check=check_path):
    config = read_json(path_check(path, private=True))
    require(config["environment"] in {"synthetic", "operational"}, "invalid_environment")
    require(config["environment"] != "operational" or config.get("operationalApproved") is True,
            "operational_approval_required")
    valid(ALIAS, config["sourceAlias"], "invalid_source_alias")
    return config


def command(argv, reason, *, timeout=90, env=None, source=None):
    try:
        with subprocess.Popen(argv, stdin=source if source else subprocess.DEVNULL, stdout=subprocess.PIPE,
                              stderr=subprocess.DEVNULL, env=env) as process:
            try:
                output, _ = process.communicate(timeout=timeout)
            except BaseException:
                process.kill()
                process.wait()
                raise
            require(process.returncode == 0, reason)
            return output
    except (OSError, subprocess.SubprocessError):
        raise Rejected(reason) from None


def configured_command(argv):
    require(isinstance(argv, list) and argv and all(isinstance(arg, str) and arg for arg in argv)
            and Path(argv[0]).is_absolute(), "invalid_configured_command")
    return argv


@contextmanager
def exclusive(root, name):
    with os.fdopen(os.open(root / name, os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600), "r+") as lock:
        info = os.fstat(lock.fileno())
        require(stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid()
                and stat.S_IMODE(info.st_mode) == 0o600, "unsafe_lock")
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise Rejected("backup_already_running") from None
        yield


def fsync_directory(path):
    fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


DATABASES = """
SELECT COALESCE(jsonb_object_agg(d.datname, jsonb_build_object(
    'name', d.datname, 'owner', pg_get_userbyid(d.datdba),
    'comment', shobj_description(d.oid, 'pg_database'), 'allowConnections', d.datallowconn,
    'acl', (SELECT jsonb_agg(jsonb_build_object('grantee',
                 CASE WHEN x.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(x.grantee) END,
                 'grantor', pg_get_userbyid(x.grantor), 'privilege', x.privilege_type, 'grantable', x.is_grantable)
            ORDER BY x.grantee, x.grantor, x.privilege_type)
            FROM aclexplode(COALESCE(d.datacl, acldefault('d', d.datdba))) x))), '{}'::jsonb)
FROM pg_database d WHERE NOT d.datistemplate
"""

ACCOUNTS = """
SELECT COALESCE(jsonb_agg(jsonb_build_object(
    'accountId', a."Id", 'subjectId', a."SubjectId", 'bindingId', b."Id",
    'bindingRevision', b."Revision", 'accessGeneration', a."AccessGeneration",
    'accountState', a."State", 'confirmed', a."Confirmed", 'published', b."Published",
    'ready', b."Ready", 'inMaintenance', b."InMaintenance", 'erpActorId', b."ErpActorId",
    'databaseId', b."DatabaseId", 'volumeId', b."VolumeId", 'reference', b."DatabaseName",
    'volumeRef', b."VolumeRef", 'dbRef', b."DatabaseSecretRef", 'maintenanceRef', b."MaintenanceSecretRef",
    'expectedMigration', b."ExpectedMigration", 'verifiedMigration', b."VerifiedMigration",
    'reservation', CASE WHEN e."Id" IS NOT NULL THEN jsonb_build_object(
        'id', e."Id", 'stage', e."ProvisioningStage", 'attempts', e."ProvisioningAttempts",
        'retryAtUtc', e."RetryAtUtc") ELSE NULL END)
    ORDER BY a."Id", b."Id"), '[]'::jsonb)
FROM public."CatalogAccounts" a JOIN public."CatalogBindings" b ON b."AccountId" = a."Id"
LEFT JOIN public."CatalogEnrollments" e ON e."AccountId" = a."Id" AND e."BindingId" = b."Id"
"""

# Fingerprint the archived rows, including their original operator IDs. Epoch avoids
# differences in how the source and destination format timestamptz as JSON.
LICENSES = """
SELECT COALESCE(jsonb_object_agg(account."Id", jsonb_build_object(
    'cohort', account."LicenseCohort", 'catalogRevision', account."LicenseCatalogRevision",
    'revision', account."LicenseRevision", 'animalsGranted', account."AnimalsGranted",
    'auditCount', audit_count, 'auditSha256', audit_hash)), '{}'::jsonb)
FROM public."CatalogAccounts" account
CROSS JOIN LATERAL (
    SELECT count(*) AS audit_count, encode(sha256(convert_to(COALESCE(jsonb_agg(
        (to_jsonb(audit) - 'OccurredAtUtc') ||
        jsonb_build_object('OccurredAtUtc', extract(epoch FROM audit."OccurredAtUtc"))
        ORDER BY audit."Id"), '[]'::jsonb)::text, 'UTF8')), 'hex') AS audit_hash
    FROM public."CatalogLicenseAudits" audit WHERE audit."AccountId" = account."Id"
) history
"""


PLATFORM_AUDIT = """
SELECT jsonb_build_object('auditCount', count(*), 'auditSha256',
    encode(sha256(convert_to(COALESCE(jsonb_agg(
        (to_jsonb(audit) - 'OccurredAtUtc') ||
        jsonb_build_object('OccurredAtUtc', extract(epoch FROM audit."OccurredAtUtc"))
        ORDER BY audit."Id"), '[]'::jsonb)::text, 'UTF8')), 'hex'))
FROM public."CatalogPlatformAudits" audit
"""


def valid_audit(record):
    return (isinstance(record, dict) and set(record) == {"auditCount", "auditSha256"}
            and type(record["auditCount"]) is int and record["auditCount"] >= 0
            and isinstance(record["auditSha256"], str) and HASH.fullmatch(record["auditSha256"]) is not None)


def verify_platform_inventory(catalog, version):
    if PLATFORM_MIGRATION in catalog["migrations"]:
        require(version == 3 and PILOT_MIGRATION in catalog["migrations"]
                and valid_audit(catalog.get("platformAudit")), "missing_platform_audit")
    else:
        require(version < 3 and "platformAudit" not in catalog, "unexpected_platform_audit")


def valid_license(license):
    return (isinstance(license, dict) and set(license) == LICENSE_FIELDS
            and type(license["cohort"]) is int and license["cohort"] in (COMPATIBILITY, PILOT)
            and type(license["catalogRevision"]) is int and license["catalogRevision"] == 1
            and type(license["revision"]) is int and 0 < license["revision"] <= MAX_REVISION
            and type(license["animalsGranted"]) is bool
            and (license["cohort"] == PILOT or not license["animalsGranted"]))


def license_state(record):
    return {key: record[key] for key in LICENSE_FIELDS if key in record}


def verify_license_inventory(licenses, catalog_migrations, accounts):
    if PILOT_MIGRATION not in catalog_migrations:
        require(licenses is None, "unexpected_license_inventory")
        return
    require(isinstance(licenses, dict) and {row["accountId"] for row in accounts} <= licenses.keys(),
            "missing_license_inventory")
    for account_id, record in licenses.items():
        guid(account_id)
        require(isinstance(record, dict) and set(record) == LICENSE_FIELDS | {"auditCount", "auditSha256"}
                and valid_license(license_state(record))
                and type(record["auditCount"]) is int and record["auditCount"] >= 0,
                "invalid_license_inventory")
        valid(HASH, record["auditSha256"], "invalid_license_audit_fingerprint")


PG_IDENTITY = """
SELECT jsonb_build_object(
    'database', current_database(), 'cluster', current_setting('cluster_name'),
    'version', current_setting('server_version'), 'versionNum', current_setting('server_version_num')::int,
    'user', session_user, 'readOnly', current_setting('transaction_read_only') = 'on',
    'restricted', current_user = session_user AND EXISTS (
        SELECT FROM pg_roles r WHERE r.rolname = session_user AND r.rolcanlogin AND
        NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls OR r.rolinherit)
        AND NOT EXISTS (SELECT FROM pg_auth_members WHERE member = r.oid)),
    'canWrite', has_database_privilege(current_database(), 'CREATE,TEMP') OR EXISTS (
        SELECT FROM pg_namespace n WHERE n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
          AND has_schema_privilege(n.oid, 'CREATE')) OR EXISTS (
        SELECT FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
          AND ((c.relkind IN ('r', 'p', 'v', 'm', 'f') AND
                (has_table_privilege(c.oid, 'INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER')
                 OR has_any_column_privilege(c.oid, 'INSERT,UPDATE,REFERENCES')))
            OR (c.relkind = 'S' AND has_sequence_privilege(c.oid, 'USAGE,UPDATE')))))
"""

MANAGED_ROLES = """
SELECT COALESCE(jsonb_object_agg(r.rolname, jsonb_build_object(
    'marker', shobj_description(r.oid, 'pg_authid'),
    'restricted', r.rolcanlogin AND NOT (
        r.rolsuper OR r.rolinherit OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls)
        AND NOT EXISTS (SELECT FROM pg_auth_members WHERE member = r.oid))), '{}'::jsonb)
FROM pg_roles r WHERE r.rolname ~ '^gensw582_[0-9a-f]{32}_(rt|fence|owner)$'
"""

FENCE = """
SELECT COALESCE((SELECT jsonb_build_object(
    'databaseId', database_id, 'accountId', account_id, 'bindingId', binding_id,
    'bindingRevision', binding_revision, 'accessGeneration', generation, 'enabled', enabled)
FROM gensw_scope.destination), 'null'::jsonb)
"""

IMAGES = """
SELECT COALESCE(jsonb_agg(jsonb_build_object('id', id, 'table', source, 'original', original, 'thumbnail', thumbnail,
    'active', active, 'originalBytes', bytes, 'mime', mime) ORDER BY source, id), '[]'::jsonb)
FROM (SELECT "Id" id, 'ImagensAnimal' source, "ArquivoKey" original, "MiniaturaKey" thumbnail,
             "Ativa" active, "TamanhoBytes" bytes, "Mime" mime FROM public."ImagensAnimal"
      UNION ALL
      SELECT "Id", 'ImagensVariedade', "ArquivoKey", "MiniaturaKey", "Ativa", "TamanhoBytes", "Mime"
      FROM public."ImagensVariedade") images
"""


class Postgres:
    def __init__(self, config):
        self.service = valid(NAME, config["pgService"], "invalid_pg_service")
        self.role = valid(NAME, config["backupRole"], "invalid_pg_role")
        self.cluster = valid(ALIAS, config["clusterName"], "invalid_cluster")
        self.catalog = valid(NAME, config["catalogDatabase"], "invalid_catalog_database")
        require(not self.catalog.startswith("gensw582_"), "invalid_catalog_database")
        self.env = {name: value for name, value in os.environ.items() if not name.startswith("PG")}
        self.env.update(PGSERVICEFILE=str(check_path(config["pgServiceFile"], private=True)),
                        PGPASSFILE=str(check_path(config["pgPassFile"], private=True)), PGCLIENTENCODING="UTF8")

    def connection(self, database):
        name = valid(NAME, database, "invalid_database_name")
        return (f"service={self.service} dbname={name} user={self.role} connect_timeout=5 "
                "options='-c default_transaction_read_only=on -c search_path=pg_catalog -c timezone=UTC'")

    def query(self, database, sql):
        return json.loads(command(["psql", "-X", "-qAtw", "--set=ON_ERROR_STOP=1",
                                   "--dbname", self.connection(database), "--command", sql],
                                  "postgres_query_failed", env=self.env))

    def identity(self, database):
        details = self.query(database, PG_IDENTITY)
        require(details["database"] == database and details["cluster"] == self.cluster
                and details["user"] == self.role and details["versionNum"] >= 160000,
                "unexpected_postgres_identity")
        require(details["readOnly"] and details["restricted"] and not details["canWrite"], "backup_role_not_read_only")
        return details

    def no_writers(self):
        require(self.query(self.catalog, f"""
            SELECT to_json(NOT EXISTS (SELECT FROM pg_stat_activity
              WHERE (datname = '{self.catalog}' OR datname ~ '^gensw582_[0-9a-f]{{32}}$')
                AND backend_type NOT IN ('autovacuum worker', 'parallel worker', 'client backend')
              UNION ALL SELECT FROM pg_stat_activity
              WHERE (datname = '{self.catalog}' OR datname ~ '^gensw582_[0-9a-f]{{32}}$')
                AND backend_type = 'client backend' AND usename IS DISTINCT FROM session_user))
            """) is True, "write_sessions_present")

    def migrations(self, database):
        history_exists = self.query(database, """SELECT to_json(to_regclass('public."__EFMigrationsHistory"') IS NOT NULL)""")
        if not history_exists:
            return []
        return self.query(database, """SELECT COALESCE(json_agg("MigrationId" ORDER BY "MigrationId"), '[]')
                                    FROM public."__EFMigrationsHistory" """)

    def dump(self, database, target):
        command(["pg_dump", "--no-password", "--format=custom", "--lock-wait-timeout=5000",
                 "--file", str(target), "--dbname", self.connection(database)],
                "postgres_dump_failed", env=self.env, timeout=60 * 60)
        command(["pg_restore", "--list", str(target)], "postgres_archive_invalid")


def expected_history(values):
    require(isinstance(values, list) and values and values == sorted(set(values)), "invalid_migration_config")
    for value in values:
        valid(MIGRATION, value, "invalid_migration_config")
    return values


def copy_private(source, target):
    check_path(source)
    target.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    with source.open("rb") as original, target.open("xb") as copy:
        shutil.copyfileobj(original, copy, length=1024**2)


def present(path):
    return path.exists() or path.is_symlink()


def database_meta(account, source, pg, stage, erp_migrations):
    if source is None:
        return None
    database = account["reference"]
    require(source["owner"] == database + ROLES["Migrator"], "database_owner_mismatch")
    result = {**source, "dump": None, "migrations": [], "fence": None, "actor": None, "images": []}
    if not source["allowConnections"]:
        require(not account["published"] and account["accountState"] == 1 and source["comment"] is None
                and account["reservation"] and account["reservation"]["stage"] == "reserve-database",
                "unexpected_closed_database")
        return result
    require(source["comment"] == f"gensw:582:{account['databaseId']}:{account['accountId']}:{account['bindingId']}",
            "database_marker_mismatch")
    require(all(grant["grantee"] != "PUBLIC" for grant in source["acl"]), "public_access_to_managed_database")
    pg.identity(database)
    history = pg.migrations(database)
    expected = erp_migrations[:erp_migrations.index(account["expectedMigration"]) + 1]
    require(history == expected[:len(history)], "erp_migration_mismatch")
    result["migrations"] = history
    if "20261128120000_AccountIsolation" in history:
        fence = pg.query(database, FENCE)
        if fence:
            require(all(fence[key] == account[key] for key in ("databaseId", "accountId", "bindingId", "bindingRevision"))
                    and fence["accessGeneration"] <= account["accessGeneration"], "database_fence_mismatch")
        result["fence"] = fence
    if history:
        result["actor"] = pg.query(database, f"""
            SELECT COALESCE((SELECT jsonb_build_object('id', "Id", 'pessoaId', "PessoaId", 'active', "IsActive")
            FROM public."AspNetUsers" WHERE "Id" = '{account['erpActorId']}'), 'null'::jsonb)
            """) if "20260828000328_AddPessoaMasterData" in history else None
    if "20261002133151_AddAnimalWeightsAndImages" in history:
        result["images"] = pg.query(database, IMAGES)
    if account["published"] or account["ready"]:
        require(history == expected and result["fence"] and result["actor"] and
                account["verifiedMigration"] == account["expectedMigration"], "published_account_incomplete")
    if account["accountState"] == 2 and not account["inMaintenance"]:
        require(result["fence"] and result["fence"]["enabled"] and
                result["fence"]["accessGeneration"] == account["accessGeneration"], "active_fence_mismatch")
    if account["accountState"] == 4:
        require(result["fence"] and not result["fence"]["enabled"] and
                result["fence"]["accessGeneration"] == account["accessGeneration"], "inactive_fence_mismatch")
    result["dump"] = f"accounts/{account['bindingId']}/database.dump"
    target = stage / result["dump"]
    target.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    pg.dump(database, target)
    return result


def capture_volume(account, volumes, stage, legacy_originals=None):
    source = volumes / account["reference"]
    references = account["database"]["images"] if account["database"] else []
    if not present(source):
        require(not (account["published"] or account["ready"] or references), "missing_required_volume")
        return None
    check_path(source, directory=True)
    marker = check_path(source / VOLUME_MARKER)
    require(36 <= marker.stat().st_size <= 40 and marker.read_text(encoding="utf-8").strip() == account["volumeId"],
            "volume_marker_mismatch")
    path = f"accounts/{account['bindingId']}/images"
    for entry in source.iterdir():
        require(entry.name == VOLUME_MARKER or IMAGE.fullmatch(entry.name.removesuffix(".tmp")), "unexpected_volume_file")
        copy_private(entry, stage / path / entry.name)
    for image in references:
        guid(image["id"])
        require(image["mime"] == "image/png" and image["original"] != image["thumbnail"], "image_metadata_invalid")
        for key in (image["original"], image["thumbnail"]):
            file = stage / path / valid(IMAGE, key, "invalid_image_key")
            require(file.is_file(), "image_derivative_missing")
            with file.open("rb") as data:
                require(data.read(8) == PNG_HEADER, "image_derivative_invalid")
        original = stage / path / image["original"]
        actual_bytes = original.stat().st_size
        if actual_bytes != image["originalBytes"]:
            # The application records the combined size of both PNG derivatives.
            thumbnail_bytes = (stage / path / image["thumbnail"]).stat().st_size
            if actual_bytes + thumbnail_bytes != image["originalBytes"]:
                verified = (legacy_originals or {}).get(account["bindingId"], {}).get(image["original"])
                require(verified == {"declaredBytes": image["originalBytes"], "sha256": file_info(original)["sha256"]},
                        "image_length_mismatch")
            image["archivedOriginalBytes"] = actual_bytes
    return {"id": account["volumeId"], "path": path}


def capture_roles(account, roles, secrets, stage):
    result = {}
    for role, suffix in ROLES.items():
        name = account["reference"] + suffix
        marker = f"gensw:582:{account['databaseId']}:{role}"
        state = roles.get(name)
        source = secrets / f"{name}.protected"
        if state:
            require(state["restricted"] and state["marker"] == marker and present(source), "managed_role_mismatch")
        if account["database"]:
            require(state is not None, "missing_managed_role")
        credential = None
        if present(source):
            require(0 < check_path(source).stat().st_size <= 4096, "invalid_managed_credential")
            credential = f"custody/managed/{source.name}"
            copy_private(source, stage / credential)
        result[role] = {"name": name, "exists": state is not None, "marker": marker if state else None,
                        "credential": credential}
    return result


def capture_point(config, stage, backup_id, window, volumes, secrets, keys):
    pg = Postgres(config)
    catalog_migrations = expected_history(config["catalogMigrations"])
    erp_migrations = expected_history(config["erpMigrations"])
    server = pg.identity(pg.catalog)
    pg.no_writers()
    captured = timestamp()
    databases = pg.query(pg.catalog, DATABASES)
    catalog = databases[pg.catalog]
    require(catalog["owner"] != pg.role and catalog["allowConnections"], "unexpected_catalog_properties")
    require(pg.migrations(pg.catalog) == catalog_migrations, "catalog_migration_mismatch")
    catalog.update(dump="catalog.dump", migrations=catalog_migrations)
    pg.dump(pg.catalog, stage / catalog["dump"])
    accounts = pg.query(pg.catalog, ACCOUNTS)
    catalog["licenses"] = pg.query(pg.catalog, LICENSES) if PILOT_MIGRATION in catalog_migrations else None
    verify_license_inventory(catalog["licenses"], catalog_migrations, accounts)
    version = 2
    if PLATFORM_MIGRATION in catalog_migrations:
        version = 3
        catalog["platformAudit"] = pg.query(pg.catalog, PLATFORM_AUDIT)
    verify_platform_inventory(catalog, version)
    roles = pg.query(pg.catalog, MANAGED_ROLES)
    for account in accounts:
        for key in ("accountId", "subjectId", "bindingId", "erpActorId", "databaseId", "volumeId"):
            guid(account[key])
        reference = "gensw582_" + account["bindingId"].replace("-", "")
        require(all(account[key] == reference for key in ("reference", "dbRef", "maintenanceRef", "volumeRef"))
                and account["expectedMigration"] in erp_migrations, "unapproved_binding")
        for key in ("dbRef", "maintenanceRef", "volumeRef"):
            del account[key]
        account["database"] = database_meta(account, databases.get(reference), pg, stage, erp_migrations)
        require(account["database"] is not None or
                (not account["published"] and not account["ready"] and account["reservation"]), "missing_required_database")
        account["volume"] = capture_volume(account, volumes, stage, config.get("legacyOriginals"))
        account["roles"] = capture_roles(account, roles, secrets, stage)
    require({name for name in databases if re.fullmatch(r"gensw582_[0-9a-f]{32}", name)} <=
            {account["reference"] for account in accounts}, "untracked_managed_database")
    key_paths = sorted(keys.iterdir())
    require(key_paths, "missing_key_ring")
    for entry in key_paths:
        valid(PRIVATE_FILE, entry.name, "invalid_key_filename")
        copy_private(entry, stage / "custody" / "key-ring" / entry.name)
    pg.no_writers()
    return {"formatVersion": version, "backupId": backup_id, "window": window, "environment": config["environment"],
            "sourceAlias": config["sourceAlias"], "revision": config["revision"], "applicationVersion": config["applicationVersion"],
            "capturedAtUtc": captured, "clusterName": pg.cluster, "serverVersion": server["version"],
            "serverVersionNum": server["versionNum"], "backupRole": pg.role,
            "catalog": catalog, "accounts": accounts}


def package(stage, manifest, archive):
    paths = {path.relative_to(stage).as_posix(): path for path in sorted(stage.rglob("*")) if path.is_file()}
    manifest["files"] = {name: file_info(path) for name, path in paths.items()}
    write_json(stage / "manifest.json", manifest)
    with tarfile.open(archive, "x:", format=tarfile.PAX_FORMAT) as bundle:
        bundle.add(stage / "manifest.json", arcname="manifest.json", recursive=False)
        for name, path in paths.items():
            bundle.add(path, arcname=name, recursive=False)


def verify_inventory(stage, manifest, files):
    require(type(manifest["formatVersion"]) is int and manifest["formatVersion"] in (1, 2, 3)
            and type(manifest["serverVersionNum"]) is int
            and manifest["serverVersionNum"] >= 160000 and set(manifest["files"]) == files - {"manifest.json"},
            "manifest_inventory_mismatch")
    for name, expected in manifest["files"].items():
        require(file_info(stage / name) == expected, "manifest_checksum_mismatch")
    require(manifest["backupId"] == window_id(manifest["window"]), "manifest_window_mismatch")
    require(manifest["catalog"]["dump"] == "catalog.dump" and "catalog.dump" in files, "missing_catalog_dump")
    require(any(name.startswith("custody/key-ring/") for name in files), "missing_key_ring")
    catalog = manifest["catalog"]
    verify_platform_inventory(catalog, manifest["formatVersion"])
    if manifest["formatVersion"] >= 2:
        require("licenses" in catalog, "missing_license_inventory")
        verify_license_inventory(catalog["licenses"], expected_history(catalog["migrations"]), manifest["accounts"])
    else:
        require("licenses" not in catalog, "unexpected_license_inventory")
    binding_ids = set()
    backup_paths = {"catalog.dump", "manifest.json"}
    for account in manifest["accounts"]:
        binding = guid(account["bindingId"])
        require(binding not in binding_ids, "duplicate_account_binding")
        binding_ids.add(binding)
        prefix = f"accounts/{binding}"
        if account["database"] and account["database"]["dump"]:
            dump = prefix + "/database.dump"
            require(account["database"]["dump"] == dump and dump in files, "missing_account_dump")
            backup_paths.add(dump)
        if account["volume"]:
            volume = prefix + "/images"
            marker = volume + "/" + VOLUME_MARKER
            require(account["volume"]["path"] == volume and marker in files and
                    (stage / marker).read_text(encoding="utf-8").strip() == account["volumeId"], "volume_marker_mismatch")
            for image in account["database"]["images"] if account["database"] else []:
                required_files = [volume + "/" + valid(IMAGE, image[key], "invalid_image_key")
                                  for key in ("original", "thumbnail")]
                require(set(required_files) <= files, "image_derivative_missing")
                file_bytes = manifest["files"][required_files[0]]["bytes"]
                declared = image["originalBytes"]
                archived = image.get("archivedOriginalBytes", declared)
                require(type(declared) is int and declared > 0 and type(archived) is int and archived == file_bytes
                        and ("archivedOriginalBytes" not in image or archived != declared),
                        "image_length_mismatch")
            backup_paths.update(name for name in files if name.startswith(volume + "/"))
        require(set(account["roles"]) == set(ROLES), "invalid_role_inventory")
        for role, entry in account["roles"].items():
            name = "gensw582_" + binding.replace("-", "") + ROLES[role]
            credential = "custody/managed/" + name + ".protected"
            require(entry["name"] == name and (entry["credential"] is None or
                    (entry["credential"] == credential and credential in files)), "managed_credential_mismatch")
            if entry["credential"]:
                backup_paths.add(credential)
    backup_paths.update(name for name in files if name.startswith("custody/key-ring/"))
    require(backup_paths == files, "unexpected_payload_files")


def extract_archive(archive, stage):
    limit = archive.stat().st_size
    available = shutil.disk_usage(stage).free
    require(limit <= min(MAX_BYTES, available), "insufficient_verify_space")
    files = set()
    size = 0
    with tarfile.open(archive, "r:") as bundle:
        for item in bundle:
            name = item.name
            path = PurePosixPath(name)
            require(item.isreg() and not item.sparse and path.as_posix() == name and not path.is_absolute()
                    and all(part not in {".", ".."} and PRIVATE_FILE.fullmatch(part) for part in path.parts)
                    and 1 <= len(path.parts) <= 4 and name not in files, "unsafe_archive_path")
            require(0 <= item.size and size + item.size <= limit and len(files) < 1_000_000, "invalid_member_inventory")
            parts = path.parts
            require(os.name != "nt" or not any(os.path.isreserved(part) for part in parts),
                    "unsafe_archive_path")
            in_custody = len(parts) == 3 and parts[0] == "custody" and parts[1] in {"managed", "key-ring"}
            in_account = (parts[0] == "accounts" and len(parts) in {3, 4} and
                          (parts[2:] == ("database.dump",) or
                           (len(parts) == 4 and parts[2] == "images" and
                            (parts[3] == VOLUME_MARKER or IMAGE.fullmatch(parts[3].removesuffix(".tmp"))))))
            require(name in {"manifest.json", "catalog.dump"} or in_custody or in_account, "unexpected_archive_path")
            files.add(name)
            size += item.size
            target = stage / name
            target.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            with bundle.extractfile(item) as source, target.open("xb") as output:
                shutil.copyfileobj(source, output, length=1024**2)
    require("manifest.json" in files, "missing_manifest")
    manifest = read_json(stage / "manifest.json")
    verify_inventory(stage, manifest, files)
    return manifest


@contextmanager
def verified_bundle(payload, identity, scratch, expected_sha256, *, path_check=check_path, age="age",
                    temporary=tempfile.TemporaryDirectory):
    """Provide a verified, temporary plaintext bundle for receiving or restore."""
    payload = path_check(payload)
    identity = path_check(identity, private=True)
    scratch = path_check(scratch, directory=True, private=True)
    expected_sha = valid(HASH, expected_sha256, "invalid_ciphertext_hash")
    require(payload.stat().st_size <= MAX_BYTES and file_info(payload)["sha256"] == expected_sha, "ciphertext_mismatch")
    with payload.open("rb") as source:
        require(source.read(len(AGE_HEADER)) == AGE_HEADER, "invalid_encrypted_envelope")
    with temporary(prefix=".verify-578-", dir=scratch) as temp:
        stage = Path(temp)
        archive = stage / "bundle.tar"
        command([age, "--decrypt", "--identity", str(identity), "--output", str(archive), str(payload)],
                "decryption_failed", timeout=60 * 60)
        extracted = stage / "contents"
        extracted.mkdir(mode=0o700)
        yield extracted, extract_archive(archive, extracted)


def window_id(window):
    date = dt.date.fromisoformat(window)
    require(date.isoformat() == window, "invalid_backup_window")
    return "gensw-578-" + date.strftime("%Y%m%d")


def destination(config, operation, backup_id, *, payload=None, info=None):
    target = configured_command(config["destinationCommand"])
    require(config["environment"] != "operational" or Path(target[0]).name == "ssh", "ssh_destination_required")
    argv = [*target, operation, "--backup-id", backup_id]
    if info:
        argv.extend(["--sha256", info["sha256"], "--bytes", str(info["bytes"])])
    result = json.loads(command(argv, "destination_" + operation + "_failed",
                                source=payload, timeout=60 * 60 if info else 30))
    return validate_destination_receipt(config, backup_id, result, info)


def validate_destination_receipt(config, backup_id, result, info=None):
    require(isinstance(result, dict) and result.get("ok") is True and result.get("backupId") == backup_id
            and result.get("sourceAlias") == config["sourceAlias"]
            and result.get("environment") == config["environment"], "unexpected_destination_receipt")
    if result.get("found") is True:
        require(result.get("transportIntegrity") is True and result.get("packageIntegrityVerified") is True
                and result.get("decryptionVerified") is True, "destination_verification_missing")
    if info:
        require(result.get("found") is True and (result.get("ciphertextSha256"), result.get("bytes")) ==
                (info["sha256"], info["bytes"]), "destination_transfer_mismatch")
    return result


def capture(args, deliver=destination):
    config = settings(args.config)
    backup_id = window_id(args.window)
    require(re.fullmatch("[0-9a-f]{40}", config["revision"]) and
            valid(ALIAS, config["applicationVersion"].replace(".", "_"), "invalid_application_version"),
            "invalid_source_revision")
    scratch = check_path(config["scratchRoot"], directory=True, private=True)
    volumes = check_path(config["volumeRoot"], directory=True)
    secrets = check_path(config["secretRoot"], directory=True)
    keys = check_path(config["keyRingRoot"], directory=True)
    disjoint(scratch, volumes, secrets, keys)
    recipients = check_path(config["recipientsFile"], private=True)
    quiesce = configured_command(config["quiesceCommand"])
    check_quiesced = configured_command(config["checkQuiescedCommand"])
    resume = configured_command(config["resumeCommand"])
    with exclusive(scratch, ".capture.lock"):
        previous = deliver(config, "lookup", backup_id)
        if previous.get("found") is True:
            return {**previous, "reused": True}
        Postgres(config).identity(config["catalogDatabase"])
        with tempfile.TemporaryDirectory(prefix=".capture-578-", dir=scratch) as temp:
            work = Path(temp)
            stage = work / "contents"
            stage.mkdir(mode=0o700)
            try:
                command(quiesce, "source_pause_failed", timeout=300)
                command(check_quiesced, "source_pause_unverified", timeout=90)
                manifest = capture_point(config, stage, backup_id, args.window, volumes, secrets, keys)
                command(check_quiesced, "source_pause_lost", timeout=90)
                manifest["captureCompletedAtUtc"] = timestamp()
            finally:
                command(resume, "source_resume_failed", timeout=300)
            archive = work / "bundle.tar"
            package(stage, manifest, archive)
            payload = work / "bundle.age"
            command(["age", "--encrypt", "--recipients-file", str(recipients), "--output", str(payload), str(archive)],
                    "encryption_failed", timeout=60 * 60)
            info = file_info(payload)
            require(0 < info["bytes"] <= MAX_BYTES, "invalid_encrypted_size")
            with payload.open("rb") as encrypted:
                return deliver(config, "receive", backup_id, payload=encrypted, info=info)


def lookup(root, config, backup_id, path_check=check_path):
    folder = root / backup_id
    base = {"task": TASK, "ok": True, "found": False, "backupId": backup_id,
            "environment": config["environment"], "sourceAlias": config["sourceAlias"]}
    if not present(folder):
        return base
    folder = path_check(folder, directory=True, private=True)
    payload = path_check(folder / "bundle.age", private=True)
    receipt = read_json(path_check(folder / "receipt.json", private=True))
    require(receipt == {**base, **receipt} and receipt.get("environment") == base["environment"]
            and receipt.get("sourceAlias") == base["sourceAlias"] and receipt.get("backupId") == backup_id
            and receipt.get("ok") is True and receipt.get("found") is True and receipt.get("transportIntegrity") is True
            and receipt.get("decryptionVerified") is True and receipt.get("packageIntegrityVerified") is True,
            "invalid_destination_receipt")
    info = file_info(payload)
    require(info == {"bytes": receipt["bytes"], "sha256": receipt["ciphertextSha256"]}, "stored_ciphertext_mismatch")
    return receipt


def receive(args):
    config = settings(args.receiver_config)
    root = check_path(config["setRoot"], directory=True, private=True)
    scratch = check_path(config["scratchRoot"], directory=True, private=True)
    identity = check_path(config["identityFile"], private=True)
    disjoint(root, scratch)
    require(root not in identity.parents and scratch not in identity.parents, "identity_in_backup_namespace")
    backup_id = valid(IDENTIFIER, args.backup_id, "invalid_backup_id")
    with exclusive(root, ".receive.lock"):
        prior = lookup(root, config, backup_id)
        if args.operation == "lookup":
            return prior
        return receive_payload(root, scratch, identity, prior, args.sha256, args.bytes, sys.stdin.buffer)


def publish_directory(incoming, folder):
    fsync_directory(incoming)
    os.rename(incoming, folder)
    fsync_directory(folder.parent)


def receive_payload(root, scratch, identity, prior, requested_hash, byte_count, stream, *,
                    expect_eof=True, path_check=check_path, age="age", publish=publish_directory,
                    temporary=tempfile.TemporaryDirectory):
    require(not prior["found"], "destination_window_exists")
    backup_id = valid(IDENTIFIER, prior["backupId"], "invalid_backup_id")
    expected = valid(HASH, requested_hash, "invalid_transfer_hash")
    require(type(byte_count) is int and 0 < byte_count <= MAX_BYTES
            and byte_count < shutil.disk_usage(root).free, "insufficient_destination_space")
    require(byte_count * 2 < shutil.disk_usage(scratch).free, "insufficient_verify_space")
    with temporary(prefix=".incoming-578-", dir=root) as dirname:
        incoming = Path(dirname)
        payload = incoming / "bundle.age"
        digest = hashlib.sha256()
        remaining = byte_count
        with payload.open("xb") as output:
            while remaining:
                chunk = stream.read(min(1024**2, remaining))
                require(chunk, "truncated_ciphertext")
                output.write(chunk)
                digest.update(chunk)
                remaining -= len(chunk)
            require((not expect_eof or not stream.read(1)) and digest.hexdigest() == expected,
                    "transfer_checksum_mismatch")
            output.flush()
            os.fsync(output.fileno())
        with verified_bundle(payload, identity, scratch, expected, path_check=path_check,
                             age=age, temporary=temporary) as (_, manifest):
            require(manifest["backupId"] == backup_id and manifest["environment"] == prior["environment"]
                    and manifest["sourceAlias"] == prior["sourceAlias"], "unexpected_backup_manifest")
            receipt = {**prior, "found": True, "capturedAtUtc": manifest["capturedAtUtc"],
                       "captureCompletedAtUtc": manifest["captureCompletedAtUtc"], "verifiedAtUtc": timestamp(),
                       "bytes": byte_count, "ciphertextSha256": expected, "transportIntegrity": True,
                       "decryptionVerified": True, "packageIntegrityVerified": True}
        write_json(incoming / "receipt.json", receipt)
        publish(incoming, root / backup_id)
    return receipt


def terminated(_signal, _frame):
    raise Rejected("backup_interrupted")


def ssh_arguments(arguments):
    if arguments[-1:] != ["ssh-receive"]:
        return arguments
    require(len(arguments) == 3 and arguments[0] == "--receiver-config", "invalid_ssh_receiver")
    remote = shlex.split(os.environ.get("SSH_ORIGINAL_COMMAND", ""))
    require(len(remote) in {3, 7} and remote[1] == "--backup-id", "invalid_ssh_request")
    valid(IDENTIFIER, remote[2], "invalid_backup_id")
    if len(remote) == 3:
        require(remote[0] == "lookup", "invalid_ssh_request")
    else:
        require(remote[0] == "receive" and remote[3] == "--sha256" and remote[5] == "--bytes",
                "invalid_ssh_request")
        valid(HASH, remote[4], "invalid_transfer_hash")
        valid(re.compile(r"[0-9]{1,15}"), remote[6], "invalid_transfer_size")
    return [*arguments[:-1], *remote]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--receiver-config")
    actions = parser.add_subparsers(dest="operation", required=True)
    make = actions.add_parser("capture")
    make.add_argument("--config", required=True)
    make.add_argument("--window", required=True)
    find = actions.add_parser("lookup")
    find.add_argument("--backup-id", required=True)
    store = actions.add_parser("receive")
    store.add_argument("--backup-id", required=True)
    store.add_argument("--sha256", required=True)
    store.add_argument("--bytes", type=int, required=True)
    os.umask(0o077)
    signal.signal(signal.SIGTERM, terminated)
    try:
        args = parser.parse_args(ssh_arguments(sys.argv[1:]))
        result = capture(args) if args.operation == "capture" else receive(args)
    except Rejected as error:
        print(json.dumps({"ok": False, "reason": str(error)}))
        return 1
    except (ValueError, KeyError, TypeError, OSError, tarfile.TarError):
        print(json.dumps({"ok": False, "reason": "private_configuration_or_integrity_failure"}))
        return 1
    print(json.dumps(result, sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
