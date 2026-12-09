import unittest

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
        for license in (COMPATIBLE, {**PILOT, "animalsGranted": False}, {**PILOT, "revision": 1}):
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


if __name__ == "__main__":
    unittest.main()
