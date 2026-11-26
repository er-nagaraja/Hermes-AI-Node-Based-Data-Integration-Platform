#!/usr/bin/env python3
"""Generates a synthetic SQLite customer dataset matching Hermes_PoC_Architecture.md Section 5."""

import pathlib
import sqlite3

OUT_PATH = pathlib.Path(__file__).with_name("customers_sample.db")
if OUT_PATH.exists():
    OUT_PATH.unlink()

conn = sqlite3.connect(OUT_PATH)
try:
    cur = conn.cursor()
    cur.execute(
        """
        CREATE TABLE customers (
            id INTEGER PRIMARY KEY,
            first_name TEXT NOT NULL,
            last_name TEXT NOT NULL,
            email TEXT,
            created_at TEXT NOT NULL
        );
        """
    )

    rows = [
        (1, "Ada", "Lovelace", "ADA.LOVELACE@EXAMPLE.COM", "2026-11-01T09:15:00Z"),
        (2, "Alan", "Turing", "Alan.Turing@Example.com", "2026-11-02T10:30:00Z"),
        (3, "Grace", "Hopper", "   ", "2026-11-03T11:45:00Z"),
        (4, "Katherine", "Johnson", "KATHERINE.JOHNSON@NASA.EXAMPLE", "2026-11-04T14:20:00Z"),
        (5, "Linus", "Torvalds", None, "2026-11-05T16:05:00Z"),
        (6, "Margaret", "Hamilton", "Margaret.Hamilton@Apollo.Example", "2026-11-06T08:00:00Z"),
        (7, "Tim", "Berners-Lee", "TIMBL@W3C.EXAMPLE", "2026-11-07T12:10:00Z"),
        (8, "Barbara", "Liskov", "barbara.liskov@mit.example", "2026-11-08T15:40:00Z"),
    ]
    cur.executemany(
        "INSERT INTO customers (id, first_name, last_name, email, created_at) VALUES (?, ?, ?, ?, ?);",
        rows,
    )
    conn.commit()
finally:
    conn.close()

print(f"Generated {OUT_PATH} ({OUT_PATH.stat().st_size} bytes)")
