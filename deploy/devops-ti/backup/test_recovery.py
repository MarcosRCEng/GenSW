import hashlib
import json
import unittest
from unittest.mock import Mock, patch

import backup
import restore


ACCOUNT = "00000000-0000-0000-0000-000000000001"
OTHER = "00000000-0000-0000-0000-000000000002"
BINDING = "00000000-0000-0000-0000-000000000003"
OTHER_BINDING = "00000000-0000-0000-0000-000000000004"
PILOT = {"cohort": 2, "catalogRevision": 1, "revision": 2, "animalsGranted": True}
COMPATIBLE = {"cohort": 1, "catalogRevision": 1, "revision": 1, "animalsGranted": False}
AUDITS = {"auditCount": 1, "auditSha256": "a" * 64}
ACCOUNTS = [{"accountId": ACCOUNT, "bindingId": BINDING}, {"accountId": OTHER, "bindingId": OTHER_BINDING}]


class LicenseRecoveryTests(unittest.TestCase):
    def test_current_revocation_wins_and_unreviewed_pilot_rights_are_removed(self):
        captured = {ACCOUNT: {**PILOT, **AUDITS}, OTHER: {**PILOT, **AUDITS}}
        revoked = {**PILOT, "revision": 5, "animalsGranted": False}
        plans, _ = restore.reconcile_licenses(captured,
            {"accounts": {ACCOUNT: {"bindingId": BINDING, "license": revoked}}}, ACCOUNTS)
        self.assertEqual(revoked, plans[ACCOUNT])
        self.assertEqual({**PILOT, "revision": 3, "animalsGranted": False}, plans[OTHER])
        self.assertTrue(captured[OTHER]["animalsGranted"])

    def test_unreviewed_or_wrong_binding_does_not_reopen_pilot_animals(self):
        captured = {ACCOUNT: {**PILOT, **AUDITS}}
        plans, _ = restore.reconcile_licenses(captured,
            {"accounts": {ACCOUNT: {"bindingId": OTHER_BINDING, "license": PILOT}}}, ACCOUNTS[:1])
        self.assertFalse(plans[ACCOUNT]["animalsGranted"])

    def test_conflicting_cohort_grant_or_older_revision_stops_the_restore(self):
        captured = {ACCOUNT: {**PILOT, **AUDITS}}
        for license in (COMPATIBLE, {**PILOT, "animalsGranted": False}, {**PILOT, "revision": 1},
                        {**PILOT, "revision": 4}):
            with self.subTest(license=license), self.assertRaisesRegex(restore.RecoveryError, "conflicts"):
                restore.reconcile_licenses(captured,
                    {"accounts": {ACCOUNT: {"bindingId": BINDING, "license": license}}}, ACCOUNTS)

    def test_prior_to_597_requires_explicit_legacy_review_even_when_login_was_approved(self):
        plans, allowed = restore.reconcile_licenses(None, {"accounts": {
            ACCOUNT: {"bindingId": BINDING, "license": PILOT},
            OTHER: {"bindingId": OTHER_BINDING, "license": COMPATIBLE},
        }}, ACCOUNTS)
        self.assertIsNone(plans)
        self.assertEqual({OTHER}, allowed)
        releases = restore.restrict_legacy_release({
            BINDING: (2, 3, True, False), OTHER_BINDING: (2, 3, True, False),
        }, ACCOUNTS, allowed)
        self.assertFalse(releases[BINDING][2])
        self.assertTrue(releases[OTHER_BINDING][2])

    def test_licensed_inventory_cannot_omit_license_or_audit(self):
        for licenses in (None, {}, {ACCOUNT: PILOT}):
            with self.subTest(licenses=licenses), self.assertRaises(backup.Rejected):
                backup.verify_license_inventory(licenses, [backup.PILOT_MIGRATION], ACCOUNTS[:1])
        backup.verify_license_inventory({ACCOUNT: {**PILOT, **AUDITS}},
                                        [backup.PILOT_MIGRATION], ACCOUNTS[:1])

    def test_duplicate_review_fields_stop_the_restore(self):
        with self.assertRaisesRegex(restore.RecoveryError, "duplicate"):
            restore.approval_object([("revision", 1), ("revision", 2)])


class PlatformRecoveryTests(unittest.TestCase):
    def test_manifest_requires_platform_history_only_after_administration_migration(self):
        legacy = {"migrations": [backup.PILOT_MIGRATION]}
        for version in (1, 2):
            backup.verify_platform_inventory(legacy, version)
        migrated = {"migrations": [backup.PILOT_MIGRATION, backup.PLATFORM_MIGRATION]}
        current = {**migrated, "platformAudit": AUDITS}
        backup.verify_platform_inventory(current, 3)
        for catalog, version in ((legacy, 3), (current, 2), (migrated, 3),
                                 ({**migrated, "platformAudit": {**AUDITS, "auditCount": True}}, 3),
                                 ({**migrated, "platformAudit": {**AUDITS, "auditSha256": "x"}}, 3)):
            with self.subTest(catalog=catalog, version=version), self.assertRaises(backup.Rejected):
                backup.verify_platform_inventory(catalog, version)

    def test_subject_alone_does_not_retain_access_and_a_slice_cannot_retain_roles(self):
        for review in ({}, {"platformSubjects": [OTHER]}, {"platformRoles": {}, "platformSubjects": []}):
            with self.assertRaises(restore.RecoveryError):
                restore.platform_roles(review, None)
        for names in ([], ["unknown"], ["PlatformLicenseGrant"], ["PlatformLicenseRevoke"],
                      ["PlatformOperator", "PlatformOperator"]):
            with self.assertRaises(restore.RecoveryError):
                restore.platform_roles({"platformRoles": {OTHER: names}}, None)
        review = {"platformRoles": {OTHER: ["PlatformAccountManager", "PlatformLicenseRevoke"]}}
        self.assertEqual(restore.platform_roles(review, None),
                         {(OTHER, "PlatformAccountManager"), (OTHER, "PlatformLicenseRevoke")})
        with self.assertRaises(restore.RecoveryError):
            restore.platform_roles(review, BINDING)
        self.assertEqual(set(), restore.platform_roles({"platformRoles": {}}, BINDING))

    def test_no_new_roles_no_activation_and_no_implicit_erp_login(self):
        requested = {(OTHER, "PlatformAccountManager")}
        mixed = [(OTHER, "PlatformAccountManager", True, ACCOUNT)]
        accounts = [{**ACCOUNTS[0], "subjectId": OTHER}]
        enabled = {BINDING: (2, 3, True, False)}
        restore.check_assignments(mixed, requested, accounts, enabled)
        for assignments, plans in (([], enabled), ([(OTHER, "PlatformAccountManager", False, None)], enabled),
                                   (mixed, {BINDING: (2, 3, False, False)})):
            with self.assertRaises(restore.RecoveryError):
                restore.check_assignments(assignments, requested, accounts, plans)
        with self.assertRaises(restore.RecoveryError):
            restore.check_assignments(mixed, set(), accounts, enabled, reconciled=True)

    def test_post_capture_role_revocation_overrides_approval(self):
        event = {"ApproverId": ACCOUNT, "ExecutorId": BINDING, "SubjectId": OTHER,
                 "RequestId": OTHER_BINDING, "RequestHash": "A" * 64, "Result": "Applied",
                 "Action": "set", "BeforeRoles": "PlatformAccountManager", "AfterRoles": ""}
        restore.check_platform_events([event], set())
        with self.assertRaisesRegex(restore.RecoveryError, "revoked"):
            restore.check_platform_events([event], {(OTHER, "PlatformAccountManager")})

    def test_missing_or_modified_independent_history_stops_recovery(self):
        with self.assertRaises(restore.RecoveryError):
            restore.audit_archive({}, {})
        with self.assertRaisesRegex(restore.RecoveryError, "independent hash"):
            restore.audit_archive({"auditArchive": "test"},
                                  {"auditReview": {"platform": restore.EMPTY_AUDIT, "licenses": {}}})
        for current in (restore.EMPTY_AUDIT, {**AUDITS, "auditSha256": "b" * 64}, {**AUDITS, "auditCount": 2}):
            with self.assertRaises(restore.RecoveryError):
                restore.check_continuity(None, None, AUDITS, current, [], None)
        with self.assertRaisesRegex(restore.RecoveryError, "no matching audit"):
            restore.check_license_events([], ACCOUNT, PILOT, {**PILOT, "revision": 3, "animalsGranted": False})
        with self.assertRaisesRegex(restore.RecoveryError, "discontinuous"):
            restore.check_license_events([{"AccountId": ACCOUNT, "OperatorId": OTHER, "Result": 1,
                                           "ExpectedRevision": 4, "Revision": 5, "CatalogRevision": 1,
                                           "AnimalsRequested": False}], ACCOUNT, PILOT, None)

    def test_single_binding_cannot_use_another_binding_review_for_same_account(self):
        identifiers = {"clusterName": "test", "backupId": "test-copy"}
        manifest = {**identifiers, "accounts": [ACCOUNTS[0], {"accountId": ACCOUNT, "bindingId": OTHER_BINDING}]}
        approval = {**identifiers, "accounts": {ACCOUNT: {"bindingId": OTHER_BINDING, "license": PILOT}}}
        with self.assertRaisesRegex(restore.RecoveryError, "review binding"):
            restore.release_plan(manifest, approval, ACCOUNTS[:1])

    def test_private_archive_requires_exact_bytes_and_same_backup(self):
        archive = {"clusterName": "test", "backupId": "test-copy", "platform": [], "licenses": {}}
        raw = json.dumps(archive).encode()
        review = {"clusterName": "test", "backupId": "test-copy",
                  "auditReview": {"archiveSha256": hashlib.sha256(raw).hexdigest(),
                                  "platform": restore.EMPTY_AUDIT, "licenses": {}}}
        with patch.object(restore, "private_path", return_value=Mock(read_bytes=Mock(return_value=raw))) as read:
            self.assertEqual(restore.audit_archive({"auditArchive": "test"}, review), archive)
            with self.assertRaisesRegex(restore.RecoveryError, "does not match"):
                restore.audit_archive({"auditArchive": "test"}, {**review, "backupId": "another-copy"})
            read.return_value.read_bytes.return_value = raw + b" "
            with self.assertRaisesRegex(restore.RecoveryError, "hash mismatch"):
                restore.audit_archive({"auditArchive": "test"}, review)


if __name__ == "__main__":
    unittest.main()
