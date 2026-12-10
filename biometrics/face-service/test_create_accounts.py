import os
import string
import tempfile
import unittest
from pathlib import Path

from create_accounts import (
    generate_password, plan_accounts, read_existing, role_for, write_credentials,
)


def person(uid, ptype, name="Synthetic Person", active=True):
    return {"universityId": uid, "type": ptype, "fullName": name, "isActive": active}


class PasswordTests(unittest.TestCase):
    def test_meets_identity_policy(self):
        for _ in range(200):
            pw = generate_password()
            self.assertGreaterEqual(len(pw), 10)
            self.assertTrue(any(c.isupper() for c in pw))
            self.assertTrue(any(c.islower() for c in pw))
            self.assertTrue(any(c.isdigit() for c in pw))
            self.assertTrue(any(c in string.punctuation for c in pw))

    def test_passwords_are_unique(self):
        self.assertEqual(len({generate_password() for _ in range(500)}), 500)

    def test_rejects_short_length(self):
        with self.assertRaises(ValueError):
            generate_password(8)


class RoleTests(unittest.TestCase):
    def test_roles(self):
        self.assertEqual(role_for(person("TEST-S001", "Student")), "Student")
        self.assertEqual(role_for(person("NADA-001", "Student")), "Student")
        self.assertEqual(role_for(person("TEST-P001", "Staff")), "Professor")
        self.assertEqual(role_for(person("X-9", "Staff", "Dr. Mona Ali")), "Professor")
        self.assertEqual(role_for(person("TEST-W001", "Staff")), "Staff")

    def test_no_account(self):
        self.assertIsNone(role_for(person("TEST-V001", "Visitor")))
        self.assertIsNone(role_for(person("", "Student")))
        self.assertIsNone(role_for(person("TEST-S002", "Student", active=False)))

    def test_plan_only_filter(self):
        people = [person("TEST-S001", "Student"), person("TEST-S002", "Student"),
                  person("TEST-V001", "Visitor")]
        plan, skipped = plan_accounts(people)
        self.assertEqual([r["UniversityId"] for r in plan], ["TEST-S001", "TEST-S002"])
        self.assertEqual(skipped, 1)
        plan, _ = plan_accounts(people, only=["test-s002"])
        self.assertEqual([r["UniversityId"] for r in plan], ["TEST-S002"])


class CredentialsFileTests(unittest.TestCase):
    def test_private_and_merges(self):
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "creds.csv"
            write_credentials(path, {"A": {"UniversityId": "A", "Password": "x"}})
            self.assertEqual(oct(os.stat(path).st_mode & 0o777), "0o600")
            rows = read_existing(path)
            rows["B"] = {"UniversityId": "B", "Password": "y"}
            write_credentials(path, rows)
            self.assertEqual(sorted(read_existing(path)), ["A", "B"])


if __name__ == "__main__":
    unittest.main()
