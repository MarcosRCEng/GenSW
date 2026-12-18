#!/usr/bin/env python3
"""Restore an authenticated GenSW backup to a dedicated, offline cluster."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import sys
from uuid import UUID

from backup import (COMPATIBILITY, LICENSES, MAX_REVISION, PILOT, PILOT_MIGRATION, PLATFORM_AUDIT,
                    PLATFORM_MIGRATION, Rejected, exclusive, license_state, valid_audit, valid_license,
                    verified_bundle, verify_license_inventory)

if os.name == "nt":
    from pull import temporary_windows_directory, windows_lock, windows_path


class RecoveryError(Exception):
    pass


ROLE_SUFFIXES = {"Runtime": "_rt", "Fence": "_fence", "Migrator": "_owner"}
PENDING, ACTIVE, DEACTIVATING, INACTIVE = range(1, 5)
AUDIT_ATTRIBUTION_MIGRATION = "20261208223105_RetainLicenseAuditAttribution"
PLATFORM_ROLES = {"PlatformAccountManager", "PlatformOperator", "PlatformLicenseGrant",
                  "PlatformLicenseRevoke", "PlatformInvitationIssuer", "PlatformDiagnosticsReader",
                  "PlatformPasswordResetIssuer", "PlatformAccountDeactivator"}
EMPTY_AUDIT = {"auditCount": 0, "auditSha256": hashlib.sha256(b"[]").hexdigest()}
ASSIGNMENTS = """
SELECT COALESCE(jsonb_agg(jsonb_build_array(ur."UserId", r."Name",
    u."IsActive" AND r."NormalizedName" = upper(r."Name" COLLATE "C"), a."Id")), '[]'::jsonb)
FROM public."CatalogUserRoles" ur JOIN public."CatalogUsers" u ON u."Id" = ur."UserId"
JOIN public."CatalogRoles" r ON r."Id" = ur."RoleId"
LEFT JOIN public."CatalogAccounts" a ON a."SubjectId" = u."Id"
"""


def require(condition, reason):
    if not condition:
        raise RecoveryError(reason)


def identifier(value):
    require(isinstance(value, str) and re.fullmatch(r"[A-Za-z_][A-Za-z0-9_$-]{0,62}", value),
            "unexpected PostgreSQL identifier")
    return '"' + value + '"'


def literal(value):
    require(isinstance(value, str) and "\0" not in value, "unexpected PostgreSQL value")
    return "'" + value.replace("'", "''") + "'"


def uuid(value):
    require(isinstance(value, str), "invalid manifest identity")
    try:
        parsed = UUID(value)
    except ValueError:
        raise RecoveryError("invalid manifest identity") from None
    require(parsed.int > 0 and str(parsed) == value, "noncanonical manifest identity")
    return literal(value) + "::uuid"


def private_path(value, directory=False, empty=False):
    path = Path(value)
    if os.name == "nt":
        path = windows_path(path, directory=directory, private=True)
    else:
        require(path.is_absolute() and path.resolve(strict=True) == path,
                "restore paths must be absolute canonical paths")
        mode = path.stat().st_mode
        right_type = stat.S_ISDIR(mode) if directory else stat.S_ISREG(mode)
        require(right_type and not mode & 0o077, "restore paths must have private permissions")
    if empty:
        require(not any(path.iterdir()), "restore resource root must start empty")
    return path


def recovery_bundle(args, config, identity, scratch):
    options = {}
    if os.name == "nt":
        age = windows_path(config["ageExecutable"])
        options = {"path_check": windows_path, "age": str(age), "temporary": temporary_windows_directory}
    return verified_bundle(Path(args.payload), identity, scratch, args.sha256, **options)


def run(arguments, *, env=None, text=None, source=None):
    result = subprocess.run(arguments, input=text, stdin=source, env=env, text=True,
                            capture_output=True, check=False)
    require(result.returncode == 0, f"{Path(arguments[0]).name} failed during recovery")
    return result.stdout.strip()


class PostgreSQL:
    def __init__(self, config):
        service_file = private_path(config["serviceFile"])
        identifier(config["service"])
        self.admin = config["adminDatabase"]
        identifier(self.admin)
        self.env = {key: value for key, value in os.environ.items() if not key.startswith("PG")}
        self.env.update(PGSERVICE=config["service"], PGSERVICEFILE=str(service_file), PGCONNECT_TIMEOUT="5",
                        PGAPPNAME="gensw-restore")

    def sql(self, commands, database=None):
        return run(["psql", "-XqAt", "--no-password", "-v", "ON_ERROR_STOP=1",
                    "--dbname", database or self.admin], env=self.env,
                   text="SET standard_conforming_strings = on;\n" + commands + "\n")

    def restore_dump(self, dump, database):
        with dump.open("rb") as source:
            run(["pg_restore", "--no-password", "--exit-on-error", "--single-transaction",
                 "--dbname", database], env=self.env, source=source)


def approval_object(pairs):
    result = dict(pairs)
    require(len(result) == len(pairs), "duplicate fields in the recovery review")
    return result


def release_plan(manifest, approvals, accounts):
    require(approvals["clusterName"] == manifest["clusterName"] and approvals["backupId"] == manifest["backupId"],
            "security review does not match the backup")
    current = approvals["accounts"]
    require(isinstance(current, dict), "invalid reviewed accounts")
    require(set(current).issubset({account["accountId"] for account in accounts}),
            "security review contains an account outside the recovery scope")
    bindings = {(row["accountId"], row["bindingId"]) for row in accounts}
    for account_id, review in current.items():
        require((account_id, review["bindingId"]) in bindings, "review binding does not match the account")
        if "license" in review:
            require(valid_license(review["license"]), "invalid current license review")
    rows = {}
    for account in accounts:
        account_id = account["accountId"]
        reviewed = current.get(account_id)
        state = account["accountState"]
        generation = account["accessGeneration"]
        require(type(state) is int and state in range(1, 5) and type(generation) is int and generation > 0,
                "invalid captured lifecycle state")
        reviewed_state = state
        allow_login = resume = False
        if reviewed:
            require(type(reviewed["state"]) is int and reviewed["state"] in range(1, 5)
                    and type(reviewed["generation"]) is int and reviewed["generation"] >= generation
                    and type(reviewed["allowLogin"]) is bool and type(reviewed["resumeReservation"]) is bool,
                    "invalid current lifecycle review")
            reviewed_state = reviewed["state"]
            generation = reviewed["generation"]
            if reviewed["bindingId"] == account["bindingId"]:
                allow_login = reviewed["allowLogin"]
                resume = reviewed["resumeReservation"]

        if state in (ACTIVE, PENDING) and reviewed_state in (DEACTIVATING, INACTIVE):
            state = reviewed_state
        if allow_login:
            require(state == reviewed_state == ACTIVE and account["published"] and account["ready"]
                    and account["confirmed"] and not account["inMaintenance"] and account["volume"]
                    and account["database"] and account["database"]["fence"]
                    and account["database"]["fence"]["enabled"] and account["database"]["actor"]
                    and account["database"]["actor"]["active"] and account["database"]["migrations"]
                    and account["expectedMigration"] == account["verifiedMigration"] == account["database"]["migrations"][-1],
                    "review would reopen an unavailable binding")
        if resume:
            require(state == reviewed_state == PENDING and generation == 1 and account["confirmed"]
                    and not account["published"] and not account["inMaintenance"] and account["reservation"]
                    and account["reservation"]["retryAtUtc"], "review would resume an invalid reservation")

        # A pending reservation must retain the original generation for the provisioner.
        # It has never been published. All other recoveries fence the captured and reviewed generations.
        next_generation = generation if state == PENDING else generation + 1
        require(next_generation <= 9223372036854775807, "no fresh recovery generation available")
        rows[account["bindingId"]] = (state, next_generation, allow_login, resume)
    return rows


def platform_roles(approvals, selected):
    roles = approvals.get("platformRoles")
    require("platformSubjects" not in approvals and isinstance(roles, dict) and not (selected and roles),
            "explicit subject and role review required, empty for single account")
    for subject, names in roles.items():
        uuid(subject)
        require(isinstance(names, list) and names and all(isinstance(name, str) for name in names)
                and len(names) == len(set(names)) and set(names) <= PLATFORM_ROLES
                and (not {"PlatformLicenseGrant", "PlatformLicenseRevoke"}.intersection(names)
                     or "PlatformAccountManager" in names), "invalid platform role review")
    return {(subject, name) for subject, names in roles.items() for name in names}


def check_assignments(assignments, approved, accounts, plans, *, reconciled=False):
    # A shared legacy identity must pass both reviews independently.
    erp = {(row["subjectId"], row["accountId"]) for row in accounts if plans[row["bindingId"]][2]}
    eligible = {(subject, name) for subject, name, active, account in assignments
                if active is True and (account is None or (subject, account) in erp)}
    require(approved <= eligible, "review would promote a user or bypass the ERP login review")
    if reconciled:
        require(len(assignments) == len(approved), "unreviewed platform assignments remain")


def reconcile_licenses(captured, approvals, accounts):
    """Decide rights independently of the published binding's login."""
    kept = {}
    compatibility = {"cohort": COMPATIBILITY, "catalogRevision": 1, "revision": 1, "animalsGranted": False}
    bindings = {(row["accountId"], row["bindingId"]) for row in accounts}
    reviews = approvals["accounts"]
    if captured is None:
        # Pre-license catalogs can only reopen independently confirmed legacy accounts.
        return None, {account_id for account_id, review in reviews.items()
                      if (account_id, review["bindingId"]) in bindings and review.get("license") == compatibility}

    for account_id, record in captured.items():
        archived = license_state(record)
        review = reviews.get(account_id)
        current = review.get("license") if review and (account_id, review["bindingId"]) in bindings else None
        if current is not None:
            require(current["cohort"] == archived["cohort"] and current["catalogRevision"] == archived["catalogRevision"]
                    and current["revision"] >= archived["revision"]
                    and (current == archived or (current["revision"] > archived["revision"]
                                                 and current["cohort"] == PILOT and not current["animalsGranted"])),
                    "current license conflicts with captured cohort, grant or revision")
            kept[account_id] = current
        elif archived["cohort"] == PILOT and archived["animalsGranted"]:
            require(archived["revision"] < MAX_REVISION, "no fresh license revision available")
            kept[account_id] = {**archived, "animalsGranted": False, "revision": archived["revision"] + 1}
        else:
            kept[account_id] = archived
    return kept, None


def audit_archive(config, approvals):
    """Read a private, independently attested suffix. Never import it as database instructions."""
    review = approvals.get("auditReview")
    require(isinstance(review, dict) and set(review) in ({"platform", "licenses"},
            {"platform", "licenses", "archiveSha256"}), "current audit review required")
    if "archiveSha256" not in review:
        require("auditArchive" not in config, "audit archive requires independent hash")
        return {"platform": [], "licenses": {}}
    raw = private_path(config["auditArchive"]).read_bytes()
    require(hashlib.sha256(raw).hexdigest() == review["archiveSha256"], "audit archive hash mismatch")
    archive = json.loads(raw, object_pairs_hook=approval_object)
    require(isinstance(archive, dict) and set(archive) == {"clusterName", "backupId", "platform", "licenses"}
            and archive["clusterName"] == approvals["clusterName"] and archive["backupId"] == approvals["backupId"]
            and isinstance(archive["platform"], list) and isinstance(archive["licenses"], dict),
            "audit archive does not match the recovery review")
    return archive


def check_continuity(pg, name, archived, current, events, source):
    require(valid_audit(current) and isinstance(events, list)
            and current["auditCount"] == archived["auditCount"] + len(events),
            "missing or incomplete audit history")
    if not events:
        require(current["auditSha256"] == archived["auditSha256"], "audit fingerprint differs")
        return
    # Use PostgreSQL's exact jsonb ordering and timestamp representation, as in the backup.
    # The only statement over the later records is a SELECT on the isolated destination.
    for event in events:
        require(isinstance(event, dict) and isinstance(event.get("OccurredAtUtc"), str)
                and event["OccurredAtUtc"].endswith(("Z", "+00:00")), "invalid audit record or missing UTC")
        uuid(event["Id"])
    payload = literal(json.dumps(events, allow_nan=False, separators=(",", ":")))
    check = pg.sql(f"""
        WITH history(event) AS (
            {source}
            UNION ALL SELECT value FROM jsonb_array_elements({payload}::jsonb)
        )
        SELECT count(*) = count(DISTINCT (event->>'Id')::uuid)
           AND count(*) = {current["auditCount"]}
           AND encode(sha256(convert_to(jsonb_agg(
               (event - 'OccurredAtUtc') || jsonb_build_object('OccurredAtUtc',
                   extract(epoch FROM (event->>'OccurredAtUtc')::timestamptz))
               ORDER BY (event->>'Id')::uuid)::text, 'UTF8')), 'hex') = {literal(current["auditSha256"])}
        FROM history;
    """, name)
    require(check == "t", "audit archive and captured events differ from independent history")


def check_platform_events(events, roles):
    for event in events:
        for field in ("ApproverId", "ExecutorId", "SubjectId", "RequestId"):
            uuid(event[field])
        require(event["Result"] in ("Applied", "Rejected", "Unchanged")
                and event["Action"] in ("initial", "set", "replace", "recover")
                and isinstance(event["AfterRoles"], str) and isinstance(event["BeforeRoles"], str)
                and re.fullmatch("[A-F0-9]{64}", event["RequestHash"]),
                "unexpected platform decision")
        if event["Result"] == "Applied":
            retained = {role for subject, role in roles if subject == event["SubjectId"]}
            require(retained <= set(event["AfterRoles"].split(",")), "platform role revoked after capture")


def check_license_events(events, account_id, captured, current):
    revision, granted = captured["revision"], captured["animalsGranted"]
    for event in sorted(events, key=lambda row: row["Revision"]):
        uuid(event["OperatorId"])
        require(all(type(event[key]) is int for key in ("CatalogRevision", "ExpectedRevision", "Revision", "Result"))
                and type(event["AnimalsRequested"]) is bool
                and event["AccountId"] == account_id and event["CatalogRevision"] == captured["catalogRevision"]
                and event["Result"] in (1, 2, 3, 4), "unexpected license decision")
        if event["Result"] == 1:
            require(captured["cohort"] == PILOT and event["ExpectedRevision"] == revision
                    and event["Revision"] == revision + 1 and event["AnimalsRequested"] != granted,
                    "discontinuous license revision history")
            revision, granted = revision + 1, not granted
    if revision != captured["revision"]:
        require(current is not None and current["revision"] == revision and not granted
                and not current["animalsGranted"], "later license changes require a verified revocation")
    elif current is not None:
        require(current["revision"] == revision, "license revision has no matching audit")


def review_audits(pg, name, approvals, archive, roles, catalog, captured, retained):
    review = approvals["auditReview"]
    require(isinstance(review["licenses"], dict) and set(review["licenses"]) == set(retained)
            and set(archive["licenses"]) <= set(retained), "audit scope differs from retained accounts")
    source = 'SELECT to_jsonb(a) FROM public."CatalogPlatformAudits" a' if "platformAudit" in catalog else (
        "SELECT NULL::jsonb WHERE false")
    check_continuity(pg, name, catalog.get("platformAudit", EMPTY_AUDIT), review["platform"],
                     archive["platform"], source)
    check_platform_events(archive["platform"], roles)
    for account_id in retained:
        events = archive["licenses"].get(account_id, [])
        source = f'SELECT to_jsonb(a) FROM public."CatalogLicenseAudits" a WHERE "AccountId" = {uuid(account_id)}'
        check_continuity(pg, name, captured[account_id], review["licenses"][account_id], events, source)
        check_license_events(events, account_id, captured[account_id],
                             approvals["accounts"].get(account_id, {}).get("license"))


def restrict_legacy_release(plans, accounts, approved_legacy):
    if approved_legacy is None:
        return plans
    restricted = {}
    for row in accounts:
        binding = row["bindingId"]
        state, generation, login, resume = plans[binding]
        compatible = row["accountId"] in approved_legacy
        restricted[binding] = (state, generation, login and compatible, resume and compatible)
    return restricted


def verify_target(pg, config, manifest, accounts):
    target_cluster = config["targetCluster"]
    require(target_cluster != manifest["clusterName"] and target_cluster, "restore would target the source cluster")
    check = pg.sql(f"""
        SELECT current_setting('cluster_name') = {literal(target_cluster)}
           AND current_setting('server_version_num')::integer >= {manifest['serverVersionNum']}
           AND current_setting('server_version_num')::integer >= 160000
           AND current_user = session_user
           AND (SELECT rolsuper FROM pg_roles WHERE rolname = session_user)
           AND NOT EXISTS (SELECT FROM pg_database WHERE NOT datistemplate
                           AND datname <> {literal(pg.admin)})
           AND NOT EXISTS (SELECT FROM pg_database WHERE datallowconn
                           AND EXISTS (SELECT FROM aclexplode(coalesce(datacl, acldefault('d', datdba)))
                                       WHERE grantee = 0 AND privilege_type = 'CONNECT'));
    """)
    require(check == "t", "target must be a distinct, empty, restricted and version-compatible PostgreSQL cluster")
    require(config["catalogDatabase"] != pg.admin, "catalog cannot replace the recovery admin database")
    identifier(config["catalogDatabase"])
    role_names = [role["name"] for account in accounts for role in account["roles"].values()]
    if role_names:
        candidates = ", ".join(map(literal, role_names))
        require(pg.sql(f"SELECT NOT EXISTS (SELECT FROM pg_roles WHERE rolname IN ({candidates}));") == "t",
                "target contains an existing managed role")
    # Claim this empty cluster even when two processes use different scratch directories.
    pg.sql("CREATE SCHEMA gensw_recovery; REVOKE ALL ON SCHEMA gensw_recovery FROM PUBLIC;")


def create_database(pg, name, captured):
    db = identifier(name)
    owner = identifier(captured["owner"])
    pg.sql(f"CREATE DATABASE {db} WITH OWNER {owner} TEMPLATE template0 ALLOW_CONNECTIONS false;")
    marker = "NULL" if captured["comment"] is None else literal(captured["comment"])
    pg.sql(f"REVOKE ALL ON DATABASE {db} FROM PUBLIC;\nCOMMENT ON DATABASE {db} IS {marker};")
    if captured["allowConnections"]:
        pg.sql(f"ALTER DATABASE {db} WITH ALLOW_CONNECTIONS true;")


def restore_database_acl(pg, name, captured):
    db = identifier(name)
    for entry in captured["acl"]:
        privilege = entry["privilege"]
        require(privilege in ("CONNECT", "CREATE", "TEMPORARY"), "unexpected database privilege")
        if entry["grantee"] == "PUBLIC":
            require(privilege != "CONNECT", "public database connection refused")
            grantee = "PUBLIC"
        else:
            grantee = identifier(entry["grantee"])
        grantable = " WITH GRANT OPTION" if entry["grantable"] else ""
        pg.sql(f"GRANT {privilege} ON DATABASE {db} TO {grantee}{grantable};")


def copy_private(source, destination):
    with source.open("rb") as original, destination.open("xb") as restored:
        shutil.copyfileobj(original, restored)
        restored.flush()
        os.fsync(restored.fileno())


def restore_credentials(pg, config, root, account, secrets):
    reference = account["reference"]
    expected_ref = "gensw582_" + UUID(account["bindingId"]).hex
    require(reference == expected_ref, "recovery supports managed account destinations only")
    for kind, suffix in ROLE_SUFFIXES.items():
        role = account["roles"][kind]
        name = reference + suffix
        require(role["name"] == name, "credential role does not match the binding")
        credential = role["credential"]
        if credential:
            require(credential == "custody/managed/" + name + ".protected", "unexpected credential path")
            copy_private(root / credential, secrets / (name + ".protected"))
        if not role["exists"]:
            continue
        require(credential and role["marker"] == f"gensw:582:{account['databaseId']}:{kind}",
                "managed role is missing its matching credential or marker")
        password = run(["dotnet", config["unsealTool"], config["keyRing"], reference, kind, str(root / credential)])
        require(re.fullmatch(r"[A-F0-9]{64}", password), "unsealed credential has unexpected format")
        encoded_role = identifier(name)
        pg.sql(f"""
            SET log_statement = 'none';
            SET log_duration = off;
            SET log_min_duration_statement = -1;
            SET log_min_duration_sample = -1;
            SET log_statement_sample_rate = 0;
            SET log_transaction_sample_rate = 0;
            SET log_min_error_statement = 'panic';
            SET password_encryption = 'scram-sha-256';
            CREATE ROLE {encoded_role} LOGIN NOINHERIT PASSWORD {literal(password)};
            COMMENT ON ROLE {encoded_role} IS {literal(role['marker'])};
        """)


def history(pg, name):
    present = pg.sql("SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL;", name)
    if present == "f":
        return []
    return pg.sql('SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId";', name).splitlines()


def apply_erp_fence(pg, database, account, generation, allow_login):
    fence = database["fence"]
    if not fence:
        require(not allow_login, "account cannot open without a database fence")
        return
    database_id, account_id, binding_id = (uuid(account[key]) for key in ("databaseId", "accountId", "bindingId"))
    revision = account["bindingRevision"]
    require(type(revision) is int and revision > 0, "invalid binding revision")
    where = (f"database_id = {database_id} AND account_id = {account_id} "
             f"AND binding_id = {binding_id} AND binding_revision = {revision}")
    require(type(fence["accessGeneration"]) is int and fence["accessGeneration"] > 0
            and type(fence["enabled"]) is bool, "invalid captured ERP generation")
    captured_generation = fence["accessGeneration"]
    captured_enabled = "true" if fence["enabled"] else "false"
    require(pg.sql(f"SELECT count(*) FROM gensw_scope.identity() WHERE {where} "
                   f"AND generation = {captured_generation} AND enabled = {captured_enabled};",
                   database["name"]) == "1", "restored database marker differs from the backup")
    if account["accountState"] == PENDING and generation == 1:
        require(captured_generation == 1, "pending reservation has an unexpected ERP fence")
        if "20261128120100_AccountJobEnvelope" in database["migrations"]:
            require(pg.sql('SELECT count(*) FROM public."ExecucoesOtimizacao";', database["name"]) == "0",
                    "pending reservation contains optimization jobs")
        return
    require(generation > captured_generation, "recovery did not advance the ERP fence")
    require(pg.sql(f"SELECT gensw_scope.advance_fence({database_id}, {account_id}, {binding_id}, "
                   f"{revision}, {generation}, true);", database["name"]) == "t", "ERP fence could not advance")
    if allow_login:
        require(pg.sql(f"UPDATE gensw_scope.destination SET enabled = true WHERE {where} "
                       f"AND generation = {generation} AND NOT enabled RETURNING true;", database["name"]) == "t",
                "verified ERP generation could not be enabled")


def verify_runtime_grants(pg, name, roles):
    runtime = literal(roles["Runtime"]["name"])
    fence = literal(roles["Fence"]["name"])
    require(pg.sql(f"""
        SELECT has_database_privilege({runtime}, current_database(), 'CONNECT')
           AND has_database_privilege({fence}, current_database(), 'CONNECT')
           AND NOT EXISTS (SELECT FROM pg_database WHERE datallowconn AND datname <> current_database()
                           AND (has_database_privilege({runtime}, oid, 'CONNECT')
                                OR has_database_privilege({fence}, oid, 'CONNECT')))
           AND has_function_privilege({runtime}, 'gensw_scope.identity()', 'EXECUTE')
           AND has_function_privilege({fence}, 'gensw_scope.advance_fence(uuid,uuid,uuid,bigint,bigint,boolean)', 'EXECUTE')
           AND NOT has_function_privilege({fence}, 'gensw_scope.identity()', 'EXECUTE')
           AND NOT has_schema_privilege({runtime}, 'public', 'CREATE')
           AND NOT has_schema_privilege({fence}, 'public', 'CREATE');
    """, name) == "t", "restored runtime or fence grants violate isolation")


def restore_account(pg, config, root, account, plan, volumes, secrets):
    restore_credentials(pg, config, root, account, secrets)
    database = account["database"]
    volume = account["volume"]
    if plan[3] and account["roles"]["Migrator"]["exists"]:
        provisioner = config["provisionerRole"]
        owner = identifier(account["roles"]["Migrator"]["name"])
        require(pg.sql(f"""
            SELECT rolcanlogin AND rolcreatedb AND rolcreaterole AND NOT
                   (rolsuper OR rolreplication OR rolbypassrls OR rolinherit)
            FROM pg_roles WHERE rolname = {literal(provisioner)};
        """) == "t", "reservation requires a restricted provisioner role")
        pg.sql(f"GRANT {owner} TO {identifier(provisioner)} WITH ADMIN TRUE, INHERIT FALSE, SET TRUE;")
    if volume:
        require(volume["path"] == f"accounts/{account['bindingId']}/images", "unexpected volume path")
        source = root / volume["path"]
        marker = source / ".gensw-volume-id"
        require(marker.read_text(encoding="utf-8").strip() == account["volumeId"], "restored volume identity differs")
        target = volumes / account["reference"]
        target.mkdir(mode=0o777 if os.name == "nt" else 0o700)
        for item in source.iterdir():
            copy_private(item, target / item.name)
    if database:
        name = database["name"]
        require(name == account["reference"] and name != pg.admin and name != config["catalogDatabase"],
                "ERP database name does not match its binding")
        require(database["owner"] == account["roles"]["Migrator"]["name"], "unexpected ERP database owner")
        create_database(pg, name, database)
        if database["dump"]:
            require(database["dump"] == f"accounts/{account['bindingId']}/database.dump", "unexpected ERP archive path")
            pg.restore_dump(root / database["dump"], name)
            require(history(pg, name) == database["migrations"], "restored ERP migration history differs")
            actor = database["actor"]
            if actor:
                active = "true" if actor["active"] else "false"
                require(actor["id"] == account["erpActorId"] and pg.sql(
                    f'SELECT "PessoaId"::text FROM public."AspNetUsers" WHERE "Id" = {uuid(actor["id"])} '
                    f'AND "IsActive" = {active};',
                    name) == actor["pessoaId"], "restored ERP actor differs")
            apply_erp_fence(pg, database, account, plan[1], plan[2])
        restore_database_acl(pg, name, database)


def reconcile_catalog(pg, config, roles, accounts, plans, selected, licenses, migrations):
    catalog = config["catalogDatabase"]
    statements = ["BEGIN;", 'UPDATE public."CatalogSessions" SET "RevokedAtUtc" = clock_timestamp() '
                  'WHERE "RevokedAtUtc" IS NULL;',
                  'UPDATE public."CatalogPasswordResetGrants" SET "ReplacedAtUtc" = clock_timestamp() '
                  'WHERE "ConsumedAtUtc" IS NULL AND "ReplacedAtUtc" IS NULL;',
                  'UPDATE public."CatalogEnrollments" SET "PasswordHash" = NULL, "CodeDigest" = NULL '
                  'WHERE "AccountId" IS NULL;',
                  'UPDATE public."CatalogEnrollments" SET "RetryAtUtc" = NULL WHERE "RetryAtUtc" IS NOT NULL;']
    approved_subjects = {subject for subject, _ in roles}
    accounts_seen = set()
    # Apply each account state once, from its published or resumable binding when present.
    for account in sorted(accounts, key=lambda row: not (row["published"] or plans[row["bindingId"]][3])):
        state, generation, allow_login, resume = plans[account["bindingId"]]
        account_id, binding_id = uuid(account["accountId"]), uuid(account["bindingId"])
        if account_id not in accounts_seen:
            statements.append(f'UPDATE public."CatalogAccounts" SET "State" = {state}, '
                              f'"AccessGeneration" = {generation} WHERE "Id" = {account_id};')
            accounts_seen.add(account_id)
        if allow_login or resume:
            approved_subjects.add(account["subjectId"])
        elif state == ACTIVE and account["published"]:
            statements.append(f'UPDATE public."CatalogBindings" SET "InMaintenance" = true WHERE "Id" = {binding_id};')
        if resume:
            reservation_id = uuid(account["reservation"]["id"])
            statements.append('UPDATE public."CatalogEnrollments" SET "RetryAtUtc" = clock_timestamp() '
                              f'WHERE "Id" = {reservation_id} AND "AccountId" = {account_id} AND "BindingId" = {binding_id};')

    retained = ", ".join(uuid(subject) for subject in sorted(approved_subjects))
    condition = f' WHERE "Id" NOT IN ({retained})' if retained else ""
    statements.append('UPDATE public."CatalogUsers" SET "IsActive" = false, "PasswordHash" = NULL, '
                      f'"SecurityStamp" = NULL{condition};')
    # Remove unapproved pairs even when another role or an ERP login survives for the same subject.
    keep = ", ".join(f"({uuid(subject)}, {literal(role)})" for subject, role in sorted(roles))
    condition = (f' WHERE NOT EXISTS (SELECT FROM public."CatalogRoles" r WHERE r."Id" = ur."RoleId" '
                 f'AND (ur."UserId", r."Name") IN ({keep}))') if keep else ""
    statements.append(f'DELETE FROM public."CatalogUserRoles" ur{condition};')
    if licenses is not None:
        for account_id, license in licenses.items():
            grant = str(license["animalsGranted"]).lower()
            statements.append(f'UPDATE public."CatalogAccounts" SET "AnimalsGranted" = {grant}, '
                              f'"LicenseRevision" = {license["revision"]} WHERE "Id" = {uuid(account_id)};')
    if selected:
        selected_account = uuid(accounts[0]["accountId"])
        selected_binding = uuid(selected)
        selected_subject = uuid(accounts[0]["subjectId"])
        if PLATFORM_MIGRATION in migrations:
            statements.append('DELETE FROM public."CatalogPlatformAudits";')
        if licenses is not None:
            statements.append(f'DELETE FROM public."CatalogLicenseAudits" WHERE "AccountId" <> {selected_account};')
            # Older licensed dumps still reference the login record from the immutable audit.
            # Remove that dependency using the same schema change as the catalog migration.
            if AUDIT_ATTRIBUTION_MIGRATION not in migrations:
                statements.extend([
                    'ALTER TABLE public."CatalogLicenseAudits" DROP CONSTRAINT '
                    '"FK_CatalogLicenseAudits_CatalogUsers_OperatorId";',
                    'INSERT INTO public."__EFMigrationsHistory" ("MigrationId", "ProductVersion") '
                    f"VALUES ('{AUDIT_ATTRIBUTION_MIGRATION}', '8.0.10');",
                ])
        statements.extend([
            'DELETE FROM public."CatalogRefreshTokens" WHERE "SessionId" IN '
            f'(SELECT "Id" FROM public."CatalogSessions" WHERE "BindingId" IS DISTINCT FROM {selected_binding});',
            f'DELETE FROM public."CatalogSessions" WHERE "BindingId" IS DISTINCT FROM {selected_binding};',
            f'DELETE FROM public."CatalogEnrollments" WHERE "BindingId" IS DISTINCT FROM {selected_binding};',
            'DELETE FROM public."CatalogPasswordResetGrants";',
            'DELETE FROM public."CatalogInitialOperator";',
            'DELETE FROM public."CatalogRoles";',
            f'DELETE FROM public."CatalogBindings" WHERE "Id" <> {selected_binding};',
            f'DELETE FROM public."CatalogAccounts" WHERE "Id" <> {selected_account};',
            f'DELETE FROM public."CatalogUsers" WHERE "Id" <> {selected_subject};',
        ])
    pg.sql("\n".join(statements + ["COMMIT;"]), catalog)


def verify_catalog_pairs(pg, catalog, accounts):
    rows = pg.sql('''SELECT "AccountId"::text, "Id"::text, "DatabaseId"::text, "VolumeId"::text,
                     "DatabaseName", "Revision", "ErpActorId"::text FROM public."CatalogBindings";''', catalog)
    pairs = {"|".join(str(row[key]) for key in ("accountId", "bindingId", "databaseId", "volumeId", "reference",
                                                "bindingRevision", "erpActorId")) for row in accounts}
    require(set(rows.splitlines()) == pairs, "restored catalog pairings differ from the manifest")


def restore(args):
    config = json.loads(private_path(args.config).read_text(encoding="utf-8"))
    approvals = json.loads(private_path(config["approval"]).read_text(encoding="utf-8"),
                           object_pairs_hook=approval_object)
    identity = private_path(config["ageIdentity"])
    scratch = private_path(config["scratch"], directory=True)
    lock = windows_lock if os.name == "nt" else exclusive
    with lock(scratch, ".restore.lock"):
        roots = [private_path(config[key], directory=True, empty=True) for key in ("volumeRoot", "secretRoot", "keyRing")]
        volumes, secrets, key_ring = roots
        for index, path in enumerate(roots + [scratch]):
            require(not any(path == other or path in other.parents or other in path.parents
                            for other in (roots + [scratch])[:index]), "restore roots must be mutually independent")
        pg = PostgreSQL(config)
        with recovery_bundle(args, config, identity, scratch) as (root, manifest):
            all_accounts = manifest["accounts"]
            accounts = [row for row in all_accounts if row["bindingId"] == args.binding] if args.binding else all_accounts
            require(not args.binding or len(accounts) == 1, "binding absent from the verified backup")
            require(len({row["bindingId"] for row in accounts}) == len(accounts), "duplicate binding in the backup")
            plans = release_plan(manifest, approvals, accounts)
            roles = platform_roles(approvals, args.binding)
            archive = audit_archive(config, approvals)
            catalog = manifest["catalog"]
            if manifest["formatVersion"] >= 2 or PILOT_MIGRATION not in catalog["migrations"]:
                reconcile_licenses(catalog.get("licenses"), approvals, accounts)
            verify_target(pg, config, manifest, accounts)
            name = config["catalogDatabase"]
            require(catalog["dump"] == "catalog.dump" and catalog["allowConnections"], "unexpected catalog archive")
            require(not any(entry["grantee"].startswith("gensw582_") for entry in catalog["acl"]),
                    "catalog grants must remain independent of managed ERP roles")
            create_database(pg, name, catalog)
            pg.restore_dump(root / catalog["dump"], name)
            require(history(pg, name) == catalog["migrations"], "restored catalog migration history differs")
            verify_catalog_pairs(pg, name, all_accounts)
            captured = json.loads(pg.sql(LICENSES, name)) if PILOT_MIGRATION in catalog["migrations"] else None
            verify_license_inventory(captured, catalog["migrations"], all_accounts)
            if manifest["formatVersion"] >= 2:
                require(catalog["licenses"] == captured, "restored license or audit differs from the manifest")
            if PLATFORM_MIGRATION in catalog["migrations"]:
                require(json.loads(pg.sql(PLATFORM_AUDIT, name)) == catalog["platformAudit"],
                        "restored platform audit differs from the manifest")
            licenses, approved_legacy = reconcile_licenses(captured, approvals, accounts)
            plans = restrict_legacy_release(plans, accounts, approved_legacy)
            retained_accounts = set(captured or {})
            if args.binding:
                retained_accounts.intersection_update([accounts[0]["accountId"]])
            check_assignments(json.loads(pg.sql(ASSIGNMENTS, name)), roles, accounts, plans)
            review_audits(pg, name, approvals, archive, roles, catalog, captured, retained_accounts)
            for key in (root / "custody/key-ring").iterdir():
                copy_private(key, key_ring / key.name)
            for account in accounts:
                restore_account(pg, config, root, account, plans[account["bindingId"]], volumes, secrets)
            reconcile_catalog(pg, config, roles, accounts, plans, args.binding, licenses, catalog["migrations"])
            target_migrations = catalog["migrations"]
            if args.binding and captured is not None and AUDIT_ATTRIBUTION_MIGRATION not in target_migrations:
                target_migrations = [*target_migrations, AUDIT_ATTRIBUTION_MIGRATION]
            require(history(pg, name) == target_migrations, "reconciled catalog migration history differs")
            verify_catalog_pairs(pg, name, accounts)
            check_assignments(json.loads(pg.sql(ASSIGNMENTS, name)), roles, accounts, plans, reconciled=True)
            if args.binding:
                require(pg.sql('SELECT NOT EXISTS (SELECT FROM public."CatalogInitialOperator");', name) == "t",
                        "single-account restore retained an initial operator marker")
            if PLATFORM_MIGRATION in catalog["migrations"]:
                expected_audit = EMPTY_AUDIT if args.binding else catalog["platformAudit"]
                require(json.loads(pg.sql(PLATFORM_AUDIT, name)) == expected_audit,
                        "reconciled platform audit differs from the recovery plan")
            if captured is not None:
                expected = {account_id: {**captured[account_id], **licenses[account_id]}
                            for account_id in retained_accounts}
                require(json.loads(pg.sql(LICENSES, name)) == expected,
                        "reconciled license or retained audit differs from the recovery plan")
            for account in accounts:
                if plans[account["bindingId"]][2]:
                    verify_runtime_grants(pg, account["database"]["name"], account["roles"])
            restore_database_acl(pg, name, catalog)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", required=True)
    parser.add_argument("--payload", required=True)
    parser.add_argument("--sha256", required=True, help="Ciphertext hash from the trusted backup receipt")
    parser.add_argument("--binding", help="Restore only this managed binding into an isolated catalog and cluster")
    args = parser.parse_args()
    os.umask(0o077)
    try:
        restore(args)
    except (RecoveryError, Rejected) as error:
        print(f"Recovery stopped: {error}", file=sys.stderr)
        return 1
    except (OSError, ValueError, KeyError, TypeError, RuntimeError):
        # Exception payloads can include PostgreSQL object names and private paths.
        print("Recovery stopped while validating or restoring private resources.", file=sys.stderr)
        return 1
    print("Recovery complete. Catalog pairings and fresh access barriers verified.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
