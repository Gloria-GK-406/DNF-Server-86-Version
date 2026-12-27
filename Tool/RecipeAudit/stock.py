"""Join a closed SQLite backup to RecipeAudit without exporting player identities."""
import argparse
import csv
import sqlite3
import struct
from collections import Counter
from contextlib import closing
from pathlib import Path


def inventory(snapshot, recipes, at):
    # Never read a live database or replay a possibly incomplete WAL in a backup.
    if any(Path(str(snapshot) + tail).exists() for tail in ("-wal", "-shm", "-journal")):
        raise ValueError("Provide a closed single-file SQLite backup.")
    totals = Counter()
    with closing(sqlite3.connect(snapshot.resolve(strict=True).as_uri() + "?mode=ro&immutable=1", uri=True)) as db:
        db.execute("PRAGMA query_only = ON")
        for scope, space, item, count, core in db.execute("""
            SELECT s.owner_scope, s.list_type, s.id, s.count, i.item_core
            FROM item_slots s LEFT JOIN items i ON s.core_uid = i.item_uid
            WHERE s.kind = 'template'
        """):
            if item not in recipes:
                continue
            if not core or len(core) != 82 or count < 1 or struct.unpack_from("<ii", core, 1) != (item, count):
                raise ValueError(f"Inconsistent stored drawing {item}")
            # InventoryItemCore.Encode + ItemLifetime.Of. A drawing is never an avatar.
            deadline = struct.unpack_from("<i", core, 41)[0]
            totals[item, scope, space, "expired" if deadline and deadline <= at else "unexpired"] += count
    return totals


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("snapshot", type=Path)
    parser.add_argument("recipes", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--at", type=int, required=True, help="Unix seconds at the snapshot cutoff")
    args = parser.parse_args()
    with args.recipes.open(encoding="utf-8-sig", newline="") as source:
        recipes = {int(row["id"]): row for row in csv.DictReader(source)}
    if not recipes:
        raise ValueError("Empty drawing census")
    totals = inventory(args.snapshot, recipes, args.at)
    with args.output.open("x", encoding="utf-8-sig", newline="") as target:
        writer = csv.writer(target)
        writer.writerow(("id", "scope", "list", "deadlineStatus", "count", "route", "issues", "asOf"))
        for key, count in sorted(totals.items()):
            row = recipes[key[0]]
            writer.writerow((*key, count, row["route"], row["issues"], args.at))
    print(f"{len({key[0] for key in totals})} drawing types, {sum(totals.values())} copies")


if __name__ == "__main__":
    main()
