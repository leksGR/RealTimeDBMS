"""C ABI integration test for failed explicit transaction semantics.

Usage:
    python tests/transaction_failed_state.py path/to/MyDBMS.Native.dll

The same script also accepts a shared-library path on Linux/macOS test hosts.
"""
from __future__ import annotations

import ctypes
import json
import os
import sys
import tempfile
from pathlib import Path


if len(sys.argv) != 2:
    raise SystemExit("Usage: python transaction_failed_state.py <MyDBMS.Native library path>")

library_path = Path(sys.argv[1]).resolve()
if not library_path.is_file():
    raise SystemExit(f"Native library not found: {library_path}")

lib = ctypes.CDLL(str(library_path))
Handle = ctypes.c_void_p


def bind(name: str, argtypes: list[object]):
    function = getattr(lib, name)
    function.argtypes = argtypes
    function.restype = ctypes.c_int
    return function


create = bind("mdb_create", [ctypes.c_char_p, ctypes.POINTER(Handle)])
close = bind("mdb_close", [Handle])
create_table = bind("mdb_create_table", [Handle, ctypes.c_char_p])
insert = bind("mdb_insert_record", [Handle, ctypes.c_char_p, ctypes.c_char_p])
begin = bind("mdb_begin", [Handle, ctypes.c_int])
commit = bind("mdb_commit", [Handle])
rollback = bind("mdb_rollback", [Handle])
get_state = bind("mdb_get_transaction_state", [Handle, ctypes.c_char_p, ctypes.c_int, ctypes.POINTER(ctypes.c_int)])
get_error = bind("mdb_get_last_error", [Handle, ctypes.c_char_p, ctypes.c_int, ctypes.POINTER(ctypes.c_int)])


def read_json(function, *args):
    required = ctypes.c_int()
    status = function(*args, None, 0, ctypes.byref(required))
    if status != 5:  # MDB_BUFFER_TOO_SMALL is the expected sizing response.
        raise AssertionError(f"Expected sizing status 5, got {status}")
    buffer = ctypes.create_string_buffer(required.value)
    status = function(*args, buffer, required.value, ctypes.byref(required))
    if status != 0:
        raise AssertionError(f"Output call failed with status {status}")
    return json.loads(buffer.value.decode("utf-8"))


def insert_record(handle, key: str, record_id: str) -> int:
    record = {"Id": record_id, "Values": {"Key": key}}
    return insert(handle, b"T", json.dumps(record, ensure_ascii=False).encode("utf-8"))


with tempfile.TemporaryDirectory(prefix="mydbms-failed-tx-") as temp_dir:
    database_path = Path(temp_dir) / "failed-transaction.db"
    handle = Handle()
    status = create(str(database_path).encode("utf-8"), ctypes.byref(handle))
    if status != 0 or not handle:
        raise AssertionError(f"mdb_create failed: {status}")

    try:
        schema = {
            "Name": "T",
            "Columns": [
                {"Name": "Key", "Type": 5, "IsNullable": False, "IsPrimaryKey": True, "MaxLength": 100}
            ],
        }
        status = create_table(handle, json.dumps(schema).encode("utf-8"))
        if status != 0:
            raise AssertionError(f"create table failed: {status}")

        assert insert_record(handle, "duplicate", "11111111-1111-1111-1111-111111111111") == 0
        assert begin(handle, 1) == 0

        duplicate_status = insert_record(handle, "duplicate", "22222222-2222-2222-2222-222222222222")
        assert duplicate_status != 0, "duplicate primary key unexpectedly succeeded"

        state = read_json(get_state, handle)
        assert state["Active"] is True and state["Failed"] is True, state
        assert commit(handle) != 0, "COMMIT must be rejected for a failed transaction"
        assert insert_record(handle, "new", "33333333-3333-3333-3333-333333333333") != 0, "mutation must be blocked until ROLLBACK"
        assert rollback(handle) == 0

        state = read_json(get_state, handle)
        assert state["Active"] is False and state["Failed"] is False, state
    finally:
        close(handle)

print("PASS: failed explicit transaction blocks COMMIT and subsequent writes until ROLLBACK.")
