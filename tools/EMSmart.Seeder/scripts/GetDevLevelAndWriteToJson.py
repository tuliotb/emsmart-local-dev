#!/usr/bin/env python3
"""
Export reviewed dev/stage reference data tables to one JSON file per table.

This is intentionally manifest/config driven and fail-closed:
- every table and column must be explicitly listed in EXPORT_TABLES below
- SELECT * is never used
- table/column names matching PHI/PII-risk patterns are blocked unless an
  explicit reviewed exception is present in this script
- only dev and stage source environments are accepted; production is never allowed
- every exported row is scanned for high-confidence sensitive values
- the database session is set read-only

Install one PostgreSQL driver if needed:
    python -m pip install "psycopg[binary]"

Example:
    python tools/EMSmart.Seeder/scripts/GetDevLevelAndWriteToJson.py \
      --connection-string "$REFDATA_STAGE_CONNECTION" \
      --source-environment stage \
      --output tools/EMSmart.Seeder/reference-data/stage-current \
      --overwrite
"""

from __future__ import annotations

import argparse
import base64
import datetime as dt
import decimal
import hashlib
import json
import os
import re
import shutil
import sys
import uuid
from pathlib import Path
from typing import Any, Iterable

DEFAULT_SCHEMA = "public"
EXPORT_STAGING_ROOT = Path(__file__).resolve().parents[1] / "reference-data" / "stage-current"
DEFAULT_OUTPUT_DIR = str(EXPORT_STAGING_ROOT)
CONNECTION_ENV_VARS = (
    "REFDATA_CONNECTION",
    "REFDATA_STAGE_CONNECTION",
    "REFDATA_DEV_CONNECTION",
    "DEV_LEVEL_CONNECTION",
)

# Keep this as the single reviewed config for the MVP. Add tables here only after
# reviewing the table purpose and every included column.
EXPORT_TABLES: list[dict[str, Any]] = [
    # Core lookup/reference tables
    # {
    #     "table": "notification_type",
    #     "include_columns": ["id", "name", "is_enabled"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    # },
    # {
    #     "table": "response_type",
    #     "include_columns": ["id", "name", "category", "is_enabled"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    # },
    # {
    #     "table": "location_type",
    #     "include_columns": ["id", "name", "default_modifier", "is_enabled", "integration_id"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    # },
    # {
    #     "table": "encounter_note_category",
    #     "include_columns": ["id", "name", "type", "is_enabled"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    #     "review_note": "Lookup category table; excludes free-text note content and response columns.",
    # },
    # {
    #     "table": "cancel_encounter_reason",
    #     "include_columns": ["id", "name", "is_enabled"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    #     "review_note": "Lookup reason table; contains no encounter row data.",
    # },
    # {
    #     "table": "uncancel_encounter_reason",
    #     "include_columns": ["id", "name", "is_enabled"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    #     "review_note": "Lookup reason table; contains no encounter row data.",
    # },
    # {
    #     "table": "credit_type",
    #     "include_columns": ["id", "name", "is_enabled", "integration_id"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    # },
    # {
    #     "table": "denial_category",
    #     "include_columns": ["id", "name", "is_enabled"],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    # },
    # {
    #     "table": "denial_code",
    #     "include_columns": [
    #         "id",
    #         "code",
    #         "description",
    #         "denial_category_id",
    #         "claims_denial_code_override",
    #         "is_zero_payment_triggered",
    #         "is_enabled",
    #     ],
    #     "where": "is_enabled = true",
    #     "order_by": ["id"],
    #     "review_note": "claims_denial_code_override is a static denial-code mapping, not claim history.",
    # },
    {
        "table": "remark_code",
        "include_columns": ["id", "code", "description", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "charge_category",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "charge_type",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "level_of_service",
        "include_columns": ["id", "name", "is_enabled", "is_applied_to_all_providers"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "hcpcs_code",
        "include_columns": ["id", "code", "description"],
        "order_by": ["id"],
    },
    {
        "table": "diagnosis",
        "include_columns": [
            "id",
            "icd10_code",
            "description",
            "policy_description",
            "effective_on_date",
            "effective_until_date",
            "integration_id",
        ],
        "order_by": ["id"],
    },
    {
        "table": "taxonomy",
        "include_columns": ["id", "code", "description"],
        "order_by": ["id"],
    },
    {
        "table": "processing_center",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "payor_type",
        "include_columns": ["id", "name", "payment_source_code", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "payor_financial_class",
        "include_columns": ["id", "name", "is_enabled", "integration_id"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "payor_parent_organization",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "collection_agency",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "clearinghouse",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "epcr_vendor",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "vehicle_type",
        "include_columns": ["id", "name", "nemsis_v3_value", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "submission_type",
        "include_columns": ["id", "name", "output_format", "settings", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
        "review_note": "settings is submission config JSON; review before enabling in committed bundles.",
    },
    {
        "table": "step",
        "include_columns": ["id", "name", "is_enabled"],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },
    {
        "table": "track",
        "include_columns": [
            "id",
            "name",
            "type",
            "is_enabled",
            "is_time_payment_track",
            "is_statement_never_sent",
            "is_applied_to_all_providers",
            "is_encounter_moved_to_the_next_track",
            "after_number_of_days",
            "next_track_id",
            "is_interest_charge_added",
            "interest_charge_id",
            "annual_percentage_rate",
            "accrue_from",
            "integration_id",
            "is_excluded_from_reporting_division",
        ],
        "where": "is_enabled = true",
        "order_by": ["id"],
        "review_note": "workflow config only; *_encounter_* column is a flag, not encounter data.",
    },
    {
        "table": "track_step_configuration",
        "include_columns": [
            "id",
            "track_id",
            "order",
            "after_number_of_days",
            "step_id",
            "is_aging_reset",
            "is_set_in_collections",
            "is_set_in_wage_garnishment",
            "is_set_in_debt_set_off",
            "is_encounter_for_submission_type_queued",
            "submission_type_id",
            "is_interest_charge_added",
            "letter_code_1",
            "letter_code_2",
            "additional_modifier",
        ],
        "order_by": ["track_id", "order", "id"],
        "review_note": "workflow config only; excludes message_id to avoid note/template dependencies.",
    },
    {
        "table": "charge",
        "include_columns": [
            "id",
            "general_description",
            "billing_description",
            "hcpcs_code_id",
            "charge_type_id",
            "charge_category_id",
            "system_code",
            "is_mileage_quantity_auto_updated",
            "is_applied_to_all_providers",
            "is_enabled",
        ],
        "where": "is_enabled = true",
        "order_by": ["id"],
    },

    # Conditional business reference data. Columns intentionally exclude contact,
    # address, phone, email, notes, and person-level fields.
    {
        "table": "payor",
        "include_columns": [
            "id",
            "internal_name",
            "external_name",
            "effective_on_date",
            "effective_until_date",
            "payor_type_id",
            "payor_financial_class_id",
            "payor_parent_organization_id",
            "integration_id",
            "is_enabled",
            "is_advanced_verification_required",
            "is_self_pay",
            "is_policy_number_required",
            "is_policy_number_unique",
            "is_guarantor_required",
            "is_release_signature_information_required",
            "is_assignment_benefits_signature_required",
            "is_default_assignment_payment_accepted",
            "is_pcs_on_file_required",
            "is_prior_authorization_required",
            "is_origin_zip_in_prior_auth",
            "is_clearinghouse_settings_enabled",
            "is_quantity_restricted",
            "is_auto_posting_enabled",
            "is_ivr_eligible",
            "is_fractional_mileage_accepted",
            "accept_fractional_mileage_as_of_dos_date",
            "minimum_mileage",
            "maximum_mileage",
            "primary_professional_track_id",
            "secondary_professional_track_id",
            "primary_institutional_track_id",
            "secondary_institutional_track_id",
            "is_policy_number_mask_applied",
            "policy_number_mask",
            "is_group_number_mask_applied",
            "group_number_mask",
            "group_number_requirement",
            "policy_number_prefix",
            "group_number_prefix",
            "is_charge_lumped",
            "charges_to_be_lumped",
            "is_charge_combined",
            "charges_to_be_combined",
            "is_charge_combined_by_hcpcs_code",
            "charge_hcpcs_to_be_combined",
        ],
        "where": "is_enabled = true",
        "order_by": ["id"],
        "review_note": "Conditional business reference data; excludes payor address/contact columns.",
    },
    {
        "table": "payor_clearinghouse",
        "include_columns": [
            "id",
            "payor_id",
            "clearinghouse_id",
            "clearinghouse_payor_id",
            "primary_professional_track_id",
            "secondary_professional_track_id",
            "primary_institutional_track_id",
            "secondary_institutional_track_id",
        ],
        "order_by": ["id"],
    },
    {
        "table": "payor_modifier_override",
        "include_columns": ["id", "payor_id", "location_type_id", "modifier"],
        "order_by": ["id"],
    },
    {
        "table": "charge_payor_setting",
        "include_columns": ["id", "charge_id", "payor_id", "override_hcpcs_code"],
        "order_by": ["id"],
    },
]

# Fail-closed safety patterns. Keep broad where risk is high; add explicit reviewed
# exceptions below only for static lookup/config tables and columns.
BLOCKED_TABLE_PATTERNS = [
    "patient",
    "encounter",
    "claim",
    "coverage",
    "eligibility",
    "audit",
    "message",
    "document",
    "attachment",
    "returned_mail",
    "admin_note",
    "import_log",
    "export_request",
    "notification",  # notification_type is explicitly excepted below
    "work_queue",
    "debt_setoff_batch",
    "credit_batch",
    "credit_transaction",
    "unapplied_transaction",
    "non_postable_transaction",
]

BLOCKED_COLUMN_PATTERNS = [
    "patient",
    "person",
    "subscriber",
    "member",
    "ssn",
    "dob",
    "birth",
    "phone",
    "email",
    "address",
    "note",
    "comment",
    "document",
    "payload",
    "response",
    "narrative",
    "encounter",
    "claim",
]

EXPLICIT_TABLE_EXCEPTIONS: dict[str, str] = {
    "notification_type": "Static lookup type table; not notification rows.",
    "encounter_note_category": "Static lookup category table; excludes note content.",
    "cancel_encounter_reason": "Static lookup reason table; no encounter data.",
    "uncancel_encounter_reason": "Static lookup reason table; no encounter data.",
}

EXPLICIT_COLUMN_EXCEPTIONS: dict[str, str] = {
    "denial_code.claims_denial_code_override": "Static denial code mapping, not claim history.",
    "track.is_encounter_moved_to_the_next_track": "Workflow flag, not encounter data.",
    "track_step_configuration.is_encounter_for_submission_type_queued": "Workflow flag, not encounter data.",
}

SENSITIVE_VALUE_PATTERNS: list[tuple[str, re.Pattern[str]]] = [
    ("email", re.compile(r"\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", re.IGNORECASE)),
    ("ssn", re.compile(r"\b\d{3}-\d{2}-\d{4}\b")),
    ("phone", re.compile(r"\b(?:\+?1[-.\s]?)?\(?\d{3}\)?[-.\s]\d{3}[-.\s]\d{4}\b")),
]

IDENTIFIER_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
DANGEROUS_WHERE_RE = re.compile(
    r"(;|--|/\*|\*/|\b(insert|update|delete|drop|alter|truncate|copy|create|grant|revoke|vacuum|call|do)\b)",
    re.IGNORECASE,
)


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Export reviewed EMSmart dev/stage reference data to JSON files.")
    parser.add_argument("--connection-string", help="PostgreSQL connection string. Env fallback: " + ", ".join(CONNECTION_ENV_VARS))
    parser.add_argument("--source-environment", default="dev", help="Source environment: dev or stage. All other environments are refused.")
    parser.add_argument("--output", default=DEFAULT_OUTPUT_DIR, help=f"Output directory. Default: {DEFAULT_OUTPUT_DIR}")
    parser.add_argument("--schema", default=DEFAULT_SCHEMA, help=f"Default schema for unqualified tables. Default: {DEFAULT_SCHEMA}")
    parser.add_argument("--table", action="append", dest="tables", help="Optional table name to export. Repeat to export a subset.")
    parser.add_argument("--overwrite", action="store_true", help="Allow overwriting an existing output directory.")
    parser.add_argument("--dry-run", action="store_true", help="Validate static config and print selected tables without connecting/exporting.")
    parser.add_argument("--batch-size", type=int, default=1000, help="Rows fetched per batch. Default: 1000")
    return parser.parse_args()


def import_driver() -> tuple[str, Any]:
    try:
        import psycopg  # type: ignore

        return "psycopg3", psycopg
    except ImportError:
        pass

    try:
        import psycopg2  # type: ignore

        return "psycopg2", psycopg2
    except ImportError as exc:
        raise SystemExit(
            "Missing PostgreSQL Python driver. Install one with:\n"
            "  python -m pip install \"psycopg[binary]\"\n"
            "or:\n"
            "  python -m pip install psycopg2-binary"
        ) from exc


def resolve_connection_string(cli_value: str | None) -> str | None:
    if cli_value:
        return cli_value
    for env_var in CONNECTION_ENV_VARS:
        value = os.environ.get(env_var)
        if value:
            return value
    return None


def parse_dotnet_connection_string(connection_string: str) -> dict[str, str] | str:
    """Convert Npgsql/.NET semicolon connection strings to psycopg kwargs.

    URL/conninfo strings are returned as-is.
    """
    if ";" not in connection_string or "=" not in connection_string:
        return connection_string

    key_map = {
        "host": "host",
        "server": "host",
        "port": "port",
        "database": "dbname",
        "db": "dbname",
        "username": "user",
        "user id": "user",
        "userid": "user",
        "user": "user",
        "password": "password",
        "pwd": "password",
        "ssl mode": "sslmode",
        "sslmode": "sslmode",
        "timeout": "connect_timeout",
        "command timeout": "connect_timeout",
    }

    result: dict[str, str] = {}
    for raw_part in connection_string.split(";"):
        part = raw_part.strip()
        if not part:
            continue
        if "=" not in part:
            continue
        key, value = part.split("=", 1)
        normalized_key = key.strip().lower()
        mapped_key = key_map.get(normalized_key)
        if mapped_key and value.strip():
            result[mapped_key] = value.strip()
    return result


def connect(connection_string: str) -> Any:
    _, driver = import_driver()
    parsed = parse_dotnet_connection_string(connection_string)
    if isinstance(parsed, dict):
        return driver.connect(**parsed)
    return driver.connect(parsed)


def validate_identifier(identifier: str, label: str) -> None:
    if not IDENTIFIER_RE.match(identifier):
        raise ValueError(f"Invalid {label} identifier: {identifier!r}")


def quote_identifier(identifier: str) -> str:
    validate_identifier(identifier, "SQL")
    return '"' + identifier.replace('"', '""') + '"'


def normalize_config(config: dict[str, Any], default_schema: str) -> dict[str, Any]:
    raw_table = config["table"]
    if "." in raw_table:
        schema, table = raw_table.split(".", 1)
    else:
        schema, table = config.get("schema", default_schema), raw_table

    validate_identifier(schema, "schema")
    validate_identifier(table, "table")

    columns = list(config.get("include_columns") or [])
    if not columns:
        raise ValueError(f"{raw_table}: include_columns is required and cannot be empty")
    for column in columns:
        validate_identifier(column, f"column for {raw_table}")

    order_by = list(config.get("order_by") or [columns[0]])
    for column in order_by:
        validate_identifier(column, f"order_by column for {raw_table}")

    where = config.get("where")
    if where:
        validate_where_clause(where, raw_table)

    normalized = dict(config)
    normalized["schema"] = schema
    normalized["table"] = table
    normalized["qualified_name"] = f"{schema}.{table}"
    normalized["include_columns"] = columns
    normalized["order_by"] = order_by
    normalized["file_name"] = config.get("file_name") or (f"{table}.json" if schema == DEFAULT_SCHEMA else f"{schema}.{table}.json")
    return normalized


def validate_where_clause(where: str, table: str) -> None:
    if DANGEROUS_WHERE_RE.search(where):
        raise ValueError(f"{table}: where clause contains a blocked token: {where!r}")


def contains_blocked_pattern(name: str, patterns: Iterable[str]) -> str | None:
    lowered = name.lower()
    for pattern in patterns:
        if pattern.lower() in lowered:
            return pattern
    return None


def validate_safety(table_config: dict[str, Any]) -> list[dict[str, str]]:
    table = table_config["table"]
    exceptions_used: list[dict[str, str]] = []

    table_match = contains_blocked_pattern(table, BLOCKED_TABLE_PATTERNS)
    if table_match:
        reason = EXPLICIT_TABLE_EXCEPTIONS.get(table)
        if not reason:
            raise ValueError(f"{table}: blocked table pattern {table_match!r}; add only after explicit safety review")
        exceptions_used.append({"type": "table", "name": table, "pattern": table_match, "reason": reason})

    for column in table_config["include_columns"]:
        column_match = contains_blocked_pattern(column, BLOCKED_COLUMN_PATTERNS)
        if not column_match:
            continue
        qualified_column = f"{table}.{column}"
        reason = EXPLICIT_COLUMN_EXCEPTIONS.get(qualified_column)
        if not reason:
            raise ValueError(f"{qualified_column}: blocked column pattern {column_match!r}; remove or add explicit reviewed exception")
        exceptions_used.append({"type": "column", "name": qualified_column, "pattern": column_match, "reason": reason})

    return exceptions_used


def selected_table_configs(args: argparse.Namespace) -> list[dict[str, Any]]:
    requested = {name.lower() for name in args.tables or []}
    configs = []
    file_names: set[str] = set()
    all_exceptions: list[dict[str, str]] = []

    for config in EXPORT_TABLES:
        if config.get("enabled", True) is False:
            continue
        normalized = normalize_config(config, args.schema)
        if requested and normalized["table"].lower() not in requested and normalized["qualified_name"].lower() not in requested:
            continue
        all_exceptions.extend(validate_safety(normalized))
        if normalized["file_name"] in file_names:
            raise ValueError(f"Duplicate output file name configured: {normalized['file_name']}")
        file_names.add(normalized["file_name"])
        configs.append(normalized)

    if requested:
        found = {c["table"].lower() for c in configs} | {c["qualified_name"].lower() for c in configs}
        missing = sorted(requested - found)
        if missing:
            raise ValueError(f"Requested table(s) not in EXPORT_TABLES: {', '.join(missing)}")

    return configs


def validate_output_dir(requested_output: str) -> Path:
    requested = Path(requested_output).expanduser()
    resolved = requested.resolve(strict=False)
    staging_root = EXPORT_STAGING_ROOT.resolve(strict=False)

    if resolved != staging_root and staging_root not in resolved.parents:
        raise ValueError(
            f"Refusing export outside ignored staging area {staging_root}; requested {resolved}. "
            "Curated reference-data bundles must be produced by a separate review step."
        )

    current = requested if requested.is_absolute() else Path.cwd() / requested
    for candidate in (current, *current.parents):
        if candidate.exists() and candidate.is_symlink():
            raise ValueError(f"Refusing symlinked export path: {candidate}")
        if candidate == staging_root.parent:
            break

    return resolved


def prepare_output_dir(output_dir: Path, overwrite: bool) -> None:
    if output_dir.exists():
        if not overwrite and any(output_dir.iterdir()):
            raise FileExistsError(f"Output directory exists and is not empty: {output_dir}. Use --overwrite to replace it.")
        if overwrite:
            shutil.rmtree(output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)


def validate_database_schema(conn: Any, table_config: dict[str, Any]) -> None:
    with conn.cursor() as cursor:
        cursor.execute(
            """
            SELECT column_name
            FROM information_schema.columns
            WHERE table_schema = %s AND table_name = %s
            """,
            (table_config["schema"], table_config["table"]),
        )
        existing_columns = {row[0] for row in cursor.fetchall()}

    if not existing_columns:
        raise ValueError(f"{table_config['qualified_name']}: table not found or no visible columns")

    missing_columns = [column for column in table_config["include_columns"] if column not in existing_columns]
    if missing_columns:
        raise ValueError(f"{table_config['qualified_name']}: missing column(s): {', '.join(missing_columns)}")


def build_select_sql(table_config: dict[str, Any]) -> str:
    columns_sql = ", ".join(quote_identifier(column) for column in table_config["include_columns"])
    table_sql = f"{quote_identifier(table_config['schema'])}.{quote_identifier(table_config['table'])}"
    sql = f"SELECT {columns_sql} FROM {table_sql}"
    if table_config.get("where"):
        sql += f" WHERE {table_config['where']}"
    if table_config.get("order_by"):
        order_sql = ", ".join(quote_identifier(column) for column in table_config["order_by"])
        sql += f" ORDER BY {order_sql}"
    return sql


def json_default(value: Any) -> Any:
    if isinstance(value, (dt.datetime, dt.date, dt.time)):
        return value.isoformat()
    if isinstance(value, decimal.Decimal):
        return str(value)
    if isinstance(value, uuid.UUID):
        return str(value)
    if isinstance(value, (bytes, bytearray, memoryview)):
        return base64.b64encode(bytes(value)).decode("ascii")
    return str(value)


def find_sensitive_value(value: Any) -> str | None:
    if value is None:
        return None
    if isinstance(value, dict):
        for nested_value in value.values():
            finding = find_sensitive_value(nested_value)
            if finding:
                return finding
        return None
    if isinstance(value, (list, tuple)):
        for nested_value in value:
            finding = find_sensitive_value(nested_value)
            if finding:
                return finding
        return None

    text = str(value)
    stripped = text.strip()
    if re.fullmatch(r"\d{9}", stripped):
        return "ssn"
    if re.fullmatch(r"(?:1)?\d{10}", stripped):
        return "phone"

    for label, pattern in SENSITIVE_VALUE_PATTERNS:
        if pattern.search(text):
            return label
    return None


def scan_row_for_sensitive_values(table_name: str, row_number: int, row: dict[str, Any]) -> None:
    for column, value in row.items():
        finding = find_sensitive_value(value)
        if finding:
            raise ValueError(
                f"{table_name}: high-confidence {finding} value detected at row {row_number}, column {column!r}. "
                "Remove the column/table from EXPORT_TABLES or inspect the source data."
            )


def description_names(description: Any) -> list[str]:
    names = []
    for item in description:
        name = getattr(item, "name", None)
        if name is None:
            name = item[0]
        names.append(name)
    return names


def prepare_export_row(table_name: str, row_number: int, column_names: list[str], raw_row: Any) -> dict[str, Any]:
    row = dict(zip(column_names, raw_row))
    scan_row_for_sensitive_values(table_name, row_number, row)
    return row


def export_table(conn: Any, table_config: dict[str, Any], output_dir: Path, batch_size: int) -> dict[str, Any]:
    output_path = output_dir / table_config["file_name"]
    temp_path = output_path.with_suffix(output_path.suffix + ".tmp")
    sql = build_select_sql(table_config)
    row_count = 0

    try:
        with conn.cursor() as cursor:
            cursor.execute(sql)
            column_names = description_names(cursor.description)

            with temp_path.open("w", encoding="utf-8") as handle:
                handle.write("[\n")
                first = True

                while True:
                    rows = cursor.fetchmany(batch_size)
                    if not rows:
                        break
                    for raw_row in rows:
                        row_count += 1
                        row = prepare_export_row(table_config["qualified_name"], row_count, column_names, raw_row)
                        if not first:
                            handle.write(",\n")
                        first = False
                        handle.write("  ")
                        handle.write(json.dumps(row, ensure_ascii=False, default=json_default))

                handle.write("\n]\n")

        temp_path.replace(output_path)
    except Exception:
        if temp_path.exists():
            temp_path.unlink()
        raise

    return {
        "table": table_config["qualified_name"],
        "file": table_config["file_name"],
        "rowCount": row_count,
        "columns": table_config["include_columns"],
        "where": table_config.get("where"),
        "orderBy": table_config.get("order_by"),
        "sha256": sha256_file(output_path),
        "reviewNote": table_config.get("review_note"),
    }


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def write_json(path: Path, payload: Any) -> None:
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False, default=json_default) + "\n", encoding="utf-8")


def begin_read_only_transaction_and_validate_target(conn: Any, source_environment: str) -> dict[str, Any]:
    conn.rollback()
    with conn.cursor() as cursor:
        cursor.execute("BEGIN TRANSACTION READ ONLY")
        cursor.execute(
            "SELECT current_database(), COALESCE(inet_server_addr()::text, ''), "
            "COALESCE(inet_server_port(), 0), current_setting('transaction_read_only')"
        )
        database_name, server_address, server_port, read_only = cursor.fetchone()

    identity = f"{database_name} {server_address}".lower()
    if any(marker in identity for marker in ("prod", "production", "preprod")):
        raise ValueError(
            f"Refusing export from production-like connected target: database={database_name!r}, server={server_address!r}."
        )
    if not any(marker in identity for marker in ("dev", "stage", "staging", "test", "local", "localhost")):
        raise ValueError(
            "Refusing export because the connected database/server identity is not explicitly marked dev, stage, test, or local: "
            f"database={database_name!r}, server={server_address!r}."
        )
    if read_only.lower() != "on":
        raise ValueError("Refusing export because the active database transaction is not read-only.")

    return {
        "database": database_name,
        "server": server_address,
        "port": server_port,
        "sourceEnvironmentLabel": source_environment,
        "transactionReadOnly": True,
    }


def main() -> int:
    args = parse_args()

    if args.batch_size <= 0:
        raise ValueError("--batch-size must be greater than zero")

    source_environment = args.source_environment.strip().lower()
    if source_environment not in {"dev", "stage"}:
        raise ValueError("Refusing export: --source-environment must be dev or stage.")

    configs = selected_table_configs(args)
    if not configs:
        raise ValueError("No tables selected for export")

    print(f"Selected {len(configs)} table(s):")
    for config in configs:
        print(f"  - {config['qualified_name']} -> {config['file_name']}")

    if args.dry_run:
        print("Dry run only; no database connection or files written.")
        return 0

    connection_string = resolve_connection_string(args.connection_string)
    if not connection_string:
        raise ValueError(
            "No connection string provided. Use --connection-string or one of: " + ", ".join(CONNECTION_ENV_VARS)
        )

    output_dir = validate_output_dir(args.output)
    prepare_output_dir(output_dir, args.overwrite)

    manifest: dict[str, Any] = {
        "version": 1,
        "sourceEnvironment": source_environment,
        "exportedAtUtc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "script": Path(__file__).name,
        "tables": [],
        "safety": {
            "rowScanEnabled": True,
            "blockedTablePatterns": BLOCKED_TABLE_PATTERNS,
            "blockedColumnPatterns": BLOCKED_COLUMN_PATTERNS,
            "tableExceptions": EXPLICIT_TABLE_EXCEPTIONS,
            "columnExceptions": EXPLICIT_COLUMN_EXCEPTIONS,
        },
    }

    scanner_report: dict[str, Any] = {
        "status": "passed",
        "scannedAtUtc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "rowScanEnabled": True,
        "findings": [],
    }

    conn = connect(connection_string)
    try:
        manifest["connectedTarget"] = begin_read_only_transaction_and_validate_target(conn, source_environment)

        for config in configs:
            validate_database_schema(conn, config)

        for config in configs:
            print(f"Exporting {config['qualified_name']}...")
            table_manifest = export_table(
                conn=conn,
                table_config=config,
                output_dir=output_dir,
                batch_size=args.batch_size,
            )
            manifest["tables"].append(table_manifest)
            print(f"  wrote {table_manifest['rowCount']} row(s) to {table_manifest['file']}")

        write_json(output_dir / "scanner-report.json", scanner_report)
        manifest["scannerReport"] = "scanner-report.json"
        write_json(output_dir / "manifest.json", manifest)
    except Exception as exc:
        scanner_report["status"] = "failed"
        scanner_report["findings"].append({"error": str(exc)})
        try:
            write_json(output_dir / "scanner-report.json", scanner_report)
        except Exception:
            pass
        raise
    finally:
        try:
            conn.rollback()
        finally:
            conn.close()

    print(f"Wrote manifest: {output_dir / 'manifest.json'}")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except KeyboardInterrupt:
        print("Interrupted", file=sys.stderr)
        raise SystemExit(130)
    except Exception as exc:
        print(f"Error: {exc}", file=sys.stderr)
        raise SystemExit(1)
