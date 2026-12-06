"""Regression test for benchmark output while the RT table is still growing.

Usage on Windows after building MyDBMS.Native.dll:
    python tests\\index_benchmark_buffer_race.py path\\to\\MyDBMS.Native.dll
"""
from __future__ import annotations

import ctypes
import json
import sys
import tempfile
import uuid
from pathlib import Path


if len(sys.argv) != 2:
    raise SystemExit("Usage: python tests/index_benchmark_buffer_race.py <MyDBMS.Native.dll>")

lib = ctypes.CDLL(str(Path(sys.argv[1]).resolve()))
Handle = ctypes.c_void_p

lib.mdb_create.argtypes = [ctypes.c_char_p, ctypes.POINTER(Handle)]
lib.mdb_create.restype = ctypes.c_int
lib.mdb_create_table.argtypes = [Handle, ctypes.c_char_p]
lib.mdb_create_table.restype = ctypes.c_int
lib.mdb_insert_record.argtypes = [Handle, ctypes.c_char_p, ctypes.c_char_p]
lib.mdb_insert_record.restype = ctypes.c_int
lib.mdb_benchmark_indexes.argtypes = [
    Handle, ctypes.c_char_p, ctypes.c_char_p, ctypes.c_char_p,
    ctypes.c_int, ctypes.c_void_p, ctypes.c_int, ctypes.POINTER(ctypes.c_int),
]
lib.mdb_benchmark_indexes.restype = ctypes.c_int
lib.mdb_close.argtypes = [Handle]
lib.mdb_close.restype = ctypes.c_int


def insert(handle: Handle, value: float) -> None:
    record = {
        "Id": str(uuid.uuid4()),
        "Values": {"CpuLoadPercent": value},
    }
    status = lib.mdb_insert_record(
        handle,
        b"RT_SystemMetrics",
        json.dumps(record).encode("utf-8"),
    )
    if status != 0:
        raise AssertionError(f"mdb_insert_record failed: {status}")


with tempfile.TemporaryDirectory(prefix="mydbms-index-buffer-") as temp_dir:
    database_path = Path(temp_dir) / "benchmark.db"
    handle = Handle()
    status = lib.mdb_create(str(database_path).encode("utf-8"), ctypes.byref(handle))
    if status != 0 or not handle:
        raise AssertionError(f"mdb_create failed: {status}")

    try:
        schema = {
            "Name": "RT_SystemMetrics",
            "Columns": [
                {
                    "Name": "CpuLoadPercent",
                    "Type": 3,
                    "IsNullable": False,
                    "IsPrimaryKey": False,
                    "MaxLength": 0,
                }
            ],
        }
        status = lib.mdb_create_table(
            handle, json.dumps(schema).encode("utf-8")
        )
        if status != 0:
            raise AssertionError(f"mdb_create_table failed: {status}")

        insert(handle, 54.0)
        insert(handle, 54.2)  # Rounds to the same visible CPU key: 54.

        required = ctypes.c_int(0)
        status = lib.mdb_benchmark_indexes(
            handle, b"RT_SystemMetrics", b"CpuLoadPercent", b"54",
            10000, None, 0, ctypes.byref(required),
        )
        if status != 5 or required.value < 1:
            raise AssertionError(
                f"size query must return MDB_BUFFER_TOO_SMALL (5), got {status}"
            )

        # Simulate the live RT collector adding rows between the two API calls.
        for _ in range(10):
            insert(handle, 54.0)

        output = ctypes.create_string_buffer(required.value)
        actual = ctypes.c_int(0)
        status = lib.mdb_benchmark_indexes(
            handle, b"RT_SystemMetrics", b"CpuLoadPercent", b"54",
            10000, output, required.value, ctypes.byref(actual),
        )
        if status != 0:
            raise AssertionError(f"output read failed: {status}")

        result = json.loads(output.value.decode("utf-8"))
        btree_ids = result["BTreeRecordIds"]
        ttree_ids = result["TTreeRecordIds"]
        if len(btree_ids) != 2 or len(ttree_ids) != 2 or set(btree_ids) != set(ttree_ids):
            raise AssertionError(
                f"expected the original two matches in both trees; B={len(btree_ids)}, T={len(ttree_ids)}"
            )
    finally:
        close_status = lib.mdb_close(handle)
        if close_status != 0:
            raise AssertionError(f"mdb_close failed: {close_status}")

print("PASS: benchmark output remains stable if RT rows arrive between the size query and result read.")
