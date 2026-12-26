"""Keeps a copy of each table before a move, and compares each stored value after it.

A count of the rows does not see an emptied column. The copy is in a schema of its own in the same database, so the
comparison is a query, and a difference has the table, the column, the key of a row, and both values.
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass

SCHEMA = "upgrade_test"

# The services change these columns themselves, also without an upgrade.
MOVING = {
    "api_keys": {"last_used_at"},
    "domains": {"first_click_at"},
    "claim_codes": {"consumed_at"},
    "webhook_deliveries": {"attempt", "status", "next_attempt_at", "last_error", "response_code", "delivered_at"},
    "signing_keys": {"not_after", "is_current", "private_key_encrypted"},
    "idempotency_records": {"response_status", "response_body", "expires_at"},
    "analytics_rollup_state": {"covered_through", "covered_from", "updated_at"},
    "click_rollup_hourly": {"updated_at", "clicks"},
    "click_rollup_daily": {"updated_at", "clicks"},
    "install_rollup_hourly": {"updated_at", "installs", "attributed", "conversions", "conversion_value"},
    "install_rollup_daily": {"updated_at", "installs", "attributed", "conversions", "conversion_value"},
    "attribution_quality_daily": {"updated_at", "matches", "confidence_sum"},
}

# A column or a table that a release removes on purpose: "<table>.<column>" or "<table>", and where the changelog says so.
REMOVED: dict[str, str] = {}

_TABLES = """
SELECT json_agg(t ORDER BY t->>'name') FROM (
  SELECT json_build_object('name', c.relname,
           'columns', (SELECT json_agg(a.attname ORDER BY a.attnum) FROM pg_attribute a
                        WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped),
           'key', (SELECT json_agg(a.attname ORDER BY array_position(i.indkey::int2[], a.attnum)) FROM pg_index i
                     JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = ANY (i.indkey::int2[])
                    WHERE i.indrelid = c.oid AND i.indisprimary)) AS t
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
   WHERE n.nspname = '{schema}' AND c.relkind IN ('r', 'p') AND NOT c.relispartition) s;
"""


@dataclass(frozen=True)
class Difference:
    table: str
    text: str

    def __str__(self) -> str:
        return f"{self.table}: {self.text}"


def _name(identifier: str) -> str:
    return '"' + identifier.replace('"', '""') + '"'


def tables(sql, schema: str = "public") -> dict[str, dict]:
    found = json.loads(sql(_TABLES.format(schema=schema)) or "null") or []
    return {table["name"]: table for table in found}


def take(sql) -> dict[str, dict]:
    """Copies each table of the schema `public`. Returns the tables with their columns and keys."""
    found = tables(sql)
    assert found, "the schema public has no table"
    script = [f"DROP SCHEMA IF EXISTS {SCHEMA} CASCADE;", f"CREATE SCHEMA {SCHEMA};"]
    script += [f"CREATE TABLE {SCHEMA}.{_name(name)} AS TABLE public.{_name(name)};" for name in found]
    sql("BEGIN ISOLATION LEVEL REPEATABLE READ;\n" + "\n".join(script) + "\nCOMMIT;")
    return found


def compare(sql, before: dict[str, dict]) -> list[Difference]:
    """Each value that is not the same anymore. A new row, a new column and a new table are no difference."""
    now = tables(sql)
    differences: list[Difference] = []
    queries: dict[str, str] = {}
    for name, table in before.items():
        if name not in now:
            if name not in REMOVED:
                differences.append(Difference(name, "the table does not exist anymore"))
            continue
        gone = [column for column in table["columns"] if column not in now[name]["columns"]]
        differences += [
            Difference(name, f"the column {column} does not exist anymore")
            for column in gone
            if f"{name}.{column}" not in REMOVED
        ]
        if not table["key"] or any(column in gone for column in table["key"]):
            differences.append(Difference(name, "there is no key to compare the rows"))
            continue
        values = [
            column
            for column in table["columns"]
            if column not in gone and column not in table["key"] and column not in MOVING.get(name, ())
        ]
        queries[name] = _comparison(name, table["key"], values)
    # One call for all tables: each query answers with one line.
    for name, line in zip(queries, sql("\n".join(queries.values())).splitlines(), strict=True):
        differences += [Difference(name, _text(row)) for row in json.loads(line)]
    return differences


def _comparison(name: str, key: list[str], values: list[str]) -> str:
    """A query for the lost rows and for each changed column of one table."""
    join = " AND ".join(f"o.{_name(column)} = n.{_name(column)}" for column in key)
    where_key = " || ' ' || ".join(f"o.{_name(column)}::text" for column in key)
    source = f"FROM {SCHEMA}.{_name(name)} o LEFT JOIN public.{_name(name)} n ON {join}"
    queries = [
        f"SELECT '' AS col, count(*) AS rows, min({where_key}) AS example, NULL AS old, NULL AS new {source} WHERE n.{_name(key[0])} IS NULL"
    ]
    queries += [
        f"SELECT '{column}', count(*), min({where_key}), (array_agg(left(o.{_name(column)}::text, 120) ORDER BY {where_key}))[1], "
        f"(array_agg(left(coalesce(n.{_name(column)}::text, 'NULL'), 120) ORDER BY {where_key}))[1] {source} "
        f"WHERE n.{_name(key[0])} IS NOT NULL AND o.{_name(column)}::text IS DISTINCT FROM n.{_name(column)}::text"
        for column in values
    ]
    return "SELECT coalesce(jsonb_agg(d), '[]') FROM (" + " UNION ALL ".join(queries) + ") d WHERE d.rows > 0;"


def _text(row: dict) -> str:
    if row["col"] == "":
        return f"{row['rows']} rows are lost, for example {row['example']}"
    text = f"{row['col']} changed in {row['rows']} rows, for example {row['example']}"
    if re.search("secret|encrypted|hash", row["col"]):  # the log is public, and these values say nothing to a reader
        return text
    return f"{text}: {row['old']!r} is now {row['new']!r}"
