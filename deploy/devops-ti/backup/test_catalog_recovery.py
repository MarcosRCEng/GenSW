"""Optional PostgreSQL exercise on a new, loopback-only cluster with synthetic rows."""

import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import unittest
from uuid import uuid4

import backup
import restore


ACCOUNT, OTHER, SUBJECT, OPERATOR, BINDING, SECOND = [str(uuid4()) for _ in range(6)]
MANAGER = "PlatformAccountManager"
GRANT = "PlatformLicenseGrant"
MIGRATIONS = [backup.PILOT_MIGRATION, restore.AUDIT_ATTRIBUTION_MIGRATION, backup.PLATFORM_MIGRATION]
DATABASE = "postgres"
ROWS = [{"accountId": ACCOUNT, "subjectId": SUBJECT, "bindingId": BINDING, "published": True},
        {"accountId": OTHER, "subjectId": SECOND, "bindingId": SECOND, "published": True}]


def license_row(revision, granted):
    return f"""SELECT '{uuid4()}'::uuid AS "Id", '{ACCOUNT}'::uuid AS "AccountId",
        '{OPERATOR}'::uuid AS "OperatorId", 1 AS "CatalogRevision", {revision} AS "Revision",
        {revision - 1} AS "ExpectedRevision", {granted} AS "AnimalsRequested", 1 AS "Result",
        '2026-12-10 02:31:0{revision}.123456+00'::timestamptz AS "OccurredAtUtc" """


def platform_row(before, after):
    return f"""SELECT '{uuid4()}'::uuid AS "Id", '{uuid4()}'::uuid AS "RequestId",
        repeat('A', 64) AS "RequestHash", '{uuid4()}'::uuid AS "ApproverId",
        '{uuid4()}'::uuid AS "ExecutorId", '{OPERATOR}'::uuid AS "SubjectId", 'set' AS "Action",
        '{before}' AS "BeforeRoles", '{after}' AS "AfterRoles", 'Applied' AS "Result",
        '2026-12-10 01:31:01.6-01'::timestamptz AS "OccurredAtUtc" """


def fixture():
    return f"""
        CREATE TABLE "CatalogAccounts" ("Id", "SubjectId", "State", "AccessGeneration", "LicenseCohort",
            "LicenseCatalogRevision", "LicenseRevision", "AnimalsGranted") AS VALUES
            ('{ACCOUNT}'::uuid, '{SUBJECT}'::uuid, 2, 1, 2, 1, 2, true), ('{OTHER}', '{SECOND}', 2, 1, 1, 1, 1, false);
        CREATE TABLE "CatalogBindings" ("Id", "InMaintenance") AS VALUES
            ('{BINDING}'::uuid, false), ('{SECOND}', false);
        CREATE TABLE "CatalogUsers" ("Id", "IsActive", "PasswordHash", "SecurityStamp") AS VALUES
            ('{SUBJECT}'::uuid, true, NULL::text, NULL::text), ('{SECOND}', true, NULL, NULL),
            ('{OPERATOR}', true, NULL, NULL);
        CREATE TABLE "CatalogRoles" ("Id", "Name", "NormalizedName") AS VALUES
            (1, '{MANAGER}', upper('{MANAGER}')), (2, '{GRANT}', upper('{GRANT}'));
        CREATE TABLE "CatalogUserRoles" ("UserId", "RoleId") AS VALUES
            ('{OPERATOR}'::uuid, 1), ('{OPERATOR}', 2), ('{SUBJECT}', 1);
        CREATE TABLE "CatalogInitialOperator" AS SELECT '{OPERATOR}'::uuid AS "SubjectId";
        CREATE TABLE "CatalogPlatformAudits" AS {platform_row("", MANAGER + "," + GRANT)};
        CREATE TABLE "CatalogLicenseAudits" AS {license_row(2, True)};
        CREATE TABLE "CatalogSessions" ("Id", "BindingId", "RevokedAtUtc") AS VALUES
            (1, NULL::uuid, NULL::timestamptz), (2, '{BINDING}', NULL);
        CREATE TABLE "CatalogRefreshTokens" ("SessionId" int);
        CREATE TABLE "CatalogPasswordResetGrants" ("ReplacedAtUtc" timestamptz, "ConsumedAtUtc" timestamptz);
        CREATE TABLE "CatalogEnrollments" ("AccountId" uuid, "BindingId" uuid, "PasswordHash" text,
            "CodeDigest" bytea, "RetryAtUtc" timestamptz);
    """


@unittest.skipUnless(os.environ.get("GENSW_TEST_POSTGRES_BIN"), "set GENSW_TEST_POSTGRES_BIN to test local PostgreSQL")
class CatalogRecoveryTests(unittest.TestCase):
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory(prefix="gensw-postgresql-tests-")))
        data = str(root / "data")
        tools = Path(os.environ["GENSW_TEST_POSTGRES_BIN"])
        self.env = {key: value for key, value in os.environ.items() if not key.startswith("PG")}
        self.cluster = "synthetic_" + uuid4().hex
        restore.run([str(tools / "initdb"), "-D", data, "-U", "gensw_test", "--auth=trust",
                     "--encoding=UTF8", "--no-locale"], env=self.env)
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            port = str(listener.getsockname()[1])
        ctl = [str(tools / "pg_ctl"), "-D", data, "-w"]
        # A detached Windows postgres can keep capture pipes open past pg_ctl's exit.
        options = f"-h 127.0.0.1 -p {port} -F -c cluster_name={self.cluster} -c unix_socket_directories="
        result = subprocess.run([*ctl, "-l", str(root / "server.log"), "-o", options, "start"],
                                env=self.env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                stderr=subprocess.DEVNULL)
        self.assertEqual(result.returncode, 0)
        self.addCleanup(restore.run, [*ctl, "-m", "immediate", "stop"], env=self.env)
        self.client = [str(tools / "psql"), "-XqAtw", "-v", "ON_ERROR_STOP=1", "-h", "127.0.0.1",
                       "-p", port, "-U", "gensw_test", "-d", DATABASE]
        self.sql(fixture())

    def sql(self, command, name=DATABASE):
        self.assertEqual(name, DATABASE)
        guard = f"""
            DO $$ BEGIN
                IF current_database() <> '{DATABASE}' OR current_setting('cluster_name') <> '{self.cluster}'
                    OR inet_server_addr() <> '127.0.0.1'::inet OR current_user <> 'gensw_test'
                THEN RAISE EXCEPTION 'wrong synthetic cluster'; END IF;
            END $$;
        """
        return restore.run(self.client, env=self.env, text=guard + "SET TIME ZONE 'UTC';\n" + command)

    def exercise(self, selected):
        accounts = ROWS[:1] if selected else ROWS
        plans = {row["bindingId"]: (2, 2, True, False) for row in accounts}
        approved = set() if selected else {(OPERATOR, MANAGER)}
        restore.check_assignments(json.loads(self.sql(restore.ASSIGNMENTS)), approved, accounts, plans)
        captured = json.loads(self.sql(backup.LICENSES))
        catalog = {"platformAudit": json.loads(self.sql(backup.PLATFORM_AUDIT))}
        # Independent current inventory includes two decisions after the captured point.
        def later(table, query, event):
            history = f'public."{table}"'
            union = f'(SELECT * FROM {history} UNION ALL {event})'
            return json.loads(self.sql(query.replace(history, union))), json.loads(
                self.sql(f"SELECT to_jsonb(a) FROM ({event}) a"))

        platform, withdrawal = later("CatalogPlatformAudits", backup.PLATFORM_AUDIT,
                                     platform_row(MANAGER + "," + GRANT, MANAGER))
        latest, revocation = later("CatalogLicenseAudits", backup.LICENSES, license_row(3, False))
        retained = {row["accountId"] for row in accounts}
        hashes = {key: {k: latest[key][k] for k in ("auditCount", "auditSha256")} for key in retained}
        revoked = {**backup.license_state(captured[ACCOUNT]), "revision": 3, "animalsGranted": False}
        review = {"accounts": {ACCOUNT: {"bindingId": BINDING, "license": revoked}},
                  "auditReview": {"platform": platform, "licenses": hashes}}
        archive = {"platform": [withdrawal], "licenses": {ACCOUNT: [revocation]}}
        restore.review_audits(self, DATABASE, review, archive, approved, catalog, captured, retained)
        modified = {**archive, "licenses": {ACCOUNT: [{**revocation, "OperatorId": SECOND}]}}
        with self.assertRaisesRegex(restore.RecoveryError, "independent history"):
            restore.review_audits(self, DATABASE, review, modified, approved, catalog, captured, retained)
        licenses, _ = restore.reconcile_licenses(captured, review, accounts)
        restore.reconcile_catalog(self, {"catalogDatabase": DATABASE}, approved, accounts, plans,
                                  selected, licenses, MIGRATIONS)
        restore.check_assignments(json.loads(self.sql(restore.ASSIGNMENTS)), approved, accounts, plans,
                                  reconciled=True)
        self.assertEqual(self.sql('SELECT count(*) FROM "CatalogSessions" WHERE "RevokedAtUtc" IS NULL'), "0")
        self.assertEqual(self.sql('SELECT count(*) FROM "CatalogInitialOperator"'), "0" if selected else "1")
        self.assertEqual(json.loads(self.sql(backup.PLATFORM_AUDIT)),
                         restore.EMPTY_AUDIT if selected else catalog["platformAudit"])
        self.assertEqual(json.loads(self.sql(backup.LICENSES)),
                         {key: {**captured[key], **licenses[key]} for key in retained})
        self.assertEqual(self.sql('SELECT "OperatorId" FROM "CatalogLicenseAudits"'), OPERATOR)
        self.assertEqual(self.sql('SELECT count(*) FROM "CatalogUsers"'), "1" if selected else "3")

    def test_complete_restore(self):
        self.exercise(None)

    def test_single_account_restore(self):
        self.exercise(BINDING)
