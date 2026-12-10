"""Give every dataset person a platform login (students, professors, staff).

Each person gets a unique random password. The passwords are sent once to the
development-only endpoint POST /api/dev/integration/accounts (which stores only
a hash) and written to ONE local file, account_credentials.csv, which is
git-ignored and readable only by you. That file is the only copy, so keep it
safe and hand each person only their own row.

Who gets an account:
  Person type Student                       -> role Student
  Person type Staff, ID TEST-P... or "Dr."  -> role Professor
  Person type Staff, everyone else          -> role Staff
  Visitors                                  -> no account

Usage (backend running, dev DB selected):
  python create_accounts.py              # dry run: shows who would get an account
  python create_accounts.py --apply      # creates accounts, writes the CSV
  python create_accounts.py --apply --reset --only TEST-S004
                                         # new password for one person

Login on the website: University ID (e.g. TEST-S001) + password from the CSV.
"""

import argparse
import csv
import os
import secrets
import string
import sys
from getpass import getpass
from pathlib import Path

from api_client import CampusApiClient


DEFAULT_OUT = "account_credentials.csv"
CSV_FIELDS = ["UniversityId", "FullName", "Role", "LoginEmail", "Password"]

# Matches the Identity policy in Program.cs: length >= 10 with upper, lower,
# digit and symbol. Look-alike characters (0/O, 1/l/I) are left out so
# passwords can be read off a printed sheet.
UPPER = "ABCDEFGHJKLMNPQRSTUVWXYZ"
LOWER = "abcdefghijkmnopqrstuvwxyz"
DIGITS = "23456789"
SYMBOLS = "!@#$%*?-"
PASSWORD_LENGTH = 12


def generate_password(length=PASSWORD_LENGTH):
    if length < 10:
        raise ValueError("Passwords must be at least 10 characters.")
    chars = [secrets.choice(UPPER), secrets.choice(LOWER),
             secrets.choice(DIGITS), secrets.choice(SYMBOLS)]
    pool = UPPER + LOWER + DIGITS + SYMBOLS
    chars += [secrets.choice(pool) for _ in range(length - len(chars))]
    secrets.SystemRandom().shuffle(chars)
    return "".join(chars)


def role_for(person):
    """Map a biometric person to a platform role (None = no account)."""
    ptype = str(person.get("type") or "").strip()
    uid = (person.get("universityId") or "").strip()
    name = (person.get("fullName") or "").strip()

    if not uid or not person.get("isActive", True):
        return None
    if ptype == "Student":
        return "Student"
    if ptype == "Staff":
        if uid.upper().startswith("TEST-P") or name.startswith("Dr."):
            return "Professor"
        return "Staff"
    return None  # Visitor or unknown


def plan_accounts(persons, only=None):
    wanted = {u.strip().upper() for u in only} if only else None
    plan, skipped = [], 0
    for p in persons:
        uid = (p.get("universityId") or "").strip()
        if wanted is not None and uid.upper() not in wanted:
            continue
        role = role_for(p)
        if role is None:
            skipped += 1
            continue
        plan.append({"UniversityId": uid,
                     "FullName": (p.get("fullName") or "").strip(),
                     "Role": role})
    return plan, skipped


def read_existing(path):
    if not path.exists():
        return {}
    with path.open(newline="", encoding="utf-8") as f:
        return {row["UniversityId"]: row for row in csv.DictReader(f)}


def write_credentials(path, rows_by_id):
    tmp = path.with_suffix(".tmp")
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=CSV_FIELDS)
        w.writeheader()
        for uid in sorted(rows_by_id):
            w.writerow({k: rows_by_id[uid].get(k, "") for k in CSV_FIELDS})
    os.replace(tmp, path)
    os.chmod(path, 0o600)


def summarize(plan, skipped):
    counts = {}
    for row in plan:
        counts[row["Role"]] = counts.get(row["Role"], 0) + 1
    print("\nAccount plan")
    print("------------")
    for role in ("Student", "Professor", "Staff"):
        print(f"{role:<10} {counts.get(role, 0)}")
    print(f"{'No account':<10} {skipped}  (visitors / inactive / no ID)")
    if plan:
        print("Examples:", ", ".join(r["UniversityId"] for r in plan[:5]))


def main():
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--apply", action="store_true",
                    help="Actually create accounts (default is a dry run).")
    ap.add_argument("--reset", action="store_true",
                    help="Give a NEW password to people who already have one.")
    ap.add_argument("--only", nargs="+", metavar="UNIVERSITY_ID",
                    help="Limit to these University IDs.")
    ap.add_argument("--out", default=DEFAULT_OUT, help="Credentials CSV path.")
    ap.add_argument("--batch-size", type=int, default=100)
    args = ap.parse_args()

    if not 1 <= args.batch_size <= 500:
        raise SystemExit("--batch-size must be between 1 and 500.")

    client = CampusApiClient()
    admin_id = os.getenv("CAMPUS_ADMIN_ID") or input("Admin University ID or email: ")
    client.login_admin(admin_id, getpass("Admin password: "))

    try:
        persons = client.admin_get("/api/persons") or []
        plan, skipped = plan_accounts(persons, args.only)
        summarize(plan, skipped)

        if not args.apply:
            print("\nDry run only. Re-run with --apply to create the accounts.")
            return
        if not plan:
            print("Nothing to do.")
            return

        if input("\nConfirm isolated development database by typing "
                 "CREATE-ACCOUNTS: ") != "CREATE-ACCOUNTS":
            raise SystemExit("Cancelled.")

        if not client.device_key:
            client.device_key = getpass("Enter development device API key: ")

        out = Path(args.out)
        saved = read_existing(out)
        created = updated = 0
        rejected = []

        for start in range(0, len(plan), args.batch_size):
            chunk = plan[start:start + args.batch_size]
            passwords = {r["UniversityId"]: generate_password() for r in chunk}
            result = client.device_post("/api/dev/integration/accounts", {
                "accounts": [{"universityId": r["UniversityId"],
                              "role": r["Role"],
                              "password": passwords[r["UniversityId"]]}
                             for r in chunk],
                "resetExisting": args.reset,
            }) or {}

            # Only save passwords the server actually accepted.
            ready = set(result.get("ready", []))
            for r in chunk:
                uid = r["UniversityId"]
                if uid in ready:
                    saved[uid] = {**r,
                                  "LoginEmail": f"{uid.lower()}@campus.test",
                                  "Password": passwords[uid]}
            write_credentials(out, saved)  # after every batch, so nothing is lost

            created += result.get("accountsCreated", 0)
            updated += result.get("passwordsSet", 0)
            rejected += result.get("skipped", [])
            print(f"Batch {start // args.batch_size + 1} done.")

        print("\nResult")
        print("------")
        print("New accounts:      ", created)
        print("Passwords set/reset:", updated)
        print("Skipped:           ", len(rejected))
        for reason in rejected[:15]:
            print("  -", reason)
        if len(rejected) > 15:
            print(f"  ... and {len(rejected) - 15} more")
        print(f"\nCredentials saved to {out.resolve()} (private, git-ignored).")
        print("Never commit, screenshot or share this file as a whole.")
    finally:
        try:
            client.logout()
        except Exception:
            pass
        client.close()


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, PermissionError) as e:
        sys.exit(f"Error: {e}")
